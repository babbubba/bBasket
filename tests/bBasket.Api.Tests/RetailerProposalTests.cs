using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using bBasket.Api.Catalog;
using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Resolution;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>
/// X4.02-X4.04: retailer proposals (chain, legal entity, store) through the curator flow, curator edits, deterministic store
/// resolution with evidence, and the store relink of published receipts. Everything is synthetic.
/// </summary>
[Collection(nameof(IdentityDatabase))]
public sealed partial class RetailerProposalTests(IdentityDatabase factory)
{
    private IdentityDatabase Fixture => factory;

    private sealed record Client(HttpClient Http, string Token) : IDisposable
    {
        public void Dispose() => Http.Dispose();
    }

    // ---- A02: empty catalog -> proposal -> approval -> association; dedup; ordinary users never publish --------------

    [PostgresFact]
    public async Task An_empty_catalog_gets_chain_legal_entity_and_store_from_a_receipt_proposal_and_a_second_approval_reuses_them()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var sfx = Suffix();
        var vat = Digits(11);
        var name = $"Insegna Sintetica {sfx}";
        await DecideAsync(a, "Catalog", true);

        // Printed facts of a receipt in a catalog that knows nothing about them.
        var receipt = await NewReceiptAsync(a, null, name, $"Via Fixture {sfx[..3]}, 12, 00100 Roma RM", "IT" + vat);
        var prefill = await GetAsync(a, $"/api/v1/catalog/retailer-proposals/prefill?receiptId={receipt.Receipt}&draftId={receipt.Draft}");
        var printed = prefill.GetProperty("printed");
        Assert.Equal(name, printed.GetProperty("name").GetString());
        Assert.Equal("IT" + vat, printed.GetProperty("vatNumber").GetString());
        Assert.Equal($"Via Fixture {sfx[..3]}, 12, 00100 Roma RM", printed.GetProperty("address").GetString());
        Assert.Equal("00100", printed.GetProperty("postalCode").GetString());
        Assert.Equal("Roma", printed.GetProperty("city").GetString());
        Assert.Equal("IT", printed.GetProperty("country").GetString());
        // Never invented: the receipt shows no store code and no legal name.
        Assert.Equal(JsonValueKind.Null, printed.GetProperty("storeCode").ValueKind);
        Assert.Equal(JsonValueKind.Null, printed.GetProperty("legalName").ValueKind);
        Assert.Equal(JsonValueKind.Null, prefill.GetProperty("chain").ValueKind);
        Assert.Equal("Unresolved", prefill.GetProperty("resolution").GetProperty("kind").GetString());
        Assert.Contains("UnknownChain", prefill.GetProperty("resolution").GetProperty("reasons").EnumerateArray().Select(row => row.GetString()));
        // The evidence is private: another workspace cannot read it.
        using var foreign = await peer.Http.GetAsync($"/api/v1/catalog/retailer-proposals/prefill?receiptId={receipt.Receipt}&draftId={receipt.Draft}");
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

        // An ordinary user proposes; nothing global is written or decided by them.
        using var directChain = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/retail-chains", new { canonicalName = name, country = "IT" });
        Assert.Equal(HttpStatusCode.Forbidden, directChain.StatusCode);
        using var directStore = await SendAsync(a, HttpMethod.Put, $"/api/v1/catalog/stores/{Guid.NewGuid()}", new { address = "Via Fixture 1" }, ifMatch: "1");
        Assert.Equal(HttpStatusCode.Forbidden, directStore.StatusCode);

        var items = Bundle(name, vat, $"PV-{sfx[..4]}", $"Via Fixture {sfx[..3]}, 12, 00100 Roma RM", chainAlias: $"Ins Sint {sfx}");
        var bundle = await SubmittedAsync(a, items);
        using var ordinaryApprove = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle.Id}/approve", new { expectedVersion = bundle.Version });
        Assert.Equal(HttpStatusCode.Forbidden, ordinaryApprove.StatusCode);

        // The curator queue is sanitized and shows the three retailer items.
        var queue = await GetAsync(b, "/api/v1/catalog/review/proposal-bundles");
        var summary = Assert.Single(queue.EnumerateArray(), row => row.GetProperty("id").GetGuid() == bundle.Id);
        Assert.Equal(["RetailChain", "RetailerLegalEntity", "Store"], summary.GetProperty("types").EnumerateArray().Select(row => row.GetString()!).ToArray());
        AssertSanitized(queue.GetRawText());
        var review = await GetAsync(b, $"/api/v1/catalog/review/proposal-bundles/{bundle.Id}");
        AssertSanitized(review.GetRawText());
        Assert.Equal(3, review.GetProperty("items").GetArrayLength());

        using var approved = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle.Id}/approve", new { expectedVersion = bundle.Version });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var mapping = (await BodyAsync(approved)).GetProperty("mappings").EnumerateArray().ToDictionary(row => row.GetProperty("key").GetString()!);
        Assert.Equal(3, mapping.Count);
        Assert.All(mapping.Values, row => Assert.False(row.GetProperty("reused").GetBoolean()));
        var (chain, legal, store) = (mapping["chain"].GetProperty("canonicalId").GetGuid(), mapping["legal"].GetProperty("canonicalId").GetGuid(),
            mapping["store"].GetProperty("canonicalId").GetGuid());

        // The store references the records created in the same bundle; the address key and its version are stored.
        var shown = await GetAsync(peer, $"/api/v1/catalog/stores/{store}");
        Assert.Equal((chain, legal), (shown.GetProperty("chainId").GetGuid(), shown.GetProperty("legalEntityId").GetGuid()));
        Assert.Equal("IT", shown.GetProperty("country").GetString());
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var row = await db.Stores.AsNoTracking().SingleAsync(item => item.Id == store);
            Assert.Equal((AddressNormalizer.Normalize($"Via Fixture {sfx[..3]}, 12, 00100 Roma RM"), AddressNormalizer.Version), (row.NormalizedAddress, row.AddressNormalizerVersion));
            Assert.Equal([$"INS SINT {sfx.ToUpperInvariant()}"], (await db.RetailChains.AsNoTracking().SingleAsync(item => item.Id == chain)).Aliases);
            var meta = await db.CatalogRecordMetas.Where(item => item.EntityId == chain || item.EntityId == legal || item.EntityId == store).ToListAsync();
            // R1-3: approved from a contribution, so the records follow the revocation rules of every other contributed record.
            Assert.All(meta, item => Assert.Equal(CatalogOrigin.Contribution, item.Origin));
            var audit = await db.CatalogAuditEvents.Where(item => item.EntityId == store || item.EntityId == chain || item.EntityId == legal).ToListAsync();
            Assert.Equal(3, audit.Count(item => item.Action == "Created" && item.ActorId == factory.AccountB.Id));
        }

        // The recognized chain now explains the same receipt, and the owner selects the store on the draft (ETag + idempotency).
        var known = await GetAsync(a, $"/api/v1/catalog/retailer-proposals/prefill?receiptId={receipt.Receipt}&draftId={receipt.Draft}");
        Assert.Equal(chain, known.GetProperty("chain").GetProperty("id").GetGuid());
        Assert.Equal(legal, known.GetProperty("legalEntity").GetProperty("id").GetGuid());
        // The printed address is now the verified store's key: the receipt resolves exactly, with no specialist call (A03).
        var resolution = known.GetProperty("resolution");
        Assert.Equal(("Matched", store), (resolution.GetProperty("kind").GetString(), resolution.GetProperty("storeId").GetGuid()));
        using var chosen = await PatchStoreAsync(a, receipt, store, "1");
        Assert.Equal(HttpStatusCode.OK, chosen.StatusCode);
        Assert.Equal(store, (await BodyAsync(chosen)).GetProperty("header").GetProperty("storeId").GetGuid());

        // Approving again is the same mapping, and a later proposal with the same keys links to the records: no duplicates.
        using var again = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle.Id}/approve", new { expectedVersion = bundle.Version });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var variant = Bundle(name.ToUpperInvariant(), "IT " + vat, $"pv-{sfx[..4]}", $"V. Fixture {sfx[..3]}, 12, 00100 Roma RM", chainAlias: $"Ins Sint {sfx}");
        var second = await SubmittedAsync(a, variant);
        using var reused = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{second.Id}/approve", new { expectedVersion = second.Version });
        Assert.Equal(HttpStatusCode.OK, reused.StatusCode);
        var reuse = (await BodyAsync(reused)).GetProperty("mappings").EnumerateArray().ToDictionary(row => row.GetProperty("key").GetString()!);
        Assert.All(reuse.Values, row => Assert.True(row.GetProperty("reused").GetBoolean()));
        Assert.Equal((chain, legal, store), (reuse["chain"].GetProperty("canonicalId").GetGuid(), reuse["legal"].GetProperty("canonicalId").GetGuid(),
            reuse["store"].GetProperty("canonicalId").GetGuid()));
        await using var check = factory.Services.CreateAsyncScope();
        var checkDb = check.ServiceProvider.GetRequiredService<BasketDbContext>();
        Assert.Equal(1, await checkDb.RetailChains.CountAsync(row => row.Aliases.Contains($"INS SINT {sfx.ToUpperInvariant()}")));
        Assert.Equal(1, await checkDb.RetailerLegalEntities.CountAsync(row => row.VatNumber == vat));
        Assert.Equal(1, await checkDb.Stores.CountAsync(row => row.ChainId == chain));
        // The curator cannot publish a second chain with the same name or alias either.
        using var duplicate = await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/retail-chains", new { canonicalName = name.ToLowerInvariant(), country = "IT" });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
    }

    [PostgresFact]
    public async Task A_coded_store_at_an_address_without_a_code_needs_the_curator_to_map_it()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        var sfx = Suffix();
        await DecideAsync(a, "Catalog", true);
        var chain = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena X4 {sfx}", country = "IT" });
        var known = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = chain, address = $"Via Mappa {sfx[..3]} 5", postalCode = "00100" });

        object[] Items() => [new { key = "store", type = "Store", chainId = chain, storeCode = "PV-" + sfx[..4], address = $"Via Mappa {sfx[..3]} 5", postalCode = "00100" }];
        var conflicting = await SubmittedAsync(a, Items());
        using var refused = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{conflicting.Id}/approve", new { expectedVersion = conflicting.Version });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("store_address_conflict", (await BodyAsync(refused)).GetProperty("code").GetString());

        // The curator's explicit mapping is the decision: the proposal links to the existing store.
        using var mapped = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{conflicting.Id}/approve",
            new { expectedVersion = conflicting.Version, mappings = new[] { new { key = "store", reuseCanonicalId = known } } });
        Assert.Equal(HttpStatusCode.OK, mapped.StatusCode);
        var item = Assert.Single((await BodyAsync(mapped)).GetProperty("mappings").EnumerateArray());
        Assert.Equal((known, true), (item.GetProperty("canonicalId").GetGuid(), item.GetProperty("reused").GetBoolean()));
    }

    // ---- Curator edits: chain aliases and stores (ETag/If-Match, audited) --------------------------------------------

    [PostgresFact]
    public async Task Curators_edit_chain_aliases_and_stores_with_if_match_and_audit_and_ordinary_users_cannot()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        var sfx = Suffix();
        var chain = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Alias {sfx}", country = "IT" });
        var other = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Altra Catena {sfx}", country = "IT", aliases = new[] { $"Sigla {sfx}" } });

        using var read = await b.Http.GetAsync($"/api/v1/catalog/retail-chains/{chain}");
        Assert.Equal("\"1\"", read.Headers.ETag!.Tag);
        using var denied = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/retail-chains/{chain}/aliases", new { alias = "Sigla Nuova" }, ifMatch: "1");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var missing = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/retail-chains/{chain}/aliases", new { alias = $"Sigla Nuova {sfx}" });
        Assert.Equal((HttpStatusCode)428, missing.StatusCode);
        using var added = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/retail-chains/{chain}/aliases", new { alias = $"Sigla Nuova {sfx}" }, ifMatch: "1");
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        Assert.Equal("\"2\"", added.Headers.ETag!.Tag);
        Assert.Equal([$"SIGLA NUOVA {sfx.ToUpperInvariant()}"], (await BodyAsync(added)).GetProperty("aliases").EnumerateArray().Select(row => row.GetString()!).ToArray());
        using var stale = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/retail-chains/{chain}/aliases", new { alias = $"Altro {sfx}" }, ifMatch: "1");
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        // A banner that already belongs to another chain of the country cannot be added to this one.
        using var taken = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/retail-chains/{chain}/aliases", new { alias = $"sigla {sfx}" }, ifMatch: "2");
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        // Adding the alias the chain already has changes nothing (same version).
        using var same = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/retail-chains/{chain}/aliases", new { alias = $"SIGLA  NUOVA {sfx}" }, ifMatch: "2");
        Assert.Equal("\"2\"", same.Headers.ETag!.Tag);
        using var removed = await SendAsync(b, HttpMethod.Delete, $"/api/v1/catalog/retail-chains/{chain}/aliases?alias=Sigla%20Nuova%20{sfx}", null, ifMatch: "2");
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal("\"3\"", removed.Headers.ETag!.Tag);
        Assert.Empty((await BodyAsync(removed)).GetProperty("aliases").EnumerateArray());

        var store = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = chain, storeCode = "E1" + sfx[..4], address = "Via Edit 1", postalCode = "00100" });
        var second = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = chain, storeCode = "E2" + sfx[..4], address = "Via Edit 2", postalCode = "00100" });
        using var shown = await b.Http.GetAsync($"/api/v1/catalog/stores/{store}");
        Assert.Equal("\"1\"", shown.Headers.ETag!.Tag);
        using var deniedEdit = await SendAsync(a, HttpMethod.Put, $"/api/v1/catalog/stores/{store}", new { storeCode = "X", address = "Via Nuova 3" }, ifMatch: "1");
        Assert.Equal(HttpStatusCode.Forbidden, deniedEdit.StatusCode);
        using var edited = await SendAsync(b, HttpMethod.Put, $"/api/v1/catalog/stores/{store}",
            new { storeCode = "E1" + sfx[..4], address = "V.le Edit, 3/A", city = "Edit city", postalCode = "00200" }, ifMatch: "1");
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.Equal("\"2\"", edited.Headers.ETag!.Tag);
        Assert.Equal("00200", (await BodyAsync(edited)).GetProperty("postalCode").GetString());
        using var staleEdit = await SendAsync(b, HttpMethod.Put, $"/api/v1/catalog/stores/{store}", new { storeCode = "E1" + sfx[..4], address = "Via Edit 9" }, ifMatch: "1");
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleEdit.StatusCode);
        using var codeInUse = await SendAsync(b, HttpMethod.Put, $"/api/v1/catalog/stores/{store}", new { storeCode = "E2" + sfx[..4], address = "Via Edit 9" }, ifMatch: "2");
        Assert.Equal(HttpStatusCode.Conflict, codeInUse.StatusCode);
        using var noKey = await SendAsync(b, HttpMethod.Put, $"/api/v1/catalog/stores/{store}", new { city = "Only city" }, ifMatch: "2");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noKey.StatusCode);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var row = await db.Stores.AsNoTracking().SingleAsync(item => item.Id == store);
        Assert.Equal(("VIALE EDIT 3A", AddressNormalizer.Version), (row.NormalizedAddress, row.AddressNormalizerVersion));
        Assert.Equal("VIA EDIT 2", (await db.Stores.AsNoTracking().SingleAsync(item => item.Id == second)).NormalizedAddress);
        var audit = await db.CatalogAuditEvents.Where(item => item.EntityId == store && item.Action == "Updated").ToListAsync();
        var update = Assert.Single(audit);
        Assert.Equal(factory.AccountB.Id, update.ActorId);
        Assert.Contains("NormalizedAddress", update.DeltaJson);
        Assert.Equal(2, await db.CatalogAuditEvents.CountAsync(item => item.EntityId == chain && item.Action == "Updated"));
    }

    [PostgresFact]
    public async Task The_backfill_recomputes_store_address_keys_written_with_another_normalizer_version()
    {
        using var b = await LoginAsync(factory.AccountB);
        var sfx = Suffix();
        var chain = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Backfill {sfx}", country = "IT" });
        var store = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = chain, storeCode = "B" + sfx[..5], address = "P.zza Vecchia, 4" });
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE catalog.stores SET normalized_address = 'PZA VECCHIA 4', address_normalizer_version = NULL WHERE id = {store}");
        Assert.True((await RetailerKeyBackfill.RunAsync(db, default)).Stores >= 1);
        var row = await db.Stores.AsNoTracking().SingleAsync(item => item.Id == store);
        Assert.Equal(("PIAZZA VECCHIA 4", AddressNormalizer.Version), (row.NormalizedAddress, row.AddressNormalizerVersion));
        Assert.Equal(0, (await RetailerKeyBackfill.RunAsync(db, default)).Stores);
    }

    // ---- A03: deterministic resolution, address variants are candidates, shared VAT and same-chain stores are not confused

    [PostgresFact]
    public async Task Verified_stores_resolve_exactly_variants_only_suggest_and_a_shared_vat_or_chain_never_confuses_stores()
    {
        using var b = await LoginAsync(factory.AccountB);
        var sfx = Suffix();
        var vat = Digits(11);
        var chain = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Risolta {sfx}", country = "IT", aliases = new[] { $"Ins Ris {sfx}" } });
        var otherChain = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Gemella {sfx}", country = "IT" });
        var legal = await CreatedIdAsync(b, "/api/v1/catalog/legal-entities", new { legalName = $"Societa {sfx}", country = "IT", vatNumber = vat });
        var one = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = chain, legalEntityId = legal, storeCode = "AAA" + sfx[..3], address = $"Via Risolta {sfx[..3]} 12", postalCode = "00100", city = "Roma" });
        var two = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = chain, legalEntityId = legal, storeCode = "BBB" + sfx[..3], address = $"Via Risolta {sfx[..3]} 21", postalCode = "00100", city = "Roma" });
        // The same code in another chain is another store.
        var twin = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = otherChain, legalEntityId = legal, storeCode = "AAA" + sfx[..3], address = $"Via Risolta {sfx[..3]} 12", postalCode = "00100" });
        Assert.NotEqual(one, twin);

        await using var scope = factory.Services.CreateAsyncScope();
        var resolver = scope.ServiceProvider.GetRequiredService<StoreResolver>();
        var alias = $"INS RIS {sfx}";
        var street = $"Via Risolta {sfx[..3]}";

        // 1. The verified chain alias and a verified code resolve the store: pure lookups, no specialist anywhere.
        var byCode = await resolver.ResolveAsync(new PrintedMerchant(alias, null, null, "AAA" + sfx[..3]), default);
        Assert.Equal(("Matched", one), (byCode.Kind, byCode.StoreId));
        Assert.Equal(chain, byCode.ChainId);
        // 2. A printed variant that normalizes to the same key is an exact match.
        var variant = await resolver.ResolveAsync(new PrintedMerchant(alias, $"V. Risolta {sfx[..3]}, 21", null, null, "00100"), default);
        Assert.Equal(("Matched", two), (variant.Kind, variant.StoreId));
        // 3. The VAT of the shared legal entity never selects a store.
        var vatOnly = await resolver.ResolveAsync(new PrintedMerchant(alias, null, "IT" + vat), default);
        Assert.Equal(("Unresolved", null), (vatOnly.Kind, (Guid?)vatOnly.StoreId));
        Assert.Empty(vatOnly.Candidates);
        Assert.Contains(ResolutionReasons.NoStoreMatch, vatOnly.Reasons);
        // 4. An address with extra text is not an exact key: suggestions with evidence, nothing assigned.
        var tail = await resolver.ResolveAsync(new PrintedMerchant(alias, $"{street} 12 Roma RM", "IT" + vat, null, null), default);
        Assert.Equal("Candidates", tail.Kind);
        Assert.Null(tail.StoreId);
        Assert.Contains(ResolutionReasons.StoreCandidatesOnly, tail.Reasons);
        var best = tail.Candidates[0];
        Assert.Equal(one, best.StoreId);
        Assert.Contains("AddressSimilar", best.Matches);
        Assert.True(best.Similarity > 0.35);
        Assert.Equal((true, true, true), (best.Evidence!.Civic, best.Evidence.Vat, best.Evidence.City));
        // 5. A different civic number is a different store: still only a candidate, with the civic flagged as different.
        var otherCivic = await resolver.ResolveAsync(new PrintedMerchant(alias, $"{street} 13", null, null, null), default);
        Assert.Equal("Candidates", otherCivic.Kind);
        Assert.Null(otherCivic.StoreId);
        Assert.All(otherCivic.Candidates, candidate => Assert.Equal(false, candidate.Evidence!.Civic));
        // 6. A code and an address that point at different stores of the chain are a conflict, never a tie-break.
        var conflict = await resolver.ResolveAsync(new PrintedMerchant(alias, $"{street} 21", null, "AAA" + sfx[..3]), default);
        Assert.Equal("Candidates", conflict.Kind);
        Assert.Null(conflict.StoreId);
        Assert.Contains(ResolutionReasons.StoreConflict, conflict.Reasons);
        Assert.Equal(new[] { one, two }.Order(), conflict.Candidates.Select(row => row.StoreId).Order());
        Assert.Equal((true, true), (conflict.Candidates.Single(row => row.StoreId == one).Evidence!.StoreCode == true, conflict.Candidates.Single(row => row.StoreId == two).Evidence!.StoreCode == false));
        // 7. An unknown printed code in a known chain is reported, the chain without that store stays storeless.
        var unknownCode = await resolver.ResolveAsync(new PrintedMerchant(alias, null, null, "ZZZ" + sfx[..3]), default);
        Assert.Equal("Unresolved", unknownCode.Kind);
        Assert.Contains(ResolutionReasons.StoreCodeUnknown, unknownCode.Reasons);
        // 8. A banner nobody verified is not a chain.
        var unknownChain = await resolver.ResolveAsync(new PrintedMerchant("Insegna Mai Vista " + sfx, street + " 12", null, "AAA" + sfx[..3]), default);
        Assert.Equal(("Unresolved", null), (unknownChain.Kind, (Guid?)unknownChain.StoreId));
        Assert.Contains(ResolutionReasons.UnknownChain, unknownChain.Reasons);
    }

    // ---- A04 + A09: store relink of a published receipt --------------------------------------------------------------

    [PostgresFact]
    public async Task A_published_receipt_is_attached_to_a_store_by_a_non_economic_revision_and_a_retry_changes_nothing()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var sfx = Suffix();
        var chain = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Relink {sfx}", country = "IT" });
        var store = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = chain, storeCode = "R" + sfx[..5], address = "Via Relink 1" });
        var unverifiedLooking = Guid.NewGuid();

        var receipt = await NewReceiptAsync(a, null, $"Insegna Relink {sfx}", "Via Relink 1", null, lines: 2);
        var revision = await ConfirmAsync(a, receipt);
        var preview = await GetAsync(a, $"/api/v1/catalog/store-relink-preview?storeId={store}&receiptId={receipt.Receipt}");
        var item = Assert.Single(preview.GetProperty("receipts").EnumerateArray());
        Assert.Equal(("Ready", true, 2), (item.GetProperty("state").GetString(), item.GetProperty("selectable").GetBoolean(), item.GetProperty("productLines").GetInt32()));
        Assert.Equal(revision, item.GetProperty("revisionId").GetGuid());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("currentStoreId").ValueKind);

        // Owner only: another workspace sees neither the preview nor the receipt.
        using var foreignPreview = await peer.Http.GetAsync($"/api/v1/catalog/store-relink-preview?storeId={store}&receiptId={receipt.Receipt}");
        Assert.Equal(HttpStatusCode.NotFound, foreignPreview.StatusCode);
        var body = new { storeId = store, selections = new[] { new { receiptId = receipt.Receipt, expectedRevisionId = revision } } };
        using var foreignRelink = await SendAsync(peer, HttpMethod.Post, "/api/v1/catalog/store-relink", body);
        Assert.Equal(HttpStatusCode.NotFound, foreignRelink.StatusCode);
        using var unknownStore = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/store-relink", new { storeId = unverifiedLooking, body.selections });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknownStore.StatusCode);
        using var stale = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/store-relink",
            new { storeId = store, selections = new[] { new { receiptId = receipt.Receipt, expectedRevisionId = Guid.NewGuid() } } });
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var empty = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/store-relink", new { storeId = store, selections = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, empty.StatusCode);

        var key = Guid.NewGuid().ToString("N");
        using var relinked = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/store-relink", body, key);
        Assert.Equal(HttpStatusCode.OK, relinked.StatusCode);
        var result = Assert.Single((await BodyAsync(relinked)).GetProperty("receipts").EnumerateArray());
        Assert.False(result.GetProperty("noOp").GetBoolean());
        Assert.Equal(2, result.GetProperty("revisionNumber").GetInt32());
        var newRevision = result.GetProperty("revisionId").GetGuid();

        // Retries: the same key replays, a new key is a no-op; neither publishes another revision.
        using var replay = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/store-relink", body, key);
        Assert.Equal("true", replay.Headers.GetValues("Idempotent-Replayed").Single());
        using var retry = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/store-relink", body, Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var retried = Assert.Single((await BodyAsync(retry)).GetProperty("receipts").EnumerateArray());
        Assert.True(retried.GetProperty("noOp").GetBoolean());
        Assert.Equal(newRevision, retried.GetProperty("revisionId").GetGuid());
        var after = await GetAsync(a, $"/api/v1/catalog/store-relink-preview?storeId={store}&receiptId={receipt.Receipt}");
        Assert.Equal("AlreadyLinked", after.GetProperty("receipts")[0].GetProperty("state").GetString());

        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(factory.AccountA.WorkspaceId!.Value);
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var revisions = await db.ReceiptRevisions.AsNoTracking().Where(row => row.ReceiptId == receipt.Receipt).OrderBy(row => row.RevisionNumber).ToListAsync();
        Assert.Equal(2, revisions.Count);
        var (prior, current) = (revisions[0], revisions[1]);
        Assert.Equal((newRevision, prior.Id, "store-relink", (Guid?)store, (Guid?)null), (current.Id, current.PreviousRevisionId, current.Reason, current.StoreId, prior.StoreId));
        // Same economics and header: only the store changed.
        Assert.Equal((prior.DeclaredTotal, prior.ComputedDue, prior.PurchaseDate, prior.Currency, prior.MerchantName, prior.MerchantAddress, prior.ReceiptNumber, prior.ReconciliationStatus),
            (current.DeclaredTotal, current.ComputedDue, current.PurchaseDate, current.Currency, current.MerchantName, current.MerchantAddress, current.ReceiptNumber, current.ReconciliationStatus));
        var oldLines = await db.ReceiptLineVersions.AsNoTracking().Where(row => row.IsPublished && row.SnapshotId == prior.Id).OrderBy(row => row.Sequence).ToListAsync();
        var newLines = await db.ReceiptLineVersions.AsNoTracking().Where(row => row.IsPublished && row.SnapshotId == current.Id).OrderBy(row => row.Sequence).ToListAsync();
        Assert.Equal(oldLines.Select(row => (row.LineIdentityId, row.Quantity, row.PrintedAmount, row.NetAmount, row.ProductId)),
            newLines.Select(row => (row.LineIdentityId, row.Quantity, row.PrintedAmount, row.NetAmount, row.ProductId)));
        Assert.Equal(await db.EconomicComponents.CountAsync(row => row.IsPublished && row.SnapshotId == prior.Id),
            await db.EconomicComponents.CountAsync(row => row.IsPublished && row.SnapshotId == current.Id));
        Assert.Equal(await db.EconomicEvidence.CountAsync(row => row.IsPublished && row.SnapshotId == prior.Id),
            await db.EconomicEvidence.CountAsync(row => row.IsPublished && row.SnapshotId == current.Id));
        Assert.Equal(newRevision, (await db.Receipts.AsNoTracking().SingleAsync(row => row.Id == receipt.Receipt)).PublishedRevisionId);
        var audit = await db.ReceiptLifecycleAudits.AsNoTracking().Where(row => row.ReceiptId == receipt.Receipt && row.Action == ReceiptLifecycleAction.Relinked).ToListAsync();
        var relinkAudit = Assert.Single(audit);
        Assert.Equal((factory.AccountA.Id, "store-relink", newRevision), (relinkAudit.ActorId, relinkAudit.Reason, relinkAudit.RevisionId));
        // The price sources follow the new revision: the old ones are withdrawn, the new revision's lines are evaluated again.
        var sources = await db.PriceObservationSources.AsNoTracking().Where(row => row.ReceiptId == receipt.Receipt).ToListAsync();
        Assert.All(sources.Where(row => row.RevisionId == prior.Id), row => Assert.Equal(PriceSourceStatus.Withdrawn, row.Status));
        Assert.Equal(2, sources.Count(row => row.RevisionId == current.Id && row.Status != PriceSourceStatus.Withdrawn));
    }

    // ---- Draft store selection keeps validation, ETag and idempotency ---------------------------------------------------

    [PostgresFact]
    public async Task The_store_of_a_draft_is_validated_and_the_patch_keeps_its_etag()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        var sfx = Suffix();
        var chain = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Bozza {sfx}", country = "IT" });
        var store = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = chain, storeCode = "D" + sfx[..5], address = "Via Bozza 1" });
        var receipt = await NewReceiptAsync(a, null, $"Insegna Bozza {sfx}", "Via Bozza 1", null);

        using var unknown = await PatchStoreAsync(a, receipt, Guid.NewGuid(), "1");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);
        Assert.Equal("invalid_receipt_store", (await BodyAsync(unknown)).GetProperty("code").GetString());
        using var noEtag = await PatchStoreAsync(a, receipt, store, null);
        Assert.Equal((HttpStatusCode)428, noEtag.StatusCode);
        using var chosen = await PatchStoreAsync(a, receipt, store, "1");
        Assert.Equal(HttpStatusCode.OK, chosen.StatusCode);
        Assert.Equal(2, (await BodyAsync(chosen)).GetProperty("draftVersion").GetInt32());
        // The draft edit is guarded by its ETag alone (there is no Idempotency-Key on this PATCH): repeating the request with the
        // version it already consumed is refused, so a retry can never write twice.
        using var stale = await PatchStoreAsync(a, receipt, store, "1");
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        var draft = await GetAsync(a, $"/api/v1/receipts/{receipt.Receipt}/drafts/{receipt.Draft}");
        Assert.Equal((store, 2), (draft.GetProperty("header").GetProperty("storeId").GetGuid(), draft.GetProperty("draftVersion").GetInt32()));
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------

    private sealed record NewReceipt(Guid Receipt, Guid Draft, Guid Line);

    private static object[] Bundle(string name, string vat, string code, string address, string? chainAlias = null) =>
    [
        new { key = "chain", type = "RetailChain", name, country = "IT", aliases = chainAlias is null ? Array.Empty<string>() : new[] { chainAlias } },
        new { key = "legal", type = "RetailerLegalEntity", name = $"Societa {name}", country = "IT", vatNumber = vat },
        new { key = "store", type = "Store", chainKey = "chain", legalEntityKey = "legal", storeCode = code, address, city = "Roma", postalCode = "00100" }
    ];

    private static async Task<NewReceipt> NewReceiptAsync(Client client, Guid? store, string merchant, string address, string? vat, int lines = 1,
        string? number = null)
    {
        var body = new
        {
            header = new
            {
                storeId = store, merchantName = merchant, merchantAddress = address, merchantVatNumber = vat, purchaseDate = "2026-11-30", currency = "EUR",
                receiptNumber = number ?? Guid.NewGuid().ToString("N"), declaredTotal = (3.00m * lines).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
            },
            lines = Enumerable.Range(1, lines).Select(index => new
            {
                description = $"Voce sintetica {index} {Guid.NewGuid():N}", kind = "Product", quantity = "1", saleUnit = "piece", unitPrice = "3.00", lineAmount = "3.00"
            }).ToArray()
        };
        using var response = await SendAsync(client, HttpMethod.Post, "/api/v1/receipts", body, Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await BodyAsync(response);
        var receipt = created.GetProperty("receiptId").GetGuid();
        var draft = created.GetProperty("draftId").GetGuid();
        var view = await GetAsync(client, $"/api/v1/receipts/{receipt}/drafts/{draft}");
        return new NewReceipt(receipt, draft, view.GetProperty("lines")[0].GetProperty("lineIdentityId").GetGuid());
    }

    private static async Task<Guid> ConfirmAsync(Client client, NewReceipt receipt, long version = 1)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/receipts/{receipt.Receipt}/drafts/{receipt.Draft}/confirm")
            { Content = JsonContent.Create(new { }) };
        request.Headers.Add("X-CSRF-TOKEN", client.Token);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        using var response = await client.Http.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await BodyAsync(response)).GetProperty("revisionId").GetGuid();
    }

    private static async Task<HttpResponseMessage> PatchStoreAsync(Client client, NewReceipt receipt, Guid store, string? version, string? key = null)
    {
        var draft = await GetAsync(client, $"/api/v1/receipts/{receipt.Receipt}/drafts/{receipt.Draft}");
        var header = JsonSerializer.SerializeToNode(draft.GetProperty("header"))!.AsObject();
        header["storeId"] = store;
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/receipts/{receipt.Receipt}/drafts/{receipt.Draft}")
            { Content = JsonContent.Create(new { header }) };
        request.Headers.Add("X-CSRF-TOKEN", client.Token);
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString("N"));
        if (version is not null) request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return await client.Http.SendAsync(request);
    }

    private async Task<Client> LoginAsync(IdentityDatabase.TestAccount account)
    {
        var http = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(http, account);
        return new Client(http, await IdentityHttpTests.GetCsrfAsync(http));
    }

    private static async Task<HttpResponseMessage> SendAsync(Client client, HttpMethod method, string url, object? payload, string? key = null, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (payload is not null) request.Content = JsonContent.Create(payload);
        request.Headers.Add("X-CSRF-TOKEN", client.Token);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", $"\"{ifMatch}\"");
        return await client.Http.SendAsync(request);
    }

    private static async Task<JsonElement> GetAsync(Client client, string url)
    {
        using var response = await client.Http.GetAsync(url);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {await response.Content.ReadAsStringAsync()}");
        return await BodyAsync(response);
    }

    private static async Task<Guid> CreatedIdAsync(Client client, string url, object payload)
    {
        using var response = await SendAsync(client, HttpMethod.Post, url, payload);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await BodyAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task DecideAsync(Client client, string type, bool authorized)
    {
        using var response = await SendAsync(client, HttpMethod.Put, $"/api/v1/contributions/{type}", new { authorized });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private sealed record Submitted(Guid Id, long Version);

    private static async Task<Submitted> SubmittedAsync(Client client, object[] items)
    {
        using var create = await SendAsync(client, HttpMethod.Post, "/api/v1/catalog/proposals", new { items });
        Assert.True(create.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, await create.Content.ReadAsStringAsync());
        var id = (await BodyAsync(create)).GetProperty("id").GetGuid();
        using var response = await SendAsync(client, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{id}/submit", new { });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return new Submitted(id, (await BodyAsync(response)).GetProperty("version").GetInt64());
    }

    private void AssertSanitized(string text)
    {
        foreach (var secret in new[] { factory.AccountA.WorkspaceId.ToString()!, factory.AccountA.Id.ToString(), factory.AccountA.Email,
                     factory.AccountA.ReceiptId.ToString(), "workspace", "evidence", "actor", "email" })
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
    }

    private static Task<JsonElement> BodyAsync(HttpResponseMessage response) => response.Content.ReadFromJsonAsync<JsonElement>();

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => RandomNumberGenerator.GetInt32(10)));

    private static string Suffix() => Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
}
