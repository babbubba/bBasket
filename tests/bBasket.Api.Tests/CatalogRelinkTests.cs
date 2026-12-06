using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>T24 phase B: line links, automatic and explicit relink, product merge and format change.</summary>
[Collection(nameof(IdentityDatabase))]
public sealed class CatalogRelinkTests(IdentityDatabase factory)
{
    private sealed record Client(HttpClient Http, string Token) : IDisposable
    {
        public void Dispose() => Http.Dispose();
    }

    [PostgresFact]
    public async Task Approved_proposal_links_the_open_draft_and_relinks_a_published_revision_keeping_line_identity_and_history()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        using var member = await LoginAsync(factory.CuratorMember);
        var sfx = Suffix();
        var (chain, store) = await ChainAndStoreAsync(b);
        await DecideAsync(a, "Catalog", true);
        await DecideAsync(a, "Alias", true);
        var text = $"PELATI MARCA {sfx} 400G";

        // A published receipt (alias match), an unrelated one, one without a known store (chain unknown) and an open draft.
        var published = await NewReceiptAsync(a, store, text);
        var publishedRevision = await ConfirmAsync(a, published);
        var unrelated = await NewReceiptAsync(a, store, $"ALTRO PRODOTTO {sfx}");
        await ConfirmAsync(a, unrelated);
        var noStore = await NewReceiptAsync(a, null, text);
        await ConfirmAsync(a, noStore);
        var open = await NewReceiptAsync(a, store, text);

        // Proposal from the unknown draft line: linked to the line, deduplicated in the workspace.
        var suggestion = new { name = $"Pelati {sfx}", brandHint = $"Marca {sfx}", formatHint = "400 g" };
        using var from = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/proposals/from-line",
            new { receiptId = open.Receipt, draftId = open.Draft, lineIdentityId = open.Line, expectedDraftVersion = 1, suggestion });
        Assert.Equal(HttpStatusCode.Created, from.StatusCode);
        var created = await BodyAsync(from);
        var bundle = created.GetProperty("bundle").GetProperty("id").GetGuid();
        var types = created.GetProperty("bundle").GetProperty("items").EnumerateArray().Select(item => item.GetProperty("type").GetString()!).Order().ToArray();
        Assert.Equal(["Brand", "CommercialProduct", "GlobalReceiptAlias", "ProductFormat"], types);
        Assert.Equal(2, created.GetProperty("link").GetProperty("draftVersion").GetInt64());
        var proposal = created.GetProperty("link").GetProperty("proposalId").GetGuid();
        using var stale = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/proposals/from-line",
            new { receiptId = open.Receipt, draftId = open.Draft, lineIdentityId = open.Line, expectedDraftVersion = 1, suggestion });
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var again = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/proposals/from-line",
            new { receiptId = open.Receipt, draftId = open.Draft, lineIdentityId = open.Line, expectedDraftVersion = 2, suggestion });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(bundle, (await BodyAsync(again)).GetProperty("bundle").GetProperty("id").GetGuid());
        // A foreign workspace's draft is not even visible to the link API.
        using var foreign = await SendAsync(peer, HttpMethod.Post, "/api/v1/catalog/proposals/line-links",
            new { receiptId = open.Receipt, draftId = open.Draft, lineIdentityId = open.Line, proposalId = proposal, expectedDraftVersion = 3 });
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

        // Not approved yet: nothing to relink.
        using var early = await a.Http.GetAsync($"/api/v1/catalog/proposal-bundles/{bundle}/relink-preview");
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);

        using var submitted = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundle}/submit", new { });
        var version = (await BodyAsync(submitted)).GetProperty("version").GetInt64();
        using var approved = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle}/approve", new { expectedVersion = version });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var ids = (await BodyAsync(approved)).GetProperty("mappings").EnumerateArray()
            .ToDictionary(row => row.GetProperty("type").GetString()!, row => row.GetProperty("canonicalId").GetGuid());

        // 2. The open draft is linked automatically (exact proposal, same workspace), audited, version bumped.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var draftLine = await db.ReceiptLineVersions.IgnoreQueryFilters().SingleAsync(row => row.ReceiptId == open.Receipt && row.LineIdentityId == open.Line);
            Assert.Equal(ids["CommercialProduct"], draftLine.ProductId);
            Assert.Equal(ids["ProductFormat"], draftLine.FormatId);
            Assert.Equal(400m, draftLine.FormatNetQuantity);
            Assert.Equal(proposal, draftLine.ProposalId);
            var draft = await db.ReceiptDrafts.IgnoreQueryFilters().SingleAsync(row => row.Id == open.Draft);
            Assert.Equal(4, draft.Version);
            var events = await db.CatalogLinkEvents.IgnoreQueryFilters().Where(row => row.ReceiptId == open.Receipt).OrderBy(row => row.CreatedAt).ToListAsync();
            Assert.Equal([CatalogLinkAction.Linked, CatalogLinkAction.Linked, CatalogLinkAction.AutoLinked], events.Select(row => row.Action).ToArray());
            Assert.Equal(factory.AccountB.Id, events[2].ActorId);
            Assert.Equal("proposal-approved", events[2].Reason);
            // Published and other receipts are untouched by the approval.
            Assert.Empty(await db.ReceiptLineVersions.IgnoreQueryFilters().Where(row => row.ProductId == ids["CommercialProduct"] && row.IsPublished).ToListAsync());
        }

        // 3. Preview (owner only): the published alias match is ready, the store-less one is pending, the unrelated one is absent.
        var preview = await GetAsync(a, $"/api/v1/catalog/proposal-bundles/{bundle}/relink-preview");
        var lines = preview.GetProperty("lines").EnumerateArray().ToArray();
        var ready = Assert.Single(lines, row => row.GetProperty("receiptId").GetGuid() == published.Receipt);
        Assert.Equal(("AliasMatch", "Ready", true), (ready.GetProperty("match").GetString(), ready.GetProperty("state").GetString(), ready.GetProperty("selectable").GetBoolean()));
        Assert.Equal(ids["CommercialProduct"], ready.GetProperty("targetProductId").GetGuid());
        Assert.Equal(ids["ProductFormat"], ready.GetProperty("targetFormatId").GetGuid());
        Assert.Equal(publishedRevision, ready.GetProperty("revisionId").GetGuid());
        var pending = Assert.Single(lines, row => row.GetProperty("receiptId").GetGuid() == noStore.Receipt);
        Assert.Equal(("Pending", "ChainUnknown", false), (pending.GetProperty("state").GetString(), pending.GetProperty("pendingReason").GetString(), pending.GetProperty("selectable").GetBoolean()));
        Assert.DoesNotContain(lines, row => row.GetProperty("receiptId").GetGuid() == unrelated.Receipt);
        Assert.DoesNotContain(lines, row => row.GetProperty("receiptId").GetGuid() == open.Receipt);

        // Nobody else can preview or relink: other workspace, a curator with a workspace, a curator without one.
        foreach (var other in new[] { peer, member })
        {
            using var denied = await other.Http.GetAsync($"/api/v1/catalog/proposal-bundles/{bundle}/relink-preview");
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
            using var deniedRelink = await SendAsync(other, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundle}/relink",
                new { selections = new[] { new { receiptId = published.Receipt, lineIdentityId = published.Line, expectedRevisionId = publishedRevision } } });
            Assert.Equal(HttpStatusCode.NotFound, deniedRelink.StatusCode);
        }
        using var curatorOwnScope = await b.Http.GetAsync($"/api/v1/catalog/proposal-bundles/{bundle}/relink-preview");
        Assert.Contains(curatorOwnScope.StatusCode, new[] { HttpStatusCode.Forbidden, HttpStatusCode.NotFound });

        // Pending lines are not selectable.
        using var notReady = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundle}/relink",
            new { selections = new[] { new { receiptId = noStore.Receipt, lineIdentityId = noStore.Line, expectedRevisionId = (Guid?)preview.GetProperty("lines").EnumerateArray()
                .First(row => row.GetProperty("receiptId").GetGuid() == noStore.Receipt).GetProperty("revisionId").GetGuid() } } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, notReady.StatusCode);
        using var staleRevision = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundle}/relink",
            new { selections = new[] { new { receiptId = published.Receipt, lineIdentityId = published.Line, expectedRevisionId = Guid.NewGuid() } } });
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleRevision.StatusCode);

        // Explicit bulk relink: one new non-economic revision with the same line identity.
        var relinkBody = new { selections = new[] { new { receiptId = published.Receipt, lineIdentityId = published.Line, expectedRevisionId = publishedRevision } } };
        var key = Guid.NewGuid().ToString("N");
        using var relinked = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundle}/relink", relinkBody, key);
        Assert.Equal(HttpStatusCode.OK, relinked.StatusCode);
        var result = (await BodyAsync(relinked)).GetProperty("receipts")[0];
        Assert.False(result.GetProperty("noOp").GetBoolean());
        Assert.Equal(2, result.GetProperty("revisionNumber").GetInt32());
        var newRevision = result.GetProperty("revisionId").GetGuid();
        Assert.Equal(published.Line, Assert.Single(result.GetProperty("relinkedLineIdentityIds").EnumerateArray()).GetGuid());
        Assert.Equal(newRevision, (await GetAsync(a, $"/api/v1/receipts/{published.Receipt}")).GetProperty("publishedRevisionId").GetGuid());

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var oldLine = await db.ReceiptLineVersions.IgnoreQueryFilters().SingleAsync(row => row.IsPublished && row.SnapshotId == publishedRevision);
            var newLine = await db.ReceiptLineVersions.IgnoreQueryFilters().SingleAsync(row => row.IsPublished && row.SnapshotId == newRevision);
            Assert.Null(oldLine.ProductId); // history is untouched
            Assert.Equal(published.Line, newLine.LineIdentityId);
            Assert.Equal(ids["CommercialProduct"], newLine.ProductId);
            Assert.Equal(ids["ProductFormat"], newLine.FormatId);
            Assert.Equal(oldLine.NetAmount, newLine.NetAmount);
            var oldRevision = await db.ReceiptRevisions.IgnoreQueryFilters().SingleAsync(row => row.Id == publishedRevision);
            var revision = await db.ReceiptRevisions.IgnoreQueryFilters().SingleAsync(row => row.Id == newRevision);
            Assert.Equal(("catalog-relink", publishedRevision), (revision.Reason, revision.PreviousRevisionId));
            Assert.Equal((oldRevision.ComputedDue, oldRevision.DeclaredTotal, oldRevision.PurchaseDate), (revision.ComputedDue, revision.DeclaredTotal, revision.PurchaseDate));
            Assert.Equal(1, await db.EconomicComponents.IgnoreQueryFilters().CountAsync(row => row.SnapshotId == newRevision && row.IsPublished));
            Assert.Single(await db.ReceiptLifecycleAudits.IgnoreQueryFilters().Where(row => row.RevisionId == newRevision && row.Action == ReceiptLifecycleAction.Relinked).ToListAsync());
            Assert.Equal(1, await db.PriceObservationSources.IgnoreQueryFilters().CountAsync(row => row.ReceiptId == published.Receipt && row.Status != PriceSourceStatus.Withdrawn));
            Assert.Equal(CatalogLinkAction.Relinked, (await db.CatalogLinkEvents.IgnoreQueryFilters().SingleAsync(row => row.SnapshotId == newRevision)).Action);
        }

        // Retry with the same key replays; a re-run with another key is a no-op; nothing else was published.
        using var replay = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundle}/relink", relinkBody, key);
        Assert.Equal("true", replay.Headers.GetValues("Idempotent-Replayed").Single());
        using var rerun = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundle}/relink", relinkBody);
        Assert.Equal(HttpStatusCode.OK, rerun.StatusCode);
        var rerunResult = (await BodyAsync(rerun)).GetProperty("receipts")[0];
        Assert.True(rerunResult.GetProperty("noOp").GetBoolean());
        Assert.Equal(newRevision, rerunResult.GetProperty("revisionId").GetGuid());
        Assert.Equal(newRevision, (await GetAsync(a, $"/api/v1/receipts/{published.Receipt}")).GetProperty("publishedRevisionId").GetGuid());
        Assert.Equal("AlreadyLinked", Assert.Single((await GetAsync(a, $"/api/v1/catalog/proposal-bundles/{bundle}/relink-preview")).GetProperty("lines").EnumerateArray(),
            row => row.GetProperty("receiptId").GetGuid() == published.Receipt).GetProperty("state").GetString());

        // A voided receipt is excluded.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            await db.Receipts.IgnoreQueryFilters().Where(row => row.Id == noStore.Receipt).ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, ReceiptStatus.Voided));
        }
        Assert.DoesNotContain((await GetAsync(a, $"/api/v1/catalog/proposal-bundles/{bundle}/relink-preview")).GetProperty("lines").EnumerateArray(),
            row => row.GetProperty("receiptId").GetGuid() == noStore.Receipt);

        // B reads the same global product and nothing of A's source or relink data.
        var viaB = await GetAsync(b, $"/api/v1/catalog/products/{ids["CommercialProduct"]}");
        Assert.Equal(ids["ProductFormat"], Assert.Single(viaB.GetProperty("formats").EnumerateArray()).GetProperty("id").GetGuid());
        foreach (var secret in new[] { factory.AccountA.WorkspaceId.ToString()!, published.Receipt.ToString(), "relink", "proposal", "source" })
            Assert.DoesNotContain(secret, viaB.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // 400 -> 380: the new format supersedes the old; the old revision keeps 400 g, new receipts get the FormatChanged review.
        var product = ids["CommercialProduct"];
        using var superseding = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/products/{product}/formats",
            new { netQuantity = 380m, netUnit = "g", saleUnit = "pz", validFrom = "2026-12-01", supersedesFormatId = ids["ProductFormat"] });
        Assert.Equal(HttpStatusCode.Created, superseding.StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var line = await db.ReceiptLineVersions.IgnoreQueryFilters().SingleAsync(row => row.IsPublished && row.SnapshotId == newRevision);
            Assert.Equal(ids["ProductFormat"], line.FormatId);
            Assert.Equal(400m, line.FormatNetQuantity);
            Assert.Equal(new DateOnly(2026, 12, 1), (await db.ProductFormats.SingleAsync(row => row.Id == ids["ProductFormat"])).ValidTo);
        }
        var before = await ResolveAsync(a, chain, store, "2026-11-30", text);
        Assert.Equal(ids["ProductFormat"], before.GetProperty("formatId").GetGuid());
        Assert.False(before.GetProperty("needsReview").GetBoolean());
        var after = await ResolveAsync(a, chain, store, "2026-12-05", text);
        Assert.Equal(product, after.GetProperty("productId").GetGuid());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("formatId").ValueKind);
        Assert.True(after.GetProperty("needsReview").GetBoolean());
        Assert.Contains("FormatChanged", after.GetProperty("reasons").EnumerateArray().Select(row => row.GetString()));
    }

    [PostgresFact]
    public async Task Format_change_closes_alias_and_private_override_validity_and_flags_new_dates_for_review()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        var sfx = Suffix();
        var (chain, store) = await ChainAndStoreAsync(b);
        await DecideAsync(a, "Catalog", true);
        var product = (await CreatedAsync(b, "/api/v1/catalog/products", new { canonicalName = $"Prodotto {sfx}" })).GetProperty("id").GetGuid();
        var f400 = (await CreatedAsync(b, $"/api/v1/catalog/products/{product}/formats", new { netQuantity = 400m, netUnit = "g", saleUnit = "pz", validFrom = "2026-01-01" })).GetProperty("id").GetGuid();
        var aliasText = $"ZETA PELATI {sfx}";
        var privateText = $"PRIVATO PELATI {sfx}";
        var alias = await CreatedAsync(b, "/api/v1/catalog/aliases", new { chainId = chain, rawExample = aliasText, productId = product, formatId = f400, validFrom = "2026-01-01" });
        await CreatedAsync(a, "/api/v1/catalog/aliases/overrides", new { chainId = chain, rawText = privateText, productId = product, formatId = f400, validFrom = "2026-01-01" });
        Assert.Equal(f400, (await ResolveAsync(a, chain, store, "2026-12-05", aliasText)).GetProperty("formatId").GetGuid());

        // Curator path: creating the superseding format closes the global alias; the product keeps matching without a format.
        var f380 = (await CreatedAsync(b, $"/api/v1/catalog/products/{product}/formats",
            new { netQuantity = 380m, netUnit = "g", saleUnit = "pz", validFrom = "2026-12-01", supersedesFormatId = f400 })).GetProperty("id").GetGuid();
        var aliases = (await GetAsync(b, $"/api/v1/catalog/aliases?chainId={chain}&q={Uri.EscapeDataString(aliasText)}")).EnumerateArray().ToArray();
        Assert.Equal(2, aliases.Length);
        Assert.Equal("2026-12-01", aliases.Single(row => row.GetProperty("formatId").ValueKind == JsonValueKind.String).GetProperty("validTo").GetString());
        var successor = aliases.Single(row => row.GetProperty("formatId").ValueKind == JsonValueKind.Null);
        Assert.Equal("2026-12-01", successor.GetProperty("validFrom").GetString());
        Assert.Equal(alias.GetProperty("id").GetGuid(), aliases.Single(row => row.GetProperty("formatId").ValueKind == JsonValueKind.String).GetProperty("id").GetGuid());

        var old = await ResolveAsync(a, chain, store, "2026-11-30", aliasText);
        Assert.Equal(f400, old.GetProperty("formatId").GetGuid());
        Assert.False(old.GetProperty("needsReview").GetBoolean());
        var changed = await ResolveAsync(a, chain, store, "2026-12-05", aliasText);
        Assert.Equal(product, changed.GetProperty("productId").GetGuid());
        Assert.Equal(JsonValueKind.Null, changed.GetProperty("formatId").ValueKind);
        Assert.True(changed.GetProperty("needsReview").GetBoolean());
        Assert.Contains("FormatChanged", changed.GetProperty("reasons").EnumerateArray().Select(row => row.GetString()));
        // An explicit printed quantity that matches the new pack settles it (no review).
        var printed = await ResolveAsync(a, chain, store, "2026-12-05", aliasText + " 380G");
        Assert.Equal(f380, printed.GetProperty("formatId").GetGuid());
        Assert.DoesNotContain("FormatChanged", printed.GetProperty("reasons").EnumerateArray().Select(row => row.GetString()));
        // The private override of A was not touched by a curator write, so it still points at the closed format.
        Assert.Equal(JsonValueKind.Null, (await ResolveAsync(a, chain, store, "2026-12-05", privateText)).GetProperty("formatId").ValueKind);

        // Approval path: the proposing workspace's overrides are closed too.
        var product2 = (await CreatedAsync(b, "/api/v1/catalog/products", new { canonicalName = $"Secondo {sfx}" })).GetProperty("id").GetGuid();
        var g400 = (await CreatedAsync(b, $"/api/v1/catalog/products/{product2}/formats", new { netQuantity = 400m, netUnit = "g", saleUnit = "pz", validFrom = "2026-01-01" })).GetProperty("id").GetGuid();
        var overrideText = $"MIO PRODOTTO {sfx}";
        await CreatedAsync(a, "/api/v1/catalog/aliases/overrides", new { chainId = chain, rawText = overrideText, productId = product2, formatId = g400, validFrom = "2026-01-01" });
        using var bundle = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/proposals", new
        {
            items = new[] { new { key = "f", type = "ProductFormat", productId = product2, netQuantity = 380m, netUnit = "g", saleUnit = "pz", validFrom = "2026-12-01", supersedesFormatId = g400 } }
        });
        Assert.Equal(HttpStatusCode.Created, bundle.StatusCode);
        var bundleId = (await BodyAsync(bundle)).GetProperty("id").GetGuid();
        using var submit = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundleId}/submit", new { });
        var version = (await BodyAsync(submit)).GetProperty("version").GetInt64();
        using var approve = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundleId}/approve", new { expectedVersion = version });
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        var overrides = (await GetAsync(a, $"/api/v1/catalog/aliases/overrides?chainId={chain}")).EnumerateArray().Where(row => row.GetProperty("productId").GetGuid() == product2).ToArray();
        Assert.Equal(2, overrides.Length);
        Assert.Equal("2026-12-01", overrides.Single(row => row.GetProperty("formatId").ValueKind == JsonValueKind.String).GetProperty("validTo").GetString());
        Assert.Equal(g400, overrides.Single(row => row.GetProperty("formatId").ValueKind == JsonValueKind.String).GetProperty("formatId").GetGuid());
        var overrideAfter = await ResolveAsync(a, chain, store, "2026-12-05", overrideText);
        Assert.Equal(JsonValueKind.Null, overrideAfter.GetProperty("formatId").ValueKind);
        Assert.True(overrideAfter.GetProperty("needsReview").GetBoolean());
        Assert.Equal(g400, (await ResolveAsync(a, chain, store, "2026-11-30", overrideText)).GetProperty("formatId").GetGuid());
    }

    [PostgresFact]
    public async Task Product_merge_redirects_lookups_to_the_terminal_product_and_keeps_the_merged_rows()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        var sfx = Suffix();
        var (chain, store) = await ChainAndStoreAsync(b);
        async Task<Guid> ProductAsync(string name) => (await CreatedAsync(b, "/api/v1/catalog/products", new { canonicalName = $"{name} {sfx}" })).GetProperty("id").GetGuid();
        async Task<Guid> FormatAsync(Guid product, decimal grams) => (await CreatedAsync(b, $"/api/v1/catalog/products/{product}/formats",
            new { netQuantity = grams, netUnit = "g", saleUnit = "pz", validFrom = "2026-01-01" })).GetProperty("id").GetGuid();
        var x = await ProductAsync("Doppione X");
        var y = await ProductAsync("Sopravvissuto Y");
        var z = await ProductAsync("Terminale Z");
        var xFormat = await FormatAsync(x, 400);
        var yFormat = await FormatAsync(y, 400);
        var zFormat = await FormatAsync(z, 400);
        var gtin = Gtin();
        await CreatedAsync(b, $"/api/v1/catalog/products/{x}/identifiers", new { gtin, formatId = xFormat, validFrom = "2026-01-01" });
        var text = $"DOPPIONE {sfx} PELATI";
        var aliasX = (await CreatedAsync(b, "/api/v1/catalog/aliases", new { chainId = chain, rawExample = text, productId = x, formatId = xFormat, validFrom = "2026-01-01" })).GetProperty("id").GetGuid();
        Assert.Equal(x, (await ResolveAsync(a, chain, store, "2026-11-30", text)).GetProperty("productId").GetGuid());

        // The product detail exposes the global version the merge needs as its expected version.
        Assert.Equal(1, (await GetAsync(a, $"/api/v1/catalog/products/{x}")).GetProperty("version").GetInt64());

        // Rules: expected versions, curator only, never into itself.
        using var ordinary = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/products/{x}/merge", new { intoProductId = y, expectedVersion = 1, expectedIntoVersion = 1 });
        Assert.Equal(HttpStatusCode.Forbidden, ordinary.StatusCode);
        using var self = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/products/{x}/merge", new { intoProductId = x, expectedVersion = 1, expectedIntoVersion = 1 });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, self.StatusCode);
        using var noVersion = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/products/{x}/merge", new { intoProductId = y });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noVersion.StatusCode);
        using var staleMerge = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/products/{x}/merge", new { intoProductId = y, expectedVersion = 5, expectedIntoVersion = 1 });
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleMerge.StatusCode);

        var key = Guid.NewGuid().ToString("N");
        using var merged = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/products/{x}/merge", new { intoProductId = y, expectedVersion = 1, expectedIntoVersion = 1 }, key);
        Assert.Equal(HttpStatusCode.OK, merged.StatusCode);
        var mergedBody = await BodyAsync(merged);
        Assert.Equal(("Deprecated", y), (mergedBody.GetProperty("status").GetString(), mergedBody.GetProperty("terminalId").GetGuid()));
        using var again = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/products/{x}/merge", new { intoProductId = y, expectedVersion = 1, expectedIntoVersion = 1 });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);

        // Lookups follow the redirect; the equivalent 400 g format maps to the survivor's.
        var detail = await GetAsync(a, $"/api/v1/catalog/products/{x}");
        Assert.Equal((y, x), (detail.GetProperty("id").GetGuid(), detail.GetProperty("redirectedFromId").GetGuid()));
        var identifier = Assert.Single((await GetAsync(a, $"/api/v1/catalog/identifiers?gtin={gtin}")).EnumerateArray());
        Assert.Equal((y, yFormat), (identifier.GetProperty("productId").GetGuid(), identifier.GetProperty("formatId").GetGuid()));
        var alias = Assert.Single((await GetAsync(a, $"/api/v1/catalog/aliases?chainId={chain}&q={Uri.EscapeDataString(text)}")).EnumerateArray());
        Assert.Equal((y, yFormat), (alias.GetProperty("productId").GetGuid(), alias.GetProperty("formatId").GetGuid()));
        var resolved = await ResolveAsync(a, chain, store, "2026-11-30", text);
        Assert.Equal((y, yFormat), (resolved.GetProperty("productId").GetGuid(), resolved.GetProperty("formatId").GetGuid()));
        Assert.Contains("ProductMerged", resolved.GetProperty("reasons").EnumerateArray().Select(row => row.GetString()));
        Assert.False(resolved.GetProperty("needsReview").GetBoolean());
        Assert.Equal(y, (await ResolveAsync(a, chain, store, "2026-12-05", null, gtin)).GetProperty("productId").GetGuid());

        // The chain is followed to the terminal record (Y into Z), and a loop back is refused.
        using var second = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/products/{y}/merge", new { intoProductId = z, expectedVersion = 1, expectedIntoVersion = 1 });
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal((z, zFormat), ((await ResolveAsync(a, chain, store, "2026-11-30", text)).GetProperty("productId").GetGuid(),
            (await ResolveAsync(a, chain, store, "2026-11-30", text)).GetProperty("formatId").GetGuid()));
        Assert.Equal(z, (await GetAsync(a, $"/api/v1/catalog/products/{x}")).GetProperty("id").GetGuid());
        using var loop = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/products/{z}/merge", new { intoProductId = x, expectedVersion = 1, expectedIntoVersion = 2 });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, loop.StatusCode);
        using var intoDeprecated = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/products/{x}/merge", new { intoProductId = z, expectedVersion = 2, expectedIntoVersion = 1 });
        Assert.Equal(HttpStatusCode.Conflict, intoDeprecated.StatusCode);

        // History and rows are not rewritten; the merge is audited.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var row = await db.CommercialProducts.SingleAsync(product => product.Id == x);
        Assert.Equal((CatalogStatus.Deprecated, y), (row.Status, row.RedirectId));
        Assert.Equal(x, (await db.GlobalReceiptAliases.SingleAsync(item => item.Id == aliasX)).ProductId);
        Assert.Equal(xFormat, (await db.GlobalReceiptAliases.SingleAsync(item => item.Id == aliasX)).FormatId);
        var audit = await db.CatalogAuditEvents.Where(item => item.EntityId == x && item.Action == "ProductMerged").ToListAsync();
        Assert.Equal(factory.AccountB.Id, Assert.Single(audit).ActorId);
    }

    [PostgresFact]
    public async Task Draft_lines_can_be_linked_and_unlinked_by_their_owner_with_the_expected_draft_version()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var sfx = Suffix();
        var open = await NewReceiptAsync(a, null, $"LINEA {sfx} MANUALE");
        var bundle = await CreateBundleAsync(a, [new { key = "p", type = "CommercialProduct", name = $"Manuale {sfx}" }]);
        var proposal = Assert.Single((await GetAsync(a, $"/api/v1/catalog/proposal-bundles/{bundle}")).GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid();
        var payload = new { receiptId = open.Receipt, draftId = open.Draft, lineIdentityId = open.Line, proposalId = proposal, expectedDraftVersion = 1 };

        using var other = await SendAsync(peer, HttpMethod.Post, "/api/v1/catalog/proposals/line-links", payload);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        using var linked = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/proposals/line-links", payload);
        Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
        var link = await BodyAsync(linked);
        Assert.Equal((proposal, 2), (link.GetProperty("proposalId").GetGuid(), (int)link.GetProperty("draftVersion").GetInt64()));
        using var staleVersion = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/proposals/line-links", payload);
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleVersion.StatusCode);
        using var unlinked = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/proposals/line-links",
            new { receiptId = open.Receipt, draftId = open.Draft, lineIdentityId = open.Line, proposalId = (Guid?)null, expectedDraftVersion = 2 });
        Assert.Equal(JsonValueKind.Null, (await BodyAsync(unlinked)).GetProperty("proposalId").ValueKind);
        // The pointer survives line edits and confirmation (copied with the line).
        using var relink = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/proposals/line-links",
            new { receiptId = open.Receipt, draftId = open.Draft, lineIdentityId = open.Line, proposalId = proposal, expectedDraftVersion = 3 });
        Assert.Equal(HttpStatusCode.OK, relink.StatusCode);
        var revision = await ConfirmAsync(a, open, version: 4);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        Assert.Equal(proposal, (await db.ReceiptLineVersions.IgnoreQueryFilters().SingleAsync(row => row.IsPublished && row.SnapshotId == revision)).ProposalId);
        using var closed = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/proposals/line-links",
            new { receiptId = open.Receipt, draftId = open.Draft, lineIdentityId = open.Line, proposalId = (Guid?)null, expectedDraftVersion = 5 });
        Assert.Equal(HttpStatusCode.Conflict, closed.StatusCode);
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------

    private sealed record NewReceipt(Guid Receipt, Guid Draft, Guid Line);

    private async Task<NewReceipt> NewReceiptAsync(Client client, Guid? store, string description)
    {
        var body = new
        {
            header = new { storeId = store, merchantName = "Synthetic shop", merchantAddress = "Synthetic location", purchaseDate = "2026-11-30",
                currency = "EUR", receiptNumber = Guid.NewGuid().ToString("N"), declaredTotal = "3.00" },
            lines = new[] { new { description, kind = "Product", quantity = "1", saleUnit = "piece", unitPrice = "3.00", lineAmount = "3.00" } }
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

    private async Task<(Guid Chain, Guid Store)> ChainAndStoreAsync(Client curator)
    {
        var chain = (await CreatedAsync(curator, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena T24B {Suffix()}", country = "IT" })).GetProperty("id").GetGuid();
        var store = (await CreatedAsync(curator, "/api/v1/catalog/stores", new { chainId = chain, storeCode = "S" + Suffix(), address = "Via Prova 1" })).GetProperty("id").GetGuid();
        return (chain, store);
    }

    private static async Task<JsonElement> ResolveAsync(Client client, Guid chain, Guid store, string date, string? text, string? gtin = null)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/v1/catalog/aliases/resolve",
            new { lines = new[] { new { chainId = chain, storeId = store, localDate = date, rawText = text, gtin } } });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await BodyAsync(response)).GetProperty("lines")[0];
    }

    private async Task<Client> LoginAsync(IdentityDatabase.TestAccount account)
    {
        var http = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(http, account);
        return new Client(http, await IdentityHttpTests.GetCsrfAsync(http));
    }

    private static async Task<HttpResponseMessage> SendAsync(Client client, HttpMethod method, string url, object payload, string? key = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(payload) };
        request.Headers.Add("X-CSRF-TOKEN", client.Token);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        return await client.Http.SendAsync(request);
    }

    private static async Task<JsonElement> GetAsync(Client client, string url)
    {
        using var response = await client.Http.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await BodyAsync(response);
    }

    private static async Task<JsonElement> CreatedAsync(Client client, string url, object payload)
    {
        using var response = await SendAsync(client, HttpMethod.Post, url, payload);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await BodyAsync(response);
    }

    private static async Task<Guid> CreateBundleAsync(Client client, object[] items)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/v1/catalog/proposals", new { items });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await BodyAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task DecideAsync(Client client, string type, bool authorized)
    {
        using var response = await SendAsync(client, HttpMethod.Put, $"/api/v1/contributions/{type}", new { authorized });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static Task<JsonElement> BodyAsync(HttpResponseMessage response) => response.Content.ReadFromJsonAsync<JsonElement>();

    private static string Gtin()
    {
        var body = string.Concat(Enumerable.Range(0, 12).Select(_ => RandomNumberGenerator.GetInt32(10)));
        var sum = body.Select((digit, index) => (digit - '0') * ((12 - index) % 2 == 1 ? 3 : 1)).Sum();
        return body + (10 - sum % 10) % 10;
    }

    private static string Suffix() => Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant();
}
