using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static bBasket.Api.Tests.ReceiptResolutionTests;

namespace bBasket.Api.Tests;

/// <summary>
/// G3 acceptance (authenticated A/B user isolation, not a model benchmark). Workspace A scans an unknown printed line of
/// chain X, enriches and authorizes it, a curator verifies the bundle, A relinks; workspace B later scans the same alias
/// without a printed weight and recovers the 400 g format with no text specialist call. Everything runs through the real
/// HTTP surface, the real Quartz job and the real resolver/classifier; only the model runners are scripted fakes. Synthetic data.
/// </summary>
[Collection(nameof(IdentityDatabase))]
public sealed class G3AcceptanceTests(IdentityDatabase factory)
{
    private sealed record Client(HttpClient Http, string Token) : IDisposable
    {
        public void Dispose() => Http.Dispose();
    }

    [PostgresFact]
    public async Task Unknown_line_of_A_is_enriched_authorized_and_curated_then_B_recovers_the_400_g_format_without_a_text_specialist()
    {
        await using var worldA = await World.CreateAsync(factory);
        await using var worldB = await World.CreateAsync(factory);
        var tag = worldA.Tag;
        using var a = await LoginAsync(worldA.Owner);
        using var b = await LoginAsync(worldB.Owner);
        using var curator = await LoginAsync(factory.AccountB);

        // Chain X and its verified store are seeded by the curator through the API (World does it with the curator account);
        // workspace B scans the very same chain with a store of its own.
        var chainName = worldA.ChainName;
        worldB.ChainId = worldA.ChainId;
        var storeCodeA = "GA" + tag[..6];
        var storeCodeB = "GB" + tag[..6];
        await worldA.StoreAsync(storeCodeA, "Via Sintetica 1");
        await worldB.StoreAsync(storeCodeB, "Via Sintetica 2");
        var alias = $"POMOD.PEL.BIO {tag}";
        var tomatoes = Assert.Single((await GetAsync(curator, "/api/v1/catalog/merchandise-products?q=pelati")).EnumerateArray(),
            row => row.GetProperty("canonicalName").GetString() == "Pomodori pelati").GetProperty("id").GetGuid();

        // Step 1. A scans an unknown line (no printed weight). T25 routing calls the resolver once and the classifier once for the
        // proposal: both only suggest, the product is not set.
        worldA.Script.Product = (input, _) =>
        {
            using var document = JsonDocument.Parse(input.Text);
            return Task.FromResult(AiResult<AiProductResolution>.Success(new(document.RootElement.GetProperty("lines").EnumerateArray().Select(row =>
                new AiProductDecision(row.GetProperty("lineId").GetString()!, "NewProposal", null, null, "Pomodori pelati bio sintetici", null, null,
                    ["text"], "nuovo", null)).ToArray())));
        };
        worldA.Script.Merchandise = (input, _) => Task.FromResult(AiResult<AiMerchandiseClassification>.Success(new(
            input.AllowedSubjectIds!.Select(id => new AiMerchandiseDecision(id, "Propose", null, "Pomodori pelati", null, "famiglia")).ToArray())));
        var runA = await worldA.RunAsync(Build(chainName, storeCodeA, null, null, new Item($"{alias} 9,99", "9.99")));
        Assert.Equal((1, 1), (worldA.Script.ProductCalls, worldA.Script.MerchandiseCalls));
        var lineA = Assert.Single(await worldA.LinesAsync(runA));
        Assert.Equal<(Guid?, Guid?, ValueOrigin)>((null, null, ValueOrigin.Unknown), (lineA.ProductId, lineA.FormatId, lineA.ResolutionSource));
        var resolutionA = await worldA.ResolutionAsync(runA);
        var entryA = Assert.Single(resolutionA.GetProperty("lines").EnumerateArray());
        Assert.Equal("Pomodori pelati bio sintetici", entryA.GetProperty("proposal").GetProperty("name").GetString());
        Assert.Equal("Propose", entryA.GetProperty("merchandise").GetProperty("decision").GetString());
        Assert.Equal(JsonValueKind.Null, entryA.GetProperty("productId").ValueKind);
        Assert.True(entryA.GetProperty("needsReview").GetBoolean());
        Assert.NotNull((await worldA.DraftAsync(runA)).StoreId);

        // Step 2. A turns the line into a proposal: product + 400 g format + alias scoped to chain X, then authorizes and submits.
        var draftUrl = worldA.DraftUrl(runA);
        var view = await GetAsync(a, draftUrl);
        var lineIdentity = view.GetProperty("lines")[0].GetProperty("lineIdentityId").GetGuid();
        var suggestion = new { name = $"Pomodori pelati bio {tag}", brandHint = $"Marca G3 {tag}", formatHint = "400 g", merchandiseProductId = tomatoes };
        using var from = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/proposals/from-line",
            new { receiptId = runA.ReceiptId, draftId = runA.DraftId, lineIdentityId = lineIdentity, expectedDraftVersion = view.GetProperty("draftVersion").GetInt64(), suggestion });
        Assert.Equal(HttpStatusCode.Created, from.StatusCode);
        var created = await BodyAsync(from);
        var bundle = created.GetProperty("bundle").GetProperty("id").GetGuid();
        var items = created.GetProperty("bundle").GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(["Brand", "CommercialProduct", "GlobalReceiptAlias", "ProductFormat"], items.Select(item => item.GetProperty("type").GetString()!).Order().ToArray());
        var aliasItem = items.Single(item => item.GetProperty("type").GetString() == "GlobalReceiptAlias").GetProperty("payload");
        Assert.Equal(worldA.ChainId, aliasItem.GetProperty("chainId").GetGuid());
        var formatItem = items.Single(item => item.GetProperty("type").GetString() == "ProductFormat").GetProperty("payload");
        Assert.Equal((400m, "g"), (formatItem.GetProperty("netQuantity").GetDecimal(), formatItem.GetProperty("netUnit").GetString()));

        using var early = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundle}/submit", new { });
        Assert.Equal(HttpStatusCode.Forbidden, early.StatusCode); // nothing is contributed before the explicit authorization
        await DecideAsync(a, "Catalog", true);
        await DecideAsync(a, "Alias", true);
        using var submitted = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundle}/submit", new { });
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        var version = (await BodyAsync(submitted)).GetProperty("version").GetInt64();

        // A confirms the receipt with the line still unresolved: allowed, price source pending, no market data.
        var linked = await GetAsync(a, draftUrl);
        var revision = await ConfirmAsync(a, runA, linked.GetProperty("draftVersion").GetInt64());
        await AssertNoMarketClaimAsync(worldA.Owner.WorkspaceId!.Value, runA.ReceiptId);

        // Step 3. The curator's queue is sanitized; approval creates the verified product, 400 g format and discriminating alias.
        var queue = await GetAsync(curator, "/api/v1/catalog/review/proposal-bundles");
        Assert.Contains(queue.EnumerateArray(), row => row.GetProperty("id").GetGuid() == bundle);
        var review = (await GetAsync(curator, $"/api/v1/catalog/review/proposal-bundles/{bundle}")).GetRawText() + queue.GetRawText();
        foreach (var secret in new[] { worldA.Owner.WorkspaceId!.Value.ToString(), worldA.Owner.Id.ToString(), worldA.Owner.Email, runA.ReceiptId.ToString(),
                     runA.DraftId.ToString(), runA.JobId.ToString(), lineIdentity.ToString(), revision.ToString() })
            Assert.DoesNotContain(secret, review, StringComparison.OrdinalIgnoreCase);
        using var approved = await SendAsync(curator, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle}/approve", new { expectedVersion = version });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var ids = (await BodyAsync(approved)).GetProperty("mappings").EnumerateArray()
            .ToDictionary(row => row.GetProperty("type").GetString()!, row => row.GetProperty("canonicalId").GetGuid());
        var product = ids["CommercialProduct"];
        var format = ids["ProductFormat"];
        var detail = await GetAsync(b, $"/api/v1/catalog/products/{product}"); // B reads the same global product
        Assert.Equal(("Verified", tomatoes), (detail.GetProperty("status").GetString(), detail.GetProperty("merchandiseProductId").GetGuid()));
        var formatView = Assert.Single(detail.GetProperty("formats").EnumerateArray());
        Assert.Equal((format, 400m, "g", "Verified"), (formatView.GetProperty("id").GetGuid(), formatView.GetProperty("netQuantity").GetDecimal(),
            formatView.GetProperty("netUnit").GetString(), formatView.GetProperty("status").GetString()));
        var aliases = (await GetAsync(b, $"/api/v1/catalog/aliases?chainId={worldA.ChainId}&q={Uri.EscapeDataString(alias)}")).EnumerateArray().ToArray();
        var verified = Assert.Single(aliases);
        Assert.Equal((product, format, "Verified"), (verified.GetProperty("productId").GetGuid(), verified.GetProperty("formatId").GetGuid(), verified.GetProperty("status").GetString()));
        foreach (var secret in new[] { worldA.Owner.WorkspaceId!.Value.ToString(), runA.ReceiptId.ToString(), "source", "proposal" })
            Assert.DoesNotContain(secret, detail.GetRawText() + verified.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // Step 4. A relinks the confirmed receipt: preview, then explicit bulk. A new non-economic revision, same line identity.
        var preview = await GetAsync(a, $"/api/v1/catalog/proposal-bundles/{bundle}/relink-preview");
        var ready = Assert.Single(preview.GetProperty("lines").EnumerateArray(), row => row.GetProperty("receiptId").GetGuid() == runA.ReceiptId);
        Assert.Equal(("Linked", "Ready", true), (ready.GetProperty("match").GetString(), ready.GetProperty("state").GetString(), ready.GetProperty("selectable").GetBoolean()));
        using var relinked = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundle}/relink",
            new { selections = new[] { new { receiptId = runA.ReceiptId, lineIdentityId = lineIdentity, expectedRevisionId = revision } } }, Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.OK, relinked.StatusCode);
        var relink = (await BodyAsync(relinked)).GetProperty("receipts")[0];
        var newRevision = relink.GetProperty("revisionId").GetGuid();
        Assert.Equal((false, 2), (relink.GetProperty("noOp").GetBoolean(), relink.GetProperty("revisionNumber").GetInt32()));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var oldLine = await db.ReceiptLineVersions.IgnoreQueryFilters().SingleAsync(row => row.IsPublished && row.SnapshotId == revision);
            var newLine = await db.ReceiptLineVersions.IgnoreQueryFilters().SingleAsync(row => row.IsPublished && row.SnapshotId == newRevision);
            Assert.Null(oldLine.ProductId);
            Assert.Equal<(Guid, Guid?, Guid?, decimal?, decimal?)>((lineIdentity, product, format, 400m, oldLine.NetAmount),
                (newLine.LineIdentityId, newLine.ProductId, newLine.FormatId, newLine.FormatNetQuantity, newLine.NetAmount));
            var revisions = await db.ReceiptRevisions.IgnoreQueryFilters().Where(row => row.ReceiptId == runA.ReceiptId).OrderBy(row => row.RevisionNumber).ToListAsync();
            Assert.Equal(("catalog-relink", revisions[0].ComputedDue, revisions[0].DeclaredTotal), (revisions[1].Reason, revisions[1].ComputedDue, revisions[1].DeclaredTotal));
        }
        await AssertNoMarketClaimAsync(worldA.Owner.WorkspaceId!.Value, runA.ReceiptId);

        // Step 5. B scans the same alias text with no printed weight: product + 400 g from the verified alias, zero text specialist calls.
        var runB = await worldB.RunAsync(Build(chainName, storeCodeB, null, null, new Item($"{alias} 9,99", "9.99")));
        var lineB = Assert.Single(await worldB.LinesAsync(runB));
        Assert.Equal<(Guid?, Guid?, ValueOrigin)>((product, format, ValueOrigin.VerifiedAlias), (lineB.ProductId, lineB.FormatId, lineB.ResolutionSource));
        Assert.Equal((400m, "g"), (lineB.FormatNetQuantity, lineB.FormatNetUnit));
        var resolutionB = await worldB.ResolutionAsync(runB);
        var entryB = Assert.Single(resolutionB.GetProperty("lines").EnumerateArray());
        Assert.Equal(("VerifiedAlias", "VerifiedAlias", "VerifiedAlias"), (entryB.GetProperty("kind").GetString(), entryB.GetProperty("provenance").GetString(),
            entryB.GetProperty("formatSource").GetString()));
        Assert.False(entryB.GetProperty("needsReview").GetBoolean());
        var callsB = resolutionB.GetProperty("calls");
        Assert.Equal((0, 0, 0, 0, 1, 1), (callsB.GetProperty("resolverLines").GetInt32(), callsB.GetProperty("resolverCalls").GetInt32(),
            callsB.GetProperty("classifierItems").GetInt32(), callsB.GetProperty("classifierCalls").GetInt32(),
            callsB.GetProperty("matchedLines").GetInt32(), callsB.GetProperty("knownClassifiedSkipped").GetInt32()));
        Assert.Equal((0, 0), (worldB.Script.ProductCalls, worldB.Script.MerchandiseCalls));
        // A's private proposal, sources and receipt are not reachable from B.
        foreach (var url in new[] { $"/api/v1/catalog/proposal-bundles/{bundle}", $"/api/v1/catalog/proposal-bundles/{bundle}/relink-preview",
                     $"/api/v1/receipts/{runA.ReceiptId}", $"/api/v1/receipts/{runA.ReceiptId}/drafts/{runA.DraftId}", $"/api/v1/receipts/{runA.ReceiptId}/revisions/{revision}" })
        {
            using var denied = await b.Http.GetAsync(url);
            Assert.Contains(denied.StatusCode, new[] { HttpStatusCode.Forbidden, HttpStatusCode.NotFound });
        }
        Assert.DoesNotContain((await GetAsync(b, "/api/v1/contributions/sources")).EnumerateArray(), row => row.GetProperty("bundleId").GetGuid() == bundle);
        Assert.DoesNotContain(bundle.ToString(), (await GetAsync(b, "/api/v1/catalog/proposals")).GetRawText());

        // Step 6a. A later receipt of B with the same alias and a different printed weight (380G): product kept, format withheld, review.
        var runConflict = await worldB.RunAsync(Build(chainName, storeCodeB, null, null, new Item($"{alias} 380G 9,99", "9.99")));
        var conflictLine = Assert.Single(await worldB.LinesAsync(runConflict));
        Assert.Equal<(Guid?, Guid?, ValueOrigin)>((product, null, ValueOrigin.VerifiedAlias), (conflictLine.ProductId, conflictLine.FormatId, conflictLine.ResolutionSource));
        var conflict = Assert.Single((await worldB.ResolutionAsync(runConflict)).GetProperty("lines").EnumerateArray());
        Assert.True(conflict.GetProperty("needsReview").GetBoolean());
        Assert.Contains("FormatEvidenceConflict", conflict.GetProperty("reasons").EnumerateArray().Select(item => item.GetString()));

        // Step 6b. The curator adds a 380 g format superseding 400 g. A's old purchase still shows 400 g; new receipts are reviewed.
        using var superseding = await SendAsync(curator, HttpMethod.Post, $"/api/v1/catalog/products/{product}/formats",
            new { netQuantity = 380m, netUnit = "g", saleUnit = "pz", validFrom = "2026-12-01", supersedesFormatId = format });
        Assert.Equal(HttpStatusCode.Created, superseding.StatusCode);
        var format380 = (await BodyAsync(superseding)).GetProperty("id").GetGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var line = await db.ReceiptLineVersions.IgnoreQueryFilters().SingleAsync(row => row.IsPublished && row.SnapshotId == newRevision);
            Assert.Equal<(Guid?, decimal?)>((format, 400m), (line.FormatId, line.FormatNetQuantity));
            var old = await db.ReceiptLineVersions.IgnoreQueryFilters().SingleAsync(row => row.IsPublished && row.SnapshotId == revision);
            Assert.Null(old.ProductId);
        }
        var runChanged = await worldB.RunAsync(BuildOn("2026-12-01", chainName, storeCodeB, null, null, new Item($"{alias} 9,99", "9.99")));
        var changedLine = Assert.Single(await worldB.LinesAsync(runChanged));
        Assert.Equal<(Guid?, Guid?)>((product, null), (changedLine.ProductId, changedLine.FormatId));
        var changed = Assert.Single((await worldB.ResolutionAsync(runChanged)).GetProperty("lines").EnumerateArray());
        Assert.True(changed.GetProperty("needsReview").GetBoolean());
        Assert.Contains("FormatChanged", changed.GetProperty("reasons").EnumerateArray().Select(item => item.GetString()));
        var runPrinted = await worldB.RunAsync(BuildOn("2026-12-01", chainName, storeCodeB, null, null, new Item($"{alias} 380G 9,99", "9.99")));
        Assert.Equal(format380, Assert.Single(await worldB.LinesAsync(runPrinted)).FormatId);
        // The earlier (11-30) purchase date still resolves the 400 g format.
        var sameDay = await worldB.RunAsync(Build(chainName, storeCodeB, null, null, new Item($"{alias} 9,99", "9.99")));
        Assert.Equal(format, Assert.Single(await worldB.LinesAsync(sameDay)).FormatId);
        Assert.Equal((0, 0), (worldB.Script.ProductCalls, worldB.Script.MerchandiseCalls)); // five jobs of B, never a text specialist
        Assert.Equal((1, 1), (worldA.Script.ProductCalls, worldA.Script.MerchandiseCalls));
    }

    [PostgresFact]
    public async Task Contextual_approval_by_a_curator_proposes_and_approves_in_one_request_with_two_audit_actions()
    {
        using var member = await LoginAsync(factory.CuratorMember);
        var sfx = Convert.ToHexString(Guid.NewGuid().ToByteArray()[..5]).ToLowerInvariant();
        // Brand only: other tests scan the curator workspace proposals expecting a name in every payload.
        object[] items = [new { key = "b", type = "Brand", name = $"Marca G3 {sfx}", country = "IT" }];
        await DecideAsync(member, "Catalog", true);
        try
        {
            using var done = await SendAsync(member, HttpMethod.Post, "/api/v1/catalog/proposals/contextual-approve", new { items }, Guid.NewGuid().ToString("N"));
            Assert.Equal(HttpStatusCode.OK, done.StatusCode);
            var approved = await BodyAsync(done);
            Assert.Equal("Approved", approved.GetProperty("status").GetString());
            var bundleId = approved.GetProperty("bundleId").GetGuid();
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var actions = await db.CatalogAuditEvents.Where(row => row.EntityId == bundleId).OrderBy(row => row.OccurredAt).ToListAsync();
            Assert.Equal(["BundleSubmittedByCurator", "BundleApproved"], actions.Select(row => row.Action).ToArray());
            Assert.All(actions, row => Assert.Equal(factory.CuratorMember.Id, row.ActorId));
            Assert.Single(actions.Select(row => row.CorrelationId).Distinct());
        }
        finally
        {
            await DecideAsync(member, "Catalog", false);
        }
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------

    /// <summary>
    /// No market claim: the slice has no market-observation table yet, and every price source of the receipt is still pending.
    /// </summary>
    private async Task AssertNoMarketClaimAsync(Guid workspace, Guid receipt)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var sources = await db.PriceObservationSources.IgnoreQueryFilters().Where(row => row.WorkspaceId == workspace && row.ReceiptId == receipt).ToListAsync();
        Assert.NotEmpty(sources);
        Assert.All(sources, source => Assert.Contains(source.Status, new[] { PriceSourceStatus.PendingIdentity, PriceSourceStatus.PendingAuthorization,
            PriceSourceStatus.PendingReview, PriceSourceStatus.Withdrawn }));
        Assert.Contains(sources, source => source.Status != PriceSourceStatus.Withdrawn);
        var tables = await db.Database.SqlQuery<string>($"SELECT table_name AS \"Value\" FROM information_schema.tables WHERE table_name ILIKE '%observation%' OR table_name ILIKE '%market%'").ToListAsync();
        Assert.Equal(["price_observation_sources"], tables);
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

    private static async Task DecideAsync(Client client, string type, bool authorized)
    {
        using var response = await SendAsync(client, HttpMethod.Put, $"/api/v1/contributions/{type}", new { authorized });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<Guid> ConfirmAsync(Client client, Run run, long version)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/receipts/{run.ReceiptId}/drafts/{run.DraftId}/confirm")
            { Content = JsonContent.Create(new { coverageAttestation = "Reviewed all printed pages of the synthetic receipt" }) };
        request.Headers.Add("X-CSRF-TOKEN", client.Token);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        using var response = await client.Http.SendAsync(request);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await BodyAsync(response)).GetProperty("revisionId").GetGuid();
    }

    private static Task<JsonElement> BodyAsync(HttpResponseMessage response) => response.Content.ReadFromJsonAsync<JsonElement>();
}
