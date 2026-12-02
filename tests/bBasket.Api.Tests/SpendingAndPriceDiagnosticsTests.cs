using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>
/// X4.05-X4.07: spending groups for receipts without a verified store (printed merchant, never presented as verified), the
/// personal price list regardless of consent and catalog identity, and the owner diagnostics and re-evaluation of price
/// sources. Everything is synthetic; each test uses its own months so the shared database cannot leak between tests.
/// </summary>
[Collection(nameof(IdentityDatabase))]
public sealed class SpendingAndPriceDiagnosticsTests(IdentityDatabase factory)
{
    private sealed record Client(HttpClient Http, string Token) : IDisposable
    {
        public void Dispose() => Http.Dispose();
    }

    private sealed record Line(string Description, string Amount, string? Quantity = "1", Guid? Product = null, Guid? Format = null);
    private sealed record Made(Guid Receipt, Guid Revision);

    // ---- A05: spending groups ----------------------------------------------------------------------------------------

    [PostgresFact]
    public async Task Receipts_without_a_verified_store_are_grouped_by_printed_merchant_as_unverified_and_totals_survive_a_store_relink()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var sfx = Suffix();
        var (_, store) = await ChainAndStoreAsync(b, sfx);
        const string period = "from=2031-05-01&to=2031-05-31";

        var verified = await MakeAsync(a, store, "Verified Shop", "Via Verificata 1", "2031-05-02", "EUR", "10.00");
        var first = await MakeAsync(a, null, "Mercato Sintetico Srl", "V. Roma 1", "2031-05-03", "EUR", "20.00");
        var second = await MakeAsync(a, null, "MERCATO  SINTETICO SRL", "Via Roma, 1", "2031-05-04", "EUR", "5.50");
        var other = await MakeAsync(a, null, $"Altro Negozio {sfx}", null, "2031-05-05", "EUR", "7.25");
        var nameless = await MakeAsync(a, null, null, null, "2031-05-06", "EUR", "3.00");
        await PublishDirectAsync(factory.AccountA, "USD", 4.00m, new DateOnly(2031, 5, 7), "Mercato Sintetico Srl", "Via Roma 1");
        await MakeAsync(peer, null, "Mercato Sintetico Srl", "Via Roma 1", "2031-05-08", "EUR", "99.00");

        var before = await GetAsync(a, "/api/v1/spending/summary?" + period);
        AssertGroupsAddUp(before);
        var eur = Currency(before, "EUR");
        var usd = Currency(before, "USD");
        Assert.Equal(("5", "45.75"), (eur.GetProperty("totals").GetProperty("receiptCount").GetInt32().ToString(), eur.GetProperty("totals").GetProperty("declaredDue").GetString()));
        Assert.Equal(("1", "4.00"), (usd.GetProperty("totals").GetProperty("receiptCount").GetInt32().ToString(), usd.GetProperty("totals").GetProperty("declaredDue").GetString()));

        // The verified chain is unchanged; everything else sits in the unverified bucket and says so.
        var chains = eur.GetProperty("chains").EnumerateArray().ToArray();
        var verifiedChain = Assert.Single(chains, chain => chain.GetProperty("chainId").ValueKind != JsonValueKind.Null);
        Assert.Equal("Verified", verifiedChain.GetProperty("identity").GetString());
        Assert.Equal("Verified", Assert.Single(verifiedChain.GetProperty("stores").EnumerateArray()).GetProperty("identity").GetString());
        var bucket = Assert.Single(chains, chain => chain.GetProperty("chainId").ValueKind == JsonValueKind.Null);
        Assert.Equal("Unverified", bucket.GetProperty("identity").GetString());
        var groups = bucket.GetProperty("stores").EnumerateArray().ToArray();
        Assert.Equal(new[] { "PrintedUnverified", "PrintedUnverified", "Unknown" }, groups.Select(group => group.GetProperty("identity").GetString()).ToArray());
        Assert.All(groups, group => Assert.Equal(JsonValueKind.Null, group.GetProperty("storeId").ValueKind));
        var printed = Assert.Single(groups, group => group.GetProperty("totals").GetProperty("receiptCount").GetInt32() == 2);
        Assert.Equal("25.50", printed.GetProperty("totals").GetProperty("declaredDue").GetString());
        var key = printed.GetProperty("printedKey").GetString()!;
        Assert.Contains("MERCATO SINTETICO", key);
        // The printed text is shown as printed: one of the spellings of the group, never the normalized key.
        Assert.Contains(printed.GetProperty("printedName").GetString(), new[] { "Mercato Sintetico Srl", "MERCATO  SINTETICO SRL" });
        Assert.Equal(JsonValueKind.Null, groups[^1].GetProperty("printedKey").ValueKind);
        Assert.Equal("3.00", groups[^1].GetProperty("totals").GetProperty("declaredDue").GetString());
        // Same printed merchant in another currency is another group: currencies are never added together.
        var usdGroup = Assert.Single(Assert.Single(usd.GetProperty("chains").EnumerateArray()).GetProperty("stores").EnumerateArray());
        Assert.Equal((key, "PrintedUnverified"), (usdGroup.GetProperty("printedKey").GetString(), usdGroup.GetProperty("identity").GetString()));

        // Drill-down per group lists receipts with their link targets; another workspace sees nothing of it.
        var rows = await GetAsync(a, $"/api/v1/spending/receipts?{period}&currency=EUR&printedGroup={Uri.EscapeDataString(key)}&limit=1");
        var firstPage = Assert.Single(rows.GetProperty("items").EnumerateArray());
        var cursor = rows.GetProperty("nextCursor").GetString();
        Assert.NotNull(cursor);
        var secondPage = Assert.Single((await GetAsync(a, $"/api/v1/spending/receipts?{period}&currency=EUR&printedGroup={Uri.EscapeDataString(key)}&limit=1&cursor={Uri.EscapeDataString(cursor)}"))
            .GetProperty("items").EnumerateArray());
        Assert.Equal(new[] { second.Receipt, first.Receipt }, new[] { firstPage, secondPage }.Select(item => item.GetProperty("receiptId").GetGuid()).ToArray());
        Assert.Equal(second.Revision, firstPage.GetProperty("revisionId").GetGuid());
        Assert.Equal(("PrintedUnverified", "5.50", "EUR", "2031-05-04", true), (firstPage.GetProperty("identity").GetString(), firstPage.GetProperty("declaredDue").GetString(),
            firstPage.GetProperty("currency").GetString(), firstPage.GetProperty("purchaseDate").GetString(), firstPage.GetProperty("storeLink").GetProperty("possible").GetBoolean()));
        Assert.Equal(nameless.Receipt, Assert.Single((await GetAsync(a, $"/api/v1/spending/receipts?{period}&unknownGroup=true&currency=EUR")).GetProperty("items").EnumerateArray()).GetProperty("receiptId").GetGuid());
        Assert.Equal("Unknown", Assert.Single((await GetAsync(a, $"/api/v1/spending/receipts?{period}&unknownGroup=true&currency=EUR")).GetProperty("items").EnumerateArray()).GetProperty("identity").GetString());
        Assert.Equal(verified.Receipt, Assert.Single((await GetAsync(a, $"/api/v1/spending/receipts?{period}&storeId={store}")).GetProperty("items").EnumerateArray()).GetProperty("receiptId").GetGuid());
        Assert.Equal(5, (await GetAsync(a, $"/api/v1/spending/receipts?{period}&unknownStore=true")).GetProperty("items").GetArrayLength());
        Assert.Empty((await GetAsync(peer, $"/api/v1/spending/receipts?{period}&storeId={store}")).GetProperty("items").EnumerateArray());
        var peerGroup = await GetAsync(peer, $"/api/v1/spending/receipts?{period}&currency=EUR&printedGroup={Uri.EscapeDataString(key)}");
        Assert.DoesNotContain(first.Receipt.ToString(), peerGroup.GetRawText());
        Assert.Equal(1, peerGroup.GetProperty("items").GetArrayLength());
        foreach (var bad in new[] { "storeId=" + Guid.Empty, "unknownGroup=true&printedGroup=X", "unknownGroup=true&storeId=" + store, "limit=0", "limit=101", "cursor=not-a-cursor", "from=2031-06-01&to=2031-05-01", "currency=EURO" })
        {
            using var response = await a.Http.GetAsync("/api/v1/spending/receipts?" + bad);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        using var anonymous = factory.CreateBrowser();
        using var unauthenticated = await anonymous.GetAsync("/api/v1/spending/receipts");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

        // Associating the printed group with a verified store (B1) moves it between groups without touching one euro or one document.
        var body = new { storeId = store, selections = new[] { first, second }.Select(item => new { receiptId = item.Receipt, expectedRevisionId = item.Revision }).ToArray() };
        using var relinked = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/store-relink", body, Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.OK, relinked.StatusCode);
        var after = await GetAsync(a, "/api/v1/spending/summary?" + period);
        AssertGroupsAddUp(after);
        foreach (var code in new[] { "EUR", "USD" })
            Assert.Equal(Currency(before, code).GetProperty("totals").GetRawText(), Currency(after, code).GetProperty("totals").GetRawText());
        var movedChain = Assert.Single(Currency(after, "EUR").GetProperty("chains").EnumerateArray(), chain => chain.GetProperty("chainId").ValueKind != JsonValueKind.Null);
        Assert.Equal(3, movedChain.GetProperty("totals").GetProperty("receiptCount").GetInt32());
        Assert.Equal("35.50", movedChain.GetProperty("totals").GetProperty("declaredDue").GetString());
        var left = Assert.Single(Currency(after, "EUR").GetProperty("chains").EnumerateArray(), chain => chain.GetProperty("chainId").ValueKind == JsonValueKind.Null);
        Assert.Equal(2, left.GetProperty("stores").GetArrayLength());
        Assert.Empty((await GetAsync(a, $"/api/v1/spending/receipts?{period}&currency=EUR&printedGroup={Uri.EscapeDataString(key)}")).GetProperty("items").EnumerateArray());
        Assert.Equal(3, (await GetAsync(a, $"/api/v1/spending/receipts?{period}&storeId={store}")).GetProperty("items").GetArrayLength());
        Assert.Single((await GetAsync(a, $"/api/v1/spending/receipts?{period}&currency=USD&printedGroup={Uri.EscapeDataString(key)}")).GetProperty("items").EnumerateArray());
        Assert.NotEqual(Guid.Empty, other.Receipt);
    }

    // ---- A06: own prices regardless of consent and identity ------------------------------------------------------------

    [PostgresFact]
    public async Task Own_confirmed_purchases_are_listed_without_consent_with_identity_labels_and_no_false_comparison()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var sfx = Suffix();
        await DecideAsync(a, "Price", false);
        var (_, store) = await ChainAndStoreAsync(b, sfx);
        var product = await CreatedIdAsync(b, "/api/v1/catalog/products", new { canonicalName = $"Acqua Sintetica {sfx}" });
        var format = await CreatedIdAsync(b, $"/api/v1/catalog/products/{product}/formats",
            new { netQuantity = 1.5m, netUnit = "l", saleUnit = "pz", validFrom = "2026-01-01" });
        const string period = "from=2031-06-01&to=2031-06-30";
        var sku = $"COCA COLA ZERO 1,5L {sfx}";

        // The same unresolved SKU at two prices and dates, at a store and at no store at all; one resolved purchase.
        var early = await MakeAsync(a, null, "Bar Sintetico", null, "2031-06-03", "EUR", "1.69", new Line(sku, "1.69"));
        var late = await MakeAsync(a, store, "Verified Shop", null, "2031-06-17", "EUR", "1.89", new Line(sku, "1.89"));
        var resolved = await MakeAsync(a, store, "Verified Shop", null, "2031-06-10", "EUR", "0.89", new Line($"ACQUA {sfx}", "0.89", Product: product, Format: format));
        try
        {
            var search = await GetAsync(a, $"/api/v1/prices/personal?{period}&q=coca");
            var items = search.GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(new[] { "1.89", "1.69" }, items.Select(item => item.GetProperty("lineNet").GetString()).ToArray());
            Assert.Equal(new[] { late.Receipt, early.Receipt }, items.Select(item => item.GetProperty("receiptId").GetGuid()).ToArray());
            Assert.All(items, item =>
            {
                Assert.Equal("Unresolved", item.GetProperty("identity").GetString());
                Assert.Equal("PrintedText", item.GetProperty("matchedOn").GetString());
                Assert.False(item.GetProperty("comparable").GetBoolean());
                Assert.Equal("IdentityUnresolved", item.GetProperty("comparableReason").GetString());
                Assert.Equal(JsonValueKind.Null, item.GetProperty("productId").ValueKind);
                Assert.Equal(sku, item.GetProperty("printedDescription").GetString());
                Assert.Equal("None", item.GetProperty("promotion").GetString());
            });
            Assert.Equal(store, items[0].GetProperty("storeId").GetGuid());
            Assert.Equal(JsonValueKind.Null, items[1].GetProperty("storeId").ValueKind);
            Assert.Equal(early.Revision, items[1].GetProperty("revisionId").GetGuid());

            // Verified identity, filters, and text on the verified name.
            var verified = Assert.Single((await GetAsync(a, $"/api/v1/prices/personal?{period}&identity=Verified")).GetProperty("items").EnumerateArray());
            Assert.Equal(("Verified", true, product, $"Acqua Sintetica {sfx}"), (verified.GetProperty("identity").GetString(), verified.GetProperty("comparable").GetBoolean(),
                verified.GetProperty("productId").GetGuid(), verified.GetProperty("productName").GetString()));
            var unit = verified.GetProperty("prices").EnumerateArray().Select(price => (price.GetProperty("basis").GetString(), price.GetProperty("unit").GetString())).ToArray();
            Assert.Contains(("Pack", "pack"), unit);
            Assert.Equal("ProductName", Assert.Single((await GetAsync(a, $"/api/v1/prices/personal?{period}&q=acqua%20sintetica")).GetProperty("items").EnumerateArray()).GetProperty("matchedOn").GetString());
            Assert.Equal(2, (await GetAsync(a, $"/api/v1/prices/personal?{period}&identity=Unresolved")).GetProperty("items").GetArrayLength());
            Assert.Equal(2, (await GetAsync(a, $"/api/v1/prices/personal?{period}&storeId={store}")).GetProperty("items").GetArrayLength());
            Assert.Equal(0, (await GetAsync(a, $"/api/v1/prices/personal?{period}&q=nothing-like-this-{sfx}")).GetProperty("items").GetArrayLength());
            Assert.Equal(3, (await GetAsync(a, $"/api/v1/prices/personal?{period}&promo=no")).GetProperty("items").GetArrayLength());
            Assert.Equal(0, (await GetAsync(a, $"/api/v1/prices/personal?{period}&promo=yes")).GetProperty("items").GetArrayLength());

            // A discount component on one line makes that line (only) a known promotion.
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(factory.AccountA.WorkspaceId!.Value);
                var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
                var line = await db.ReceiptLineVersions.AsNoTracking().SingleAsync(row => row.SnapshotId == late.Revision && row.IsPublished);
                var fragment = new RawPrintedFragment { Id = Guid.NewGuid(), WorkspaceId = line.WorkspaceId, ReceiptId = line.ReceiptId, SnapshotId = late.Revision,
                    IsPublished = true, PageIndex = 0, Origin = FragmentOrigin.Printed, Sequence = 99, RawText = "SCONTO", Kind = FragmentKind.Discount };
                db.Add(fragment);
                await db.SaveChangesAsync();
                db.Add(new ReceiptEconomicComponent { Id = Guid.NewGuid(), WorkspaceId = line.WorkspaceId, ReceiptId = line.ReceiptId, SnapshotId = late.Revision,
                    IsPublished = true, PrimarySourceFragmentId = fragment.Id, LineVersionId = line.Id, EventKey = "x4-discount", Kind = EconomicComponentKind.Discount,
                    SignedAmount = -0.20m, Inclusion = EconomicInclusion.Counted, Attribution = DiscountAttribution.General });
                await db.SaveChangesAsync();
            }
            var promoted = Assert.Single((await GetAsync(a, $"/api/v1/prices/personal?{period}&promo=yes")).GetProperty("items").EnumerateArray());
            Assert.Equal((late.Receipt, "Discounted"), (promoted.GetProperty("receiptId").GetGuid(), promoted.GetProperty("promotion").GetString()));
            Assert.Equal(2, (await GetAsync(a, $"/api/v1/prices/personal?{period}&promo=no")).GetProperty("items").GetArrayLength());

            // Consent was never needed, and nothing was shared: the market is empty and the peer sees none of these lines.
            Assert.False((await GetAsync(a, "/api/v1/contributions/price-sources")).GetProperty("summary").GetProperty("sharingEnabled").GetBoolean());
            Assert.Equal(0, (await GetAsync(peer, $"/api/v1/market/prices?productId={product}")).GetProperty("observationCount").GetInt32());
            var foreign = await GetAsync(peer, $"/api/v1/prices/personal?{period}&q=coca");
            Assert.Empty(foreign.GetProperty("items").EnumerateArray());
            Assert.Empty((await GetAsync(peer, $"/api/v1/prices/personal?{period}")).GetProperty("items").EnumerateArray());
            foreach (var bad in new[] { "identity=Maybe", "promo=maybe", "q=" + new string('x', 121) })
            {
                using var response = await a.Http.GetAsync($"/api/v1/prices/personal?{bad}");
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }

        }
        finally
        {
            await VoidAsync(a, early, late, resolved);
        }
    }

    // ---- A07: consent, diagnostics and re-evaluation -----------------------------------------------------------------------

    [PostgresFact]
    public async Task Sources_explain_why_nothing_is_shared_and_a_reevaluation_recovers_them_without_consent_or_duplicates()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var sfx = Suffix();
        await DecideAsync(a, "Price", false);
        var (_, store) = await ChainAndStoreAsync(b, sfx);
        var product = await CreatedIdAsync(b, "/api/v1/catalog/products", new { canonicalName = $"Pelati Diagnostici {sfx}" });
        var format = await CreatedIdAsync(b, $"/api/v1/catalog/products/{product}/formats",
            new { netQuantity = 400m, netUnit = "g", drainedQuantity = 300m, drainedUnit = "g", saleUnit = "pz", validFrom = "2026-01-01" });

        // R1: nothing known. R2: all known (only consent missing). R3: store known, quantity missing. R4: product known, store missing.
        var unknown = await MakeAsync(a, null, "Bar Diagnostico", null, "2031-07-01", "EUR", "3.00", new Line($"VOCE IGNOTA {sfx}", "3.00"));
        var ready = await MakeAsync(a, store, "Verified Shop", null, "2031-07-02", "EUR", "3.00", new Line($"PELATI {sfx}", "3.00", Product: product, Format: format));
        var noQuantity = await MakeAsync(a, store, "Verified Shop", null, "2031-07-03", "EUR", "3.00", new Line($"PELATI {sfx}", "3.00", Quantity: null, Product: product, Format: format));
        var noStore = await MakeAsync(a, null, "Verified Shop", "Via Senza Negozio 9", "2031-07-04", "EUR", "3.50", new Line($"PELATI {sfx}", "3.50", Product: product, Format: format));
        try
        {            var receipts = new[] { unknown, ready, noQuantity, noStore }.Select(item => item.Receipt).ToArray();

            var diagnostics = await GetAsync(a, "/api/v1/contributions/price-sources?limit=200");
            JsonElement Source(Made made) => diagnostics.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("receiptId").GetGuid() == made.Receipt);
            Assert.False(diagnostics.GetProperty("summary").GetProperty("sharingEnabled").GetBoolean());
            AssertSource(Source(unknown), "PendingIdentity", "VerifiedIdentityRequired", "ProposeOrLinkProduct", ["ProposeOrLinkProduct", "AssociateStore"], $"VOCE IGNOTA {sfx}", "2031-07-01");
            AssertSource(Source(ready), "PendingAuthorization", "PriceOptInRequired", "EnableSharing", ["EnableSharing"], $"PELATI {sfx}", "2031-07-02");
            AssertSource(Source(noQuantity), "PendingReview", "QuantityUncertain", "CorrectQuantity", ["CorrectQuantity"], $"PELATI {sfx}", "2031-07-03");
            AssertSource(Source(noStore), "PendingIdentity", "VerifiedIdentityRequired", "AssociateStore", ["AssociateStore"], $"PELATI {sfx}", "2031-07-04");
            Assert.Equal(product, Source(ready).GetProperty("productId").GetGuid());
            Assert.Equal((true, true), (Source(unknown).GetProperty("missingProduct").GetBoolean(), Source(unknown).GetProperty("missingStore").GetBoolean()));

            // Filters by receipt, status and reason; the summary says how many are stuck for which reason.
            var byReceipt = await GetAsync(a, $"/api/v1/contributions/price-sources?receiptId={noQuantity.Receipt}");
            Assert.Equal("QuantityUncertain", Assert.Single(byReceipt.GetProperty("items").EnumerateArray()).GetProperty("reason").GetString());
            Assert.Equal(1, byReceipt.GetProperty("summary").GetProperty("total").GetInt32());
            var byReason = await GetAsync(a, "/api/v1/contributions/price-sources?reason=VerifiedIdentityRequired&status=PendingIdentity&current=true");
            Assert.Equal(new[] { unknown.Receipt, noStore.Receipt }.Order(), byReason.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("receiptId").GetGuid()).Where(receipts.Contains).Order());
            var summary = (await GetAsync(a, "/api/v1/contributions/price-sources")).GetProperty("summary");
            Assert.Contains(summary.GetProperty("byReason").EnumerateArray(), row => row.GetProperty("reason").GetString() == "PriceOptInRequired" && row.GetProperty("count").GetInt32() >= 1);
            Assert.Equal(summary.GetProperty("total").GetInt32(), summary.GetProperty("byStatus").EnumerateArray().Sum(row => row.GetProperty("count").GetInt32()));
            foreach (var bad in new[] { "status=Nope", "reason=" + new string('x', 65), "reason=a b", "limit=0", "cursor=zzz", "receiptId=" + Guid.Empty })
            {
                using var response = await a.Http.GetAsync("/api/v1/contributions/price-sources?" + bad);
                Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            }

            // Owner only: the peer sees none of it and cannot re-evaluate (or probe) another workspace's receipts.
            var foreign = await GetAsync(peer, $"/api/v1/contributions/price-sources?receiptId={ready.Receipt}");
            Assert.Empty(foreign.GetProperty("items").EnumerateArray());
            Assert.Equal(0, foreign.GetProperty("summary").GetProperty("total").GetInt32());
            using var probe = await SendAsync(peer, HttpMethod.Post, "/api/v1/contributions/price-sources/reevaluate", new { receiptIds = new[] { ready.Receipt } }, Guid.NewGuid().ToString("N"));
            Assert.Equal(HttpStatusCode.NotFound, probe.StatusCode);
            using var unauthenticated = await factory.CreateBrowser().PostAsJsonAsync("/api/v1/contributions/price-sources/reevaluate", new { });
            Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
            foreach (var bad in new object[] { new { receiptIds = Array.Empty<Guid>() }, new { receiptIds = new[] { Guid.Empty } } })
            {
                using var response = await SendAsync(a, HttpMethod.Post, "/api/v1/contributions/price-sources/reevaluate", bad);
                Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            }

            // Re-evaluating without consent changes nothing and never enables sharing.
            var key = Guid.NewGuid().ToString("N");
            var none = await ReevaluateAsync(a, new { receiptIds = receipts }, key);
            Assert.Equal(0, none.GetProperty("changed").GetInt32());
            Assert.True(none.GetProperty("evaluated").GetInt32() >= 4);
            using (var replay = await SendAsync(a, HttpMethod.Post, "/api/v1/contributions/price-sources/reevaluate", new { receiptIds = receipts }, key))
                Assert.Equal("true", replay.Headers.GetValues("Idempotent-Replayed").Single());
            Assert.False((await ReevaluateAsync(a, new { })).GetProperty("summary").GetProperty("sharingEnabled").GetBoolean());
            Assert.Equal(0, (await GetAsync(peer, $"/api/v1/market/prices?productId={product}")).GetProperty("observationCount").GetInt32());
            Assert.Empty(await ObservationsAsync(product));

            // Opt-in publishes only what is eligible: R2 now, never R1, R3 or R4.
            await DecideAsync(a, "Price", true);
            try
            {
                Assert.Equal(1, (await GetAsync(peer, $"/api/v1/market/prices?productId={product}")).GetProperty("observationCount").GetInt32());
                Assert.Equal("Published", Assert.Single((await GetAsync(a, $"/api/v1/contributions/price-sources?receiptId={ready.Receipt}")).GetProperty("items").EnumerateArray()).GetProperty("status").GetString());
                Assert.Equal("PendingIdentity", Assert.Single((await GetAsync(a, $"/api/v1/contributions/price-sources?receiptId={noStore.Receipt}")).GetProperty("items").EnumerateArray()).GetProperty("status").GetString());

                // Identity correction: the store association (B1) re-evaluates the sources of R4 and publishes them.
                var body = new { storeId = store, selections = new[] { new { receiptId = noStore.Receipt, expectedRevisionId = noStore.Revision } } };
                using var relinked = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/store-relink", body, Guid.NewGuid().ToString("N"));
                Assert.Equal(HttpStatusCode.OK, relinked.StatusCode);
                Assert.Equal(2, (await GetAsync(peer, $"/api/v1/market/prices?productId={product}")).GetProperty("observationCount").GetInt32());
                var live = Assert.Single((await GetAsync(a, $"/api/v1/contributions/price-sources?receiptId={noStore.Receipt}&current=true")).GetProperty("items").EnumerateArray());
                Assert.Equal(("Published", "Eligible"), (live.GetProperty("status").GetString(), live.GetProperty("reason").GetString()));

                // A stuck source (simulating a missed trigger) is recovered by the owner's re-evaluation, on the same observation, once.
                var observations = (await ObservationsAsync(product)).Select(row => row.Id).Order().ToArray();
                var sourceId = live.GetProperty("id").GetGuid();
                await ExecuteAsync("UPDATE personal.price_observation_sources SET status = 'PendingReview', reason = 'Evaluating' WHERE id = @id", ("id", sourceId));
                var recovered = await ReevaluateAsync(a, new { receiptIds = new[] { noStore.Receipt } });
                Assert.Equal(1, recovered.GetProperty("changed").GetInt32());
                var again = await ReevaluateAsync(a, new { receiptIds = new[] { noStore.Receipt } });
                Assert.Equal(0, again.GetProperty("changed").GetInt32());
                Assert.Equal("Published", Assert.Single((await GetAsync(a, $"/api/v1/contributions/price-sources?receiptId={noStore.Receipt}&current=true")).GetProperty("items").EnumerateArray()).GetProperty("status").GetString());
                Assert.Equal(observations, (await ObservationsAsync(product)).Select(row => row.Id).Order().ToArray());
                Assert.Equal(2, (await GetAsync(peer, $"/api/v1/market/prices?productId={product}")).GetProperty("observationCount").GetInt32());
            }
            finally
            {
                await DecideAsync(a, "Price", false);
            }

            // Revocation withdraws what was shared while the personal prices stay.
            Assert.Equal(0, (await GetAsync(peer, $"/api/v1/market/prices?productId={product}")).GetProperty("observationCount").GetInt32());
            Assert.Equal(3, (await GetAsync(a, "/api/v1/prices/personal?from=2031-07-01&to=2031-07-31&identity=Verified")).GetProperty("items").GetArrayLength());
            Assert.Equal("PendingAuthorization", Assert.Single((await GetAsync(a, $"/api/v1/contributions/price-sources?receiptId={ready.Receipt}&current=true")).GetProperty("items").EnumerateArray()).GetProperty("status").GetString());
        }
        finally
        {
            await VoidAsync(a, unknown, ready, noQuantity, noStore);
        }
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------------

    private static void AssertSource(JsonElement source, string status, string reason, string action, string[] actions, string printed, string day)
    {
        Assert.Equal((status, reason, action), (source.GetProperty("status").GetString(), source.GetProperty("reason").GetString(), source.GetProperty("suggestedAction").GetString()));
        Assert.Equal(actions, source.GetProperty("suggestedActions").EnumerateArray().Select(row => row.GetString()).ToArray());
        Assert.Equal((printed, day), (source.GetProperty("printedDescription").GetString(), source.GetProperty("receiptDate").GetString()));
    }

    /// <summary>Per currency the sum of the chain totals and the sum of the group totals equal the currency totals, field by field.</summary>
    private static void AssertGroupsAddUp(JsonElement summary)
    {
        foreach (var currency in summary.GetProperty("currencies").EnumerateArray())
        {
            var total = currency.GetProperty("totals");
            var chains = currency.GetProperty("chains").EnumerateArray().ToArray();
            var stores = chains.SelectMany(chain => chain.GetProperty("stores").EnumerateArray()).ToArray();
            foreach (var (name, parts) in new[] { ("chains", chains.Select(chain => chain.GetProperty("totals"))), ("stores", stores.Select(store => store.GetProperty("totals"))) })
            {
                var all = parts.ToArray();
                foreach (var field in new[] { "receiptCount", "discrepancyCount", "coveredPaymentCount", "partialPaymentCount", "missingPaymentCount" })
                    Assert.True(total.GetProperty(field).GetInt32() == all.Sum(row => row.GetProperty(field).GetInt32()), $"{name}.{field}");
                foreach (var field in new[] { "declaredDue", "computedDue", "difference" })
                    Assert.True(Money(total, field) == all.Sum(row => Money(row, field)), $"{name}.{field}");
            }
        }
    }

    private static decimal Money(JsonElement element, string field) => decimal.Parse(element.GetProperty(field).GetString()!, CultureInfo.InvariantCulture);

    private static JsonElement Currency(JsonElement summary, string code)
        => summary.GetProperty("currencies").EnumerateArray().Single(row => row.GetProperty("currency").GetString() == code);

    private Task<Made> MakeAsync(Client client, Guid? store, string? merchant, string? address, string day, string currency, string total)
        => MakeAsync(client, store, merchant, address, day, currency, total, new Line("Voce sintetica " + Guid.NewGuid().ToString("N"), total));

    private async Task<Made> MakeAsync(Client client, Guid? store, string? merchant, string? address, string day, string currency, string total, Line line)
    {
        var body = new
        {
            header = new { storeId = store, merchantName = merchant, merchantAddress = address, purchaseDate = day, currency,
                receiptNumber = Guid.NewGuid().ToString("N"), declaredTotal = total },
            lines = new[]
            {
                new
                {
                    description = line.Description, kind = "Product", quantity = line.Quantity, saleUnit = "piece",
                    unitPrice = line.Quantity is null ? null : line.Amount, lineAmount = line.Amount,
                    resolutionChange = line.Product is not null, productId = line.Product, formatId = line.Format
                }
            }
        };
        using var response = await SendAsync(client, HttpMethod.Post, "/api/v1/receipts", body, Guid.NewGuid().ToString("N"));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var created = await BodyAsync(response);
        var receipt = created.GetProperty("receiptId").GetGuid();
        var draft = created.GetProperty("draftId").GetGuid();
        var version = (await GetAsync(client, $"/api/v1/receipts/{receipt}/drafts/{draft}")).GetProperty("draftVersion").GetInt64();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/receipts/{receipt}/drafts/{draft}/confirm") { Content = JsonContent.Create(new { }) };
        request.Headers.Add("X-CSRF-TOKEN", client.Token);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        using var confirmed = await client.Http.SendAsync(request);
        Assert.True(confirmed.StatusCode == HttpStatusCode.Created, await confirmed.Content.ReadAsStringAsync());
        return new Made(receipt, (await BodyAsync(confirmed)).GetProperty("revisionId").GetGuid());
    }

    /// <summary>A published receipt in a currency the confirmation flow does not accept yet (rows written directly, like the spending summary tests do).</summary>
    private async Task PublishDirectAsync(IdentityDatabase.TestAccount account, string currency, decimal total, DateOnly day, string merchant, string address)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(account.WorkspaceId!.Value);
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var receipt = new Receipt { Id = Guid.NewGuid(), WorkspaceId = account.WorkspaceId!.Value, CreatedAt = DateTimeOffset.UtcNow };
        db.Receipts.Add(receipt);
        await db.SaveChangesAsync();
        var revision = new ReceiptRevision
        {
            Id = Guid.NewGuid(), WorkspaceId = receipt.WorkspaceId, ReceiptId = receipt.Id, RevisionNumber = 1, PublishedByUserId = account.Id,
            PublishedAt = DateTimeOffset.UtcNow, PurchaseDate = day, Currency = currency, DeclaredTotal = total, ComputedDue = total,
            ReconciliationStatus = ReconciliationStatus.Reconciled, MerchantName = merchant, MerchantAddress = address
        };
        db.Add(revision);
        await db.SaveChangesAsync();
        receipt.PublishedRevisionId = revision.Id;
        receipt.Status = ReceiptStatus.Active;
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Voids the fixtures so eligible price sources of the shared workspace do not outlive the test (another test grants sharing and
    /// would publish them). The list is newest first, so the receipts of the running test are on its first page.
    /// </summary>
    private static async Task VoidAsync(Client client, params Made[] made)
    {
        var list = await GetAsync(client, "/api/v1/receipts?limit=50");
        foreach (var item in made)
        {
            var version = list.GetProperty("items").EnumerateArray().Single(row => row.GetProperty("receiptId").GetGuid() == item.Receipt).GetProperty("receiptVersion").GetInt64();
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/receipts/{item.Receipt}/void") { Content = JsonContent.Create(new { reason = "Fixture cleanup" }) };
            request.Headers.Add("X-CSRF-TOKEN", client.Token);
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
            request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
            using var response = await client.Http.SendAsync(request);
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        }
    }

    private async Task<(Guid Chain, Guid Store)> ChainAndStoreAsync(Client curator, string sfx)
    {
        var chain = await CreatedIdAsync(curator, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena X4B2 {sfx}", country = "IT" });
        var store = await CreatedIdAsync(curator, "/api/v1/catalog/stores", new { chainId = chain, storeCode = "B2" + sfx[..5], address = $"Via Prova {sfx[..3]} 1", city = "Prova" });
        return (chain, store);
    }

    private async Task<JsonElement> ReevaluateAsync(Client client, object body, string? key = null)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/v1/contributions/price-sources/reevaluate", body, key ?? Guid.NewGuid().ToString("N"));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await BodyAsync(response);
    }

    private async Task<List<PriceObservation>> ObservationsAsync(Guid product)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        return await db.PriceObservations.AsNoTracking().Where(row => row.ProductId == product).ToListAsync();
    }

    private async Task ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(factory.Connection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    private async Task<Client> LoginAsync(IdentityDatabase.TestAccount account)
    {
        var http = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(http, account);
        return new Client(http, await IdentityHttpTests.GetCsrfAsync(http));
    }

    private static async Task<HttpResponseMessage> SendAsync(Client client, HttpMethod method, string url, object? payload, string? key = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (payload is not null) request.Content = JsonContent.Create(payload);
        request.Headers.Add("X-CSRF-TOKEN", client.Token);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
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
        using var response = await SendAsync(client, HttpMethod.Post, url, payload, Guid.NewGuid().ToString("N"));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await BodyAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task DecideAsync(Client client, string type, bool authorized)
    {
        using var response = await SendAsync(client, HttpMethod.Put, $"/api/v1/contributions/{type}", new { authorized }, Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static Task<JsonElement> BodyAsync(HttpResponseMessage response) => response.Content.ReadFromJsonAsync<JsonElement>();

    private static string Suffix() => Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
}
