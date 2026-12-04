using System.Net;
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
/// X4 B1 review fixes (docs/reviews/20261202-X4-B1-review.md) and the coordinator additions (store search, store legal entity edit).
/// Same fixture and helpers as the retailer proposal tests; everything is synthetic.
/// </summary>
public sealed partial class RetailerProposalTests
{
    // ---- R1-1: a printed store code is never overridden by an address -------------------------------------------------

    [PostgresFact]
    public async Task A_printed_store_code_is_never_overridden_by_a_matching_address()
    {
        using var b = await LoginAsync(Fixture.AccountB);
        var sfx = Suffix();
        var coded = $"Catena Codice {sfx}";
        var uncoded = $"Catena Senza Codice {sfx}";
        var chain = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = coded, country = "IT" });
        var other = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = uncoded, country = "IT" });
        var store = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = chain, storeCode = "C1" + sfx[..4], address = $"Via Codice {sfx[..3]} 8", postalCode = "00100" });
        var plain = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = other, address = $"Via Libera {sfx[..3]} 4", postalCode = "00100" });
        await using var scope = Fixture.Services.CreateAsyncScope();
        var resolver = scope.ServiceProvider.GetRequiredService<StoreResolver>();

        // An unknown code printed at the address of a coded store: a conflict, never that store.
        var unknown = await resolver.ResolveAsync(new PrintedMerchant(coded, $"Via Codice {sfx[..3]} 8, 00100 Roma", null, "ZZ" + sfx[..4]), default);
        Assert.Null(unknown.StoreId);
        Assert.NotEqual("Matched", unknown.Kind);
        Assert.Contains(ResolutionReasons.StoreCodeUnknown, unknown.Reasons);
        Assert.Contains(ResolutionReasons.StoreConflict, unknown.Reasons);
        // An unknown code at the address of a store without a code: still not that store (it may be another one), reported as unknown.
        var unknownAtPlain = await resolver.ResolveAsync(new PrintedMerchant(uncoded, $"Via Libera {sfx[..3]} 4", null, "QQ" + sfx[..4]), default);
        Assert.Null(unknownAtPlain.StoreId);
        Assert.Contains(ResolutionReasons.StoreCodeUnknown, unknownAtPlain.Reasons);
        Assert.DoesNotContain(ResolutionReasons.StoreConflict, unknownAtPlain.Reasons);
        Assert.Contains(plain, unknownAtPlain.Candidates.Select(row => row.StoreId));
        // R1-2: the known code with the full printed line, and the street alone without a code, are the same store.
        var full = await resolver.ResolveAsync(new PrintedMerchant(coded, $"Via Codice {sfx[..3]} 8, 00100 Roma RM", null, "c1" + sfx[..4]), default);
        Assert.Equal(("Matched", store), (full.Kind, full.StoreId));
        var street = await resolver.ResolveAsync(new PrintedMerchant(coded, $"V. Codice {sfx[..3]} n. 8"), default);
        Assert.Equal(("Matched", store), (street.Kind, street.StoreId));
        var line = await resolver.ResolveAsync(new PrintedMerchant(uncoded, $"Via Libera {sfx[..3]} 4 - 00100 Roma (RM)"), default);
        Assert.Equal(("Matched", plain), (line.Kind, line.StoreId));
    }

    // ---- R1-2: street-only and full-line addresses are one store at approval ---------------------------------------------

    [PostgresFact]
    public async Task A_full_printed_line_and_the_street_alone_are_the_same_store_at_approval()
    {
        using var a = await LoginAsync(Fixture.AccountA);
        using var b = await LoginAsync(Fixture.AccountB);
        var sfx = Suffix();
        await DecideAsync(a, "Catalog", true);
        var chain = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Dedup {sfx}", country = "IT" });
        var known = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = chain, address = $"Via Dedup {sfx[..3]} 5", postalCode = "00100" });

        var same = await SubmittedAsync(a, [new { key = "store", type = "Store", chainId = chain, address = $"Via Dedup {sfx[..3]}, 5, 00100 Roma RM", postalCode = "00100" }]);
        using var reused = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{same.Id}/approve", new { expectedVersion = same.Version });
        Assert.Equal(HttpStatusCode.OK, reused.StatusCode);
        var mapping = Assert.Single((await BodyAsync(reused)).GetProperty("mappings").EnumerateArray());
        Assert.Equal((known, true), (mapping.GetProperty("canonicalId").GetGuid(), mapping.GetProperty("reused").GetBoolean()));

        // Same street and civic number with another postal code is another place: a new store.
        var elsewhere = await SubmittedAsync(a, [new { key = "store", type = "Store", chainId = chain, address = $"Via Dedup {sfx[..3]} 5", postalCode = "00200" }]);
        using var created = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{elsewhere.Id}/approve", new { expectedVersion = elsewhere.Version });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var fresh = Assert.Single((await BodyAsync(created)).GetProperty("mappings").EnumerateArray());
        Assert.False(fresh.GetProperty("reused").GetBoolean());
        Assert.NotEqual(known, fresh.GetProperty("canonicalId").GetGuid());
    }

    // ---- R1-3 / R2-L4: revocation suspends approved retailer records -----------------------------------------------------

    [PostgresFact]
    public async Task Revoking_the_only_source_of_approved_retailer_records_suspends_them_for_curator_review()
    {
        // R7-L7: a workspace of its own, so the revocation never races another test's authorizations.
        var owner = await Fixture.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var b = await LoginAsync(Fixture.AccountB);
        using var peer = await LoginAsync(Fixture.PeerWorkspace);
        var sfx = Suffix();
        var name = $"Insegna Revoca {sfx}";
        var address = $"Via Revoca {sfx[..3]} 3";
        await DecideAsync(a, "Catalog", true);
        var bundle = await SubmittedAsync(a, Bundle(name, Digits(11), $"RV-{sfx[..4]}", address));
        using var approved = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle.Id}/approve", new { expectedVersion = bundle.Version });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var ids = (await BodyAsync(approved)).GetProperty("mappings").EnumerateArray()
            .ToDictionary(row => row.GetProperty("key").GetString()!, row => row.GetProperty("canonicalId").GetGuid());
        var (chain, legal, store) = (ids["chain"], ids["legal"], ids["store"]);
        using (var visible = await peer.Http.GetAsync($"/api/v1/catalog/stores/{store}")) Assert.Equal(HttpStatusCode.OK, visible.StatusCode);

        {
            await DecideAsync(a, "Catalog", false);

            await using (var scope = Fixture.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
                Assert.Equal(CatalogStatus.Conflicting, (await db.RetailChains.AsNoTracking().SingleAsync(row => row.Id == chain)).Status);
                Assert.Equal(CatalogStatus.Conflicting, (await db.RetailerLegalEntities.AsNoTracking().SingleAsync(row => row.Id == legal)).Status);
                var row = await db.Stores.AsNoTracking().SingleAsync(item => item.Id == store);
                Assert.Equal((CatalogStatus.Conflicting, false), (row.Status, row.IsVerified));
                Assert.Equal(3, await db.CatalogAuditEvents.CountAsync(item => (item.EntityId == chain || item.EntityId == legal || item.EntityId == store) &&
                    item.Action == "SuspendedSourceRevoked" && item.ActorId == owner.Id));

                // Suspended records leave reads, resolution and new links.
                var resolver = scope.ServiceProvider.GetRequiredService<StoreResolver>();
                var resolution = await resolver.ResolveAsync(new PrintedMerchant(name, address), default);
                Assert.Equal(("Unresolved", (Guid?)null), (resolution.Kind, resolution.StoreId));
                Assert.Contains(ResolutionReasons.UnknownChain, resolution.Reasons);
            }
            foreach (var url in new[] { $"/api/v1/catalog/stores/{store}", $"/api/v1/catalog/retail-chains/{chain}", $"/api/v1/catalog/legal-entities/{legal}" })
            {
                using var hidden = await peer.Http.GetAsync(url);
                Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
            }
            var receipt = await NewReceiptAsync(a, null, $"Altra Insegna {sfx}", address, null);
            using var link = await PatchStoreAsync(a, receipt, store, "1");
            Assert.Equal(HttpStatusCode.UnprocessableEntity, link.StatusCode);
            Assert.Equal("invalid_receipt_store", (await BodyAsync(link)).GetProperty("code").GetString());

            // Curator review: three SourceRevoked items; reinstating chain and store makes the store visible again.
            var items = (await GetAsync(b, "/api/v1/catalog/review/items?limit=100")).EnumerateArray()
                .Where(row => row.GetProperty("entityId").GetGuid() is var id && (id == chain || id == legal || id == store)).ToArray();
            Assert.Equal(3, items.Length);
            Assert.All(items, row => Assert.Equal(("SourceRevoked", "Conflicting"), (row.GetProperty("reason").GetString(), row.GetProperty("currentRecordStatus").GetString())));
            foreach (var item in items.Where(row => row.GetProperty("entityId").GetGuid() != legal))
            {
                using var reinstated = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/items/{item.GetProperty("id").GetGuid()}/resolve", new { resolution = "Reinstate" });
                Assert.Equal("Verified", (await BodyAsync(reinstated)).GetProperty("currentRecordStatus").GetString());
            }
            using var back = await peer.Http.GetAsync($"/api/v1/catalog/stores/{store}");
            Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        }
    }

    // ---- R1-4 / R2-L2 + R1-10: bare VAT, unknown chain, prefill of a manual receipt ----------------------------------------

    [PostgresFact]
    public async Task A_bare_vat_number_keeps_all_its_digits_and_a_manual_receipt_has_no_store_code()
    {
        using var a = await LoginAsync(Fixture.AccountA);
        using var b = await LoginAsync(Fixture.AccountB);
        var sfx = Suffix();
        var vat = Digits(11);
        Assert.Equal(vat, RetailerNormalizer.Vat(vat, null));
        Assert.Equal(vat, RetailerNormalizer.Vat(vat, ""));
        Assert.Equal(vat, RetailerNormalizer.Vat($"IT {vat}", "IT"));
        Assert.Equal("IT" + vat, RetailerNormalizer.Vat("IT" + vat, "FR"));
        var legal = await CreatedIdAsync(b, "/api/v1/catalog/legal-entities", new { legalName = $"Societa Nuda {sfx}", country = "IT", vatNumber = vat });

        var receipt = await NewReceiptAsync(a, null, $"Insegna Nuda {sfx}", $"Via Nuda {sfx[..3]} 1, 00100 Roma", vat);
        var prefill = await GetAsync(a, $"/api/v1/catalog/retailer-proposals/prefill?receiptId={receipt.Receipt}&draftId={receipt.Draft}");
        var printed = prefill.GetProperty("printed");
        Assert.Equal((vat, "IT"), (printed.GetProperty("vatNumber").GetString(), printed.GetProperty("country").GetString()));
        Assert.Equal($"Via Nuda {sfx[..3]} 1", printed.GetProperty("street").GetString());
        Assert.Equal(legal, prefill.GetProperty("legalEntity").GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, prefill.GetProperty("chain").ValueKind);
        Assert.Contains("UnknownChain", prefill.GetProperty("resolution").GetProperty("reasons").EnumerateArray().Select(row => row.GetString()));

        // Published and read without a draft: the revision's source draft is used; a manual receipt has no extraction, so no code.
        await ConfirmAsync(a, receipt);
        var published = await GetAsync(a, $"/api/v1/catalog/retailer-proposals/prefill?receiptId={receipt.Receipt}");
        Assert.Equal(JsonValueKind.Null, published.GetProperty("printed").GetProperty("storeCode").ValueKind);
        Assert.Equal(legal, published.GetProperty("legalEntity").GetProperty("id").GetGuid());
    }

    // ---- R2-L1: reuse only on the exact name; an alias match is the curator's decision ----------------------------------

    [PostgresFact]
    public async Task A_proposed_chain_that_only_matches_an_alias_needs_an_explicit_curator_mapping()
    {
        using var a = await LoginAsync(Fixture.AccountA);
        using var b = await LoginAsync(Fixture.AccountB);
        var sfx = Suffix();
        await DecideAsync(a, "Catalog", true);
        var chain = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Vera {sfx}", country = "IT", aliases = new[] { $"Sigla Viva {sfx}" } });

        var bundle = await SubmittedAsync(a, [new { key = "chain", type = "RetailChain", name = $"sigla viva {sfx}", country = "IT", aliases = Array.Empty<string>() }]);
        using var refused = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle.Id}/approve", new { expectedVersion = bundle.Version });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var problem = await BodyAsync(refused);
        Assert.Equal(("retail_chain_alias_match", "chain"), (problem.GetProperty("code").GetString(), problem.GetProperty("key").GetString()));
        Assert.Equal([chain], problem.GetProperty("candidateIds").EnumerateArray().Select(row => row.GetGuid()).ToArray());

        using var mapped = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle.Id}/approve",
            new { expectedVersion = bundle.Version, mappings = new[] { new { key = "chain", reuseCanonicalId = chain } } });
        Assert.Equal(HttpStatusCode.OK, mapped.StatusCode);
        var item = Assert.Single((await BodyAsync(mapped)).GetProperty("mappings").EnumerateArray());
        Assert.Equal((chain, true), (item.GetProperty("canonicalId").GetGuid(), item.GetProperty("reused").GetBoolean()));
        await using var scope = Fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        Assert.False(await db.RetailChains.AnyAsync(row => row.NormalizedName == $"SIGLA VIVA {sfx.ToUpperInvariant()}"));
    }

    // ---- R2-M1: a store of another known chain is refused on the draft and on the relink -------------------------------

    [PostgresFact]
    public async Task A_store_of_another_known_chain_is_refused_on_the_draft_and_on_the_relink()
    {
        using var a = await LoginAsync(Fixture.AccountA);
        using var b = await LoginAsync(Fixture.AccountB);
        var sfx = Suffix();
        var name = $"Catena Uno {sfx}";
        var one = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = name, country = "IT" });
        var two = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Due {sfx}", country = "IT" });
        var storeOne = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = one, address = $"Via Uno {sfx[..3]} 1" });
        var storeTwo = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = two, address = $"Via Due {sfx[..3]} 2" });

        // The printed merchant name is a verified chain: only its stores can be chosen.
        var receipt = await NewReceiptAsync(a, null, name, $"Via Uno {sfx[..3]} 1", null);
        using var wrong = await PatchStoreAsync(a, receipt, storeTwo, "1");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        Assert.Equal("store_chain_mismatch", (await BodyAsync(wrong)).GetProperty("code").GetString());
        using var right = await PatchStoreAsync(a, receipt, storeOne, "1");
        Assert.Equal(HttpStatusCode.OK, right.StatusCode);
        var revision = await ConfirmAsync(a, receipt, 2);

        var preview = await GetAsync(a, $"/api/v1/catalog/store-relink-preview?storeId={storeTwo}&receiptId={receipt.Receipt}");
        var item = Assert.Single(preview.GetProperty("receipts").EnumerateArray());
        Assert.Equal(("Pending", "StoreChainMismatch", false), (item.GetProperty("state").GetString(), item.GetProperty("pendingReason").GetString(),
            item.GetProperty("selectable").GetBoolean()));
        using var relink = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/store-relink",
            new { storeId = storeTwo, selections = new[] { new { receiptId = receipt.Receipt, expectedRevisionId = revision } } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, relink.StatusCode);
        var problem = await BodyAsync(relink);
        Assert.Equal(("store_chain_mismatch", receipt.Receipt), (problem.GetProperty("code").GetString(), problem.GetProperty("receiptId").GetGuid()));

        // A document of an unknown chain may be attached to any chain: the owner establishes it.
        var unknown = await NewReceiptAsync(a, null, $"Insegna Ignota {sfx}", "Via Ignota 1", null);
        using var free = await PatchStoreAsync(a, unknown, storeTwo, "1");
        Assert.Equal(HttpStatusCode.OK, free.StatusCode);
    }

    // ---- R1-7 / R1-8: the relink recomputes the fingerprint and flags possible duplicates ------------------------------

    [PostgresFact]
    public async Task The_relink_preview_flags_a_possible_duplicate_and_the_relink_recomputes_the_fingerprint()
    {
        using var a = await LoginAsync(Fixture.AccountA);
        using var b = await LoginAsync(Fixture.AccountB);
        var sfx = Suffix();
        var chain = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Doppia {sfx}", country = "IT" });
        var store = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = chain, address = $"Via Doppia {sfx[..3]} 2" });
        var (merchant, address, number) = ($"Insegna Doppia {sfx}", $"Via Doppia {sfx[..3]} 2", Guid.NewGuid().ToString("N"));

        // Same printed header twice: the first with the store, the second storeless (another fingerprint, so no duplicate yet).
        var first = await NewReceiptAsync(a, store, merchant, address, null, number: number);
        await ConfirmAsync(a, first);
        var second = await NewReceiptAsync(a, null, merchant, address, null, number: number);
        var revision = await ConfirmAsync(a, second);

        var preview = await GetAsync(a, $"/api/v1/catalog/store-relink-preview?storeId={store}&receiptId={second.Receipt}");
        var item = Assert.Single(preview.GetProperty("receipts").EnumerateArray());
        Assert.Equal(("Ready", true), (item.GetProperty("state").GetString(), item.GetProperty("possibleDuplicate").GetBoolean()));
        Assert.Equal([first.Receipt], item.GetProperty("duplicateReceiptIds").EnumerateArray().Select(row => row.GetGuid()).ToArray());

        string? expected;
        await using (var scope = Fixture.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(Fixture.AccountA.WorkspaceId!.Value);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var prior = await db.ReceiptRevisions.AsNoTracking().SingleAsync(row => row.Id == revision);
            expected = ReceiptFingerprint.For(store, prior.MerchantName, prior.MerchantAddress, prior.PurchaseDate, prior.ReceiptNumber,
                prior.DeclaredTotal, prior.Currency);
            var firstRevision = await db.ReceiptRevisions.AsNoTracking().Where(row => row.ReceiptId == first.Receipt).SingleAsync();
            Assert.NotNull(expected);
            Assert.Equal(expected, firstRevision.FiscalFingerprint);
            Assert.NotEqual(expected, prior.FiscalFingerprint);
        }

        // The relink is still the owner's decision: allowed, nothing merged, and the new revision carries the store-scoped fingerprint.
        using var relinked = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/store-relink",
            new { storeId = store, selections = new[] { new { receiptId = second.Receipt, expectedRevisionId = revision } } });
        Assert.Equal(HttpStatusCode.OK, relinked.StatusCode);
        var current = Assert.Single((await BodyAsync(relinked)).GetProperty("receipts").EnumerateArray()).GetProperty("revisionId").GetGuid();
        await using (var scope = Fixture.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(Fixture.AccountA.WorkspaceId!.Value);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            Assert.Equal(expected, (await db.ReceiptRevisions.AsNoTracking().SingleAsync(row => row.Id == current)).FiscalFingerprint);
            Assert.Equal(2, await db.Receipts.AsNoTracking().CountAsync(row => (row.Id == first.Receipt || row.Id == second.Receipt) && row.Status != ReceiptStatus.Voided));
        }
    }

    // ---- Relink refuses receipts with an open working draft or voided -------------------------------------------------

    [PostgresFact]
    public async Task The_relink_refuses_a_receipt_with_an_open_working_draft_or_voided()
    {
        using var a = await LoginAsync(Fixture.AccountA);
        using var b = await LoginAsync(Fixture.AccountB);
        var sfx = Suffix();
        var chain = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Stato {sfx}", country = "IT" });
        var store = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = chain, address = $"Via Stato {sfx[..3]} 1" });

        var revised = await NewReceiptAsync(a, null, $"Insegna Stato {sfx}", "Via Stato 1", null);
        var (revisedRevision, revisedVersion) = await ConfirmedAsync(a, revised);
        using (var revise = await SendAsync(a, HttpMethod.Post, $"/api/v1/receipts/{revised.Receipt}/revise", new { reason = "Fixture correction" },
                   Guid.NewGuid().ToString("N"), revisedVersion.ToString()))
            Assert.Equal(HttpStatusCode.Created, revise.StatusCode);
        await AssertRelinkRefusedAsync(revised.Receipt, revisedRevision, "WorkingDraftOpen", "working_draft_open");

        var voided = await NewReceiptAsync(a, null, $"Insegna Stato {sfx}", "Via Stato 1", null);
        var (voidedRevision, voidedVersion) = await ConfirmedAsync(a, voided);
        using (var cancel = await SendAsync(a, HttpMethod.Post, $"/api/v1/receipts/{voided.Receipt}/void", new { reason = "Fixture void" },
                   Guid.NewGuid().ToString("N"), voidedVersion.ToString()))
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        await AssertRelinkRefusedAsync(voided.Receipt, voidedRevision, "ReceiptVoided", "receipt_voided");

        async Task AssertRelinkRefusedAsync(Guid receipt, Guid revision, string reason, string code)
        {
            var preview = await GetAsync(a, $"/api/v1/catalog/store-relink-preview?storeId={store}&receiptId={receipt}");
            var item = Assert.Single(preview.GetProperty("receipts").EnumerateArray());
            Assert.Equal(("Pending", reason, false), (item.GetProperty("state").GetString(), item.GetProperty("pendingReason").GetString(),
                item.GetProperty("selectable").GetBoolean()));
            using var refused = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/store-relink",
                new { storeId = store, selections = new[] { new { receiptId = receipt, expectedRevisionId = revision } } });
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal(code, (await BodyAsync(refused)).GetProperty("code").GetString());
        }
    }

    // ---- R1-6: two bundles approving the same new chain at once create it once ----------------------------------------

    [PostgresFact]
    public async Task Two_bundles_approved_at_once_with_the_same_new_chain_create_it_once()
    {
        using var a = await LoginAsync(Fixture.AccountA);
        using var b = await LoginAsync(Fixture.AccountB);
        using var peer = await LoginAsync(Fixture.PeerWorkspace);
        var sfx = Suffix();
        await DecideAsync(a, "Catalog", true);
        await DecideAsync(peer, "Catalog", true);
        var name = $"Catena Gara {sfx}";
        // Two contributors propose the same new chain; both bundles are approved at the same time.
        var first = await SubmittedAsync(a, [new { key = "chain", type = "RetailChain", name, country = "IT", aliases = Array.Empty<string>() }]);
        var second = await SubmittedAsync(peer, [new { key = "chain", type = "RetailChain", name = name.ToUpperInvariant(), country = "IT", aliases = Array.Empty<string>() }]);
        Assert.NotEqual(first.Id, second.Id);

        var responses = await Task.WhenAll(
            SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{first.Id}/approve", new { expectedVersion = first.Version }),
            SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{second.Id}/approve", new { expectedVersion = second.Version }));
        var mappings = new List<JsonElement>();
        foreach (var response in responses)
        {
            using (response)
            {
                Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
                mappings.Add(Assert.Single((await BodyAsync(response)).GetProperty("mappings").EnumerateArray()));
            }
        }
        Assert.Single(mappings.Select(row => row.GetProperty("canonicalId").GetGuid()).Distinct());
        Assert.Equal(1, mappings.Count(row => !row.GetProperty("reused").GetBoolean()));
        await using var scope = Fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        Assert.Equal(1, await db.RetailChains.CountAsync(row => row.Country == "IT" && row.NormalizedName == RetailerNormalizer.NameKey(name)));
        await DecideAsync(peer, "Catalog", false);
    }

    // ---- R1-9 / R2-L5: the backfill reports collisions instead of merging ---------------------------------------------

    [PostgresFact]
    public async Task The_key_backfill_reports_collisions_to_the_curator_and_never_merges()
    {
        using var b = await LoginAsync(Fixture.AccountB);
        var sfx = Suffix();
        var chain = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Collisione {sfx}", country = "IT" });
        var coded = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = chain, storeCode = "K1" + sfx[..4], address = $"Via Collisione {sfx[..3]} 7", postalCode = "00100" });
        var twinChain = Guid.NewGuid();
        var otherTwin = Guid.NewGuid();
        var twinStore = Guid.NewGuid();
        await using (var seed = Fixture.Services.CreateAsyncScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<BasketDbContext>();
            // Written before X4: no name key yet, and an address key of another normalizer (postal code and city included).
            db.RetailChains.Add(new RetailChain { Id = twinChain, CanonicalName = $"catena  collisione {sfx}!", Country = "IT" });
            db.RetailChains.Add(new RetailChain { Id = otherTwin, CanonicalName = $"CATENA COLLISIONE {sfx}.", Country = "IT" });
            db.Stores.Add(new Store
            {
                Id = twinStore, ChainId = chain, Address = $"Via Collisione {sfx[..3]} 7, 00100 Roma", PostalCode = "00100", Country = "IT", IsVerified = true,
                NormalizedAddress = $"VIA COLLISIONE {sfx[..3].ToUpperInvariant()} 7 00100 ROMA"
            });
            await db.SaveChangesAsync();
        }

        RetailerKeyBackfillReport report;
        await using (var scope = Fixture.Services.CreateAsyncScope())
            report = await RetailerKeyBackfill.RunAsync(scope.ServiceProvider.GetRequiredService<BasketDbContext>(), default);
        Assert.StartsWith("backfill-", report.CorrelationId);
        Assert.Contains(new RetailerKeyCollision("RetailChain", twinChain, chain, RetailerNormalizer.NameKey($"Catena Collisione {sfx}")!), report.Collisions);
        Assert.Contains(new RetailerKeyCollision("RetailChain", otherTwin, chain, RetailerNormalizer.NameKey($"Catena Collisione {sfx}")!), report.Collisions);
        Assert.Contains(new RetailerKeyCollision("Store", twinStore, coded, $"VIA COLLISIONE {sfx[..3].ToUpperInvariant()} 7"), report.Collisions);

        await using (var scope = Fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            // Nothing merged: the chain keeps no key (unique per country), the store gets the new key and both stay verified.
            var twin = await db.RetailChains.AsNoTracking().SingleAsync(row => row.Id == twinChain);
            Assert.Equal((null, CatalogStatus.Verified), (twin.NormalizedName, twin.Status));
            var store = await db.Stores.AsNoTracking().SingleAsync(row => row.Id == twinStore);
            Assert.Equal(($"VIA COLLISIONE {sfx[..3].ToUpperInvariant()} 7", AddressNormalizer.Version, true), (store.NormalizedAddress, store.AddressNormalizerVersion, store.IsVerified));
            var audits = await db.CatalogAuditEvents.AsNoTracking().Where(row => (row.EntityId == twinChain || row.EntityId == otherTwin || row.EntityId == twinStore) &&
                row.Action == "KeyCollisionReported").ToListAsync();
            Assert.Equal(3, audits.Count);
            Assert.All(audits, row => Assert.Equal((report.CorrelationId, (Guid?)null), (row.CorrelationId, row.ActorId)));
        }

        // A second run reports the chains again (their items are still open) but opens no second review item.
        await using (var scope = Fixture.Services.CreateAsyncScope())
        {
            var again = await RetailerKeyBackfill.RunAsync(scope.ServiceProvider.GetRequiredService<BasketDbContext>(), default);
            Assert.Contains(again.Collisions, row => row.EntityId == twinChain);
            Assert.Contains(again.Collisions, row => row.EntityId == otherTwin);
            Assert.DoesNotContain(again.Collisions, row => row.EntityId == twinStore);
        }
        // Looked up directly: the shared review queue lists the oldest open items first and other tests leave theirs open.
        CatalogReviewItem[] items;
        await using (var scope = Fixture.Services.CreateAsyncScope())
            items = await scope.ServiceProvider.GetRequiredService<BasketDbContext>().CatalogReviewItems.AsNoTracking()
                .Where(row => row.EntityId == twinChain || row.EntityId == otherTwin || row.EntityId == twinStore).ToArrayAsync();
        Assert.Equal(3, items.Length);
        Assert.All(items, row => Assert.Equal((RetailerKeyBackfill.CollisionReason, ReviewItemStatus.Open), (row.Reason, row.Status)));
        Guid ItemOf(Guid entity) => items.Single(row => row.EntityId == entity).Id;

        // The curator decides both ways: one chain is acknowledged as a distinct record, the other duplicate is deprecated.
        using (var kept = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/items/{ItemOf(twinChain)}/resolve", new { resolution = "Reinstate" }))
            Assert.Equal("Verified", (await BodyAsync(kept)).GetProperty("currentRecordStatus").GetString());
        using (var retired = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/items/{ItemOf(otherTwin)}/resolve", new { resolution = "Deprecate" }))
            Assert.Equal("Deprecated", (await BodyAsync(retired)).GetProperty("currentRecordStatus").GetString());
        // R7-M1: a collision item whose record was retired another way is still closable (either answer), and the record is untouched.
        await using (var scope = Fixture.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<BasketDbContext>().Database
                .ExecuteSqlAsync($"UPDATE catalog.stores SET status = 'Deprecated', is_verified = false WHERE id = {twinStore}");
        using (var closed = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/items/{ItemOf(twinStore)}/resolve", new { resolution = "Reinstate" }))
        {
            Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
            var view = await BodyAsync(closed);
            Assert.Equal(("Resolved", "Deprecated"), (view.GetProperty("status").GetString(), view.GetProperty("currentRecordStatus").GetString()));
        }

        // R7-M1: once the curator decided, a later backfill run neither reports these records again nor opens a new item.
        await using (var scope = Fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var third = await RetailerKeyBackfill.RunAsync(db, default);
            Assert.DoesNotContain(third.Collisions, row => row.EntityId == twinChain || row.EntityId == otherTwin || row.EntityId == twinStore);
            var all = await db.CatalogReviewItems.AsNoTracking().Where(row => row.EntityId == twinChain || row.EntityId == otherTwin || row.EntityId == twinStore).ToListAsync();
            Assert.Equal(3, all.Count);
            Assert.All(all, row => Assert.Equal(ReviewItemStatus.Resolved, row.Status));
            Assert.Equal(CatalogStatus.Deprecated, (await db.Stores.AsNoTracking().SingleAsync(row => row.Id == twinStore)).Status);
            Assert.Single(await db.CatalogAuditEvents.AsNoTracking().Where(row => row.EntityId == twinStore && row.Action == "CollisionClosed").ToListAsync());
            Assert.Equal((null, CatalogStatus.Verified), await db.RetailChains.AsNoTracking().Where(row => row.Id == twinChain)
                .Select(row => new ValueTuple<string?, CatalogStatus>(row.NormalizedName, row.Status)).SingleAsync());
        }
    }

    // ---- R2-L3: an idempotent replay answers with the ETag of the original response -----------------------------------

    [PostgresFact]
    public async Task An_idempotent_replay_returns_the_original_etag()
    {
        using var b = await LoginAsync(Fixture.AccountB);
        var sfx = Suffix();
        var chain = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Replay {sfx}", country = "IT" });
        var key = Guid.NewGuid().ToString("N");
        using var added = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/retail-chains/{chain}/aliases", new { alias = $"Sigla Replay {sfx}" }, key, "1");
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        Assert.Equal("\"2\"", added.Headers.ETag!.Tag);
        using var replay = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/retail-chains/{chain}/aliases", new { alias = $"Sigla Replay {sfx}" }, key, "1");
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal("true", replay.Headers.GetValues("Idempotent-Replayed").Single());
        Assert.Equal("\"2\"", replay.Headers.ETag!.Tag);

        var store = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = chain, address = $"Via Replay {sfx[..3]} 1" });
        var editKey = Guid.NewGuid().ToString("N");
        using var edited = await SendAsync(b, HttpMethod.Put, $"/api/v1/catalog/stores/{store}", new { address = $"Via Replay {sfx[..3]} 2" }, editKey, "1");
        Assert.Equal("\"2\"", edited.Headers.ETag!.Tag);
        using var editReplay = await SendAsync(b, HttpMethod.Put, $"/api/v1/catalog/stores/{store}", new { address = $"Via Replay {sfx[..3]} 2" }, editKey, "1");
        Assert.Equal(("true", "\"2\""), (editReplay.Headers.GetValues("Idempotent-Replayed").Single(), editReplay.Headers.ETag!.Tag));
    }

    // ---- Coordinator addition: server-side store search ---------------------------------------------------------------

    [PostgresFact]
    public async Task Stores_are_searched_on_the_server_by_address_city_postal_code_and_code_with_keyset_paging()
    {
        using var a = await LoginAsync(Fixture.AccountA);
        using var b = await LoginAsync(Fixture.AccountB);
        var sfx = Suffix();
        var chain = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Cerca {sfx}", country = "IT" });
        var other = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Altrove {sfx}", country = "IT" });
        var first = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = chain, address = $"Via Cerca {sfx[..4]} 1", postalCode = "00100", city = $"Cercopoli {sfx[..4]}" });
        var second = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = chain, address = $"P.zza Cerca {sfx[..4]} 2", postalCode = "00200" });
        var coded = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = chain, storeCode = "SRC" + sfx[..5], address = "Via Diversa 9" });
        var elsewhere = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = other, address = $"Via Cerca {sfx[..4]} 1" });

        // POST with a JSON body (R8-L1): the query may hold a printed address, so it stays out of URLs and access logs.
        async Task<(Guid[] Ids, string? Next)> SearchAsync(string q, Guid? chainId = null, string? cursor = null, int? limit = null)
        {
            using var response = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/stores/search", new { q, chainId, cursor, limit });
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            var page = await BodyAsync(response);
            return (page.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToArray(), page.GetProperty("nextCursor").GetString());
        }

        // The normalized address words match whatever the printed abbreviation; the chain filter narrows.
        Assert.Equal(new[] { first, second, elsewhere }.Order(), (await SearchAsync($"cerca {sfx[..4]}")).Ids.Order());
        Assert.Equal(new[] { first, second }.Order(), (await SearchAsync($"cerca {sfx[..4]}", chain)).Ids.Order());
        Assert.Equal([second], (await SearchAsync($"piazza cerca {sfx[..4]}", chain)).Ids);
        Assert.Equal([first], (await SearchAsync($"cercopoli {sfx[..4]}")).Ids);
        Assert.Equal([second], (await SearchAsync("00200", chain)).Ids);
        Assert.Equal([coded], (await SearchAsync($"src{sfx[..5]}")).Ids);
        // R8-L4: words shorter than 2 characters are ignored (they would match almost every row), never an empty result. (A single
        // letter right after a number is a civic letter and joins it, as in an address: "12 a" is "12A".)
        Assert.Equal(new[] { first, second }.Order(), (await SearchAsync("a cerca , x", chain)).Ids.Order());

        // Keyset paging: two pages of one, no repeats, no gaps.
        var page1 = await SearchAsync($"cerca {sfx[..4]}", chain, limit: 1);
        Assert.NotNull(page1.Next);
        var page2 = await SearchAsync($"cerca {sfx[..4]}", chain, page1.Next, 1);
        Assert.Null(page2.Next);
        Assert.Equal(new[] { first, second }.Order(), page1.Ids.Concat(page2.Ids).Order());

        foreach (var (body, code) in new object[]
                 {
                     new { q = "cerca", cursor = "not-a-cursor" }, new { q = "cerca", limit = 0 }, new { q = " ,," }, new { q = "a b" },
                     new { q = "cerca", chainId = Guid.Empty }
                 }.Zip(new[] { "invalid_cursor", "invalid_limit", "invalid_catalog_text", "invalid_catalog_text", "unknown_retail_chain" }))
        {
            using var bad = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/stores/search", body);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
            Assert.Equal(code, (await BodyAsync(bad)).GetProperty("code").GetString());
        }

        // The body is bounded and strict: too large (declared or chunked) is a 413, malformed or with unknown members a 400,
        // another media type a 415; without the antiforgery token the POST is refused before the handler.
        foreach (var (content, status, code) in new (HttpContent, HttpStatusCode, string?)[]
                 {
                     (new StringContent($"{{\"q\":\"{new string('x', 5000)}\"}}", System.Text.Encoding.UTF8, "application/json"), HttpStatusCode.RequestEntityTooLarge, "payload_too_large"),
                     (new ChunkedJson($"{{\"q\":\"{new string('x', 5000)}\"}}"), HttpStatusCode.RequestEntityTooLarge, "payload_too_large"),
                     (new StringContent("{\"q\":", System.Text.Encoding.UTF8, "application/json"), HttpStatusCode.BadRequest, "invalid_body"),
                     (new StringContent("{\"q\":\"cerca\",\"address\":\"x\"}", System.Text.Encoding.UTF8, "application/json"), HttpStatusCode.BadRequest, "invalid_body"),
                     (new StringContent("null", System.Text.Encoding.UTF8, "application/json"), HttpStatusCode.BadRequest, "invalid_body"),
                     (new StringContent("q=cerca", System.Text.Encoding.UTF8, "text/plain"), HttpStatusCode.UnsupportedMediaType, null)
                 })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/catalog/stores/search") { Content = content };
            request.Headers.Add("X-CSRF-TOKEN", a.Token);
            using var response = await a.Http.SendAsync(request);
            Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            if (code is not null) Assert.Equal(code, (await BodyAsync(response)).GetProperty("code").GetString());
        }
        using (var noToken = await a.Http.PostAsync("/api/v1/catalog/stores/search", System.Net.Http.Json.JsonContent.Create(new { q = "cerca" })))
            Assert.False(noToken.IsSuccessStatusCode);
        using (var legacy = await a.Http.GetAsync($"/api/v1/catalog/stores/search?q=cerca"))
            Assert.True(legacy.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound, $"GET search -> {(int)legacy.StatusCode}");
    }

    /// <summary>A JSON body sent without a Content-Length (chunked): the bound must hold on the bytes actually read.</summary>
    private sealed class ChunkedJson : HttpContent
    {
        private readonly byte[] bytes;

        public ChunkedJson(string json)
        {
            bytes = System.Text.Encoding.UTF8.GetBytes(json);
            Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        }

        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => stream.WriteAsync(bytes).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    // ---- Coordinator addition: the curator may change the legal entity of a store, never its chain ----------------------

    [PostgresFact]
    public async Task A_curator_changes_the_legal_entity_of_a_store_within_its_country_and_never_its_chain()
    {
        using var b = await LoginAsync(Fixture.AccountB);
        var sfx = Suffix();
        var chain = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Societa {sfx}", country = "IT" });
        var first = await CreatedIdAsync(b, "/api/v1/catalog/legal-entities", new { legalName = $"Prima Societa {sfx}", country = "IT", vatNumber = Digits(11) });
        var second = await CreatedIdAsync(b, "/api/v1/catalog/legal-entities", new { legalName = $"Seconda Societa {sfx}", country = "IT", vatNumber = Digits(11) });
        var foreign = await CreatedIdAsync(b, "/api/v1/catalog/legal-entities", new { legalName = $"Societe {sfx}", country = "FR", vatNumber = Digits(11) });
        var store = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = chain, legalEntityId = first, address = $"Via Societa {sfx[..3]} 1" });

        using var changed = await SendAsync(b, HttpMethod.Put, $"/api/v1/catalog/stores/{store}", new { legalEntityId = second, address = $"Via Societa {sfx[..3]} 1" }, ifMatch: "1");
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal((second, "\"2\""), ((await BodyAsync(changed)).GetProperty("legalEntityId").GetGuid(), changed.Headers.ETag!.Tag));
        foreach (var (legal, code) in new[] { (foreign, "legal_entity_country_mismatch"), (Guid.NewGuid(), "unknown_legal_entity") })
        {
            using var refused = await SendAsync(b, HttpMethod.Put, $"/api/v1/catalog/stores/{store}", new { legalEntityId = legal, address = $"Via Societa {sfx[..3]} 1" }, ifMatch: "2");
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            Assert.Equal(code, (await BodyAsync(refused)).GetProperty("code").GetString());
        }
        using var chainChange = await SendAsync(b, HttpMethod.Put, $"/api/v1/catalog/stores/{store}", new { chainId = Guid.NewGuid(), address = $"Via Societa {sfx[..3]} 1" }, ifMatch: "2");
        // The chain is not an editable field: the request is refused (400 in production; the test host surfaces the binding error).
        Assert.False(chainChange.IsSuccessStatusCode);

        await using var scope = Fixture.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var row = await db.Stores.AsNoTracking().SingleAsync(item => item.Id == store);
        Assert.Equal((chain, (Guid?)second), (row.ChainId, row.LegalEntityId));
        var audit = Assert.Single(await db.CatalogAuditEvents.AsNoTracking().Where(item => item.EntityId == store && item.Action == "Updated").ToListAsync());
        Assert.Contains("LegalEntityId", audit.DeltaJson);
    }

    private static async Task<(Guid Revision, long ReceiptVersion)> ConfirmedAsync(Client client, NewReceipt receipt)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/receipts/{receipt.Receipt}/drafts/{receipt.Draft}/confirm")
            { Content = System.Net.Http.Json.JsonContent.Create(new { }) };
        request.Headers.Add("X-CSRF-TOKEN", client.Token);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        request.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        using var response = await client.Http.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await BodyAsync(response);
        return (body.GetProperty("revisionId").GetGuid(), body.GetProperty("receiptVersion").GetInt64());
    }
}
