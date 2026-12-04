using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>
/// X4.05-X4.07 (+ B2 review fixes): spending groups for receipts without a verified store (persisted printed merchant key, never
/// presented as verified), the personal price list regardless of consent and catalog identity (series keys, promotion kinds,
/// unknown quantities), and the owner diagnostics and re-evaluation of price sources. Every test owns fresh workspaces
/// (<see cref="IdentityDatabase.NewOwnerAsync"/>), so consent changes and absolute counts never depend on another test.
/// Everything is synthetic.
/// </summary>
[Collection(nameof(IdentityDatabase))]
public sealed class SpendingAndPriceDiagnosticsTests(IdentityDatabase factory)
{
    private const string Reevaluate = "/api/v1/contributions/price-sources/reevaluate";

    private sealed record Client(HttpClient Http, string Token) : IDisposable
    {
        public void Dispose() => Http.Dispose();
    }

    private sealed record Line(string Description, string Amount, string? Quantity = "1", Guid? Product = null, Guid? Format = null);
    private sealed record Made(Guid Receipt, Guid Revision);

    // ---- A05: spending groups ----------------------------------------------------------------------------------------

    [PostgresFact]
    public async Task Receipts_without_a_verified_store_are_grouped_by_printed_merchant_key_and_totals_survive_a_store_relink()
    {
        var owner = await factory.NewOwnerAsync();
        var other = await factory.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var curator = await LoginAsync(factory.CuratorMember);
        using var peer = await LoginAsync(other);
        var sfx = Suffix();
        var (chain, store) = await ChainAndStoreAsync(curator, sfx);
        var deprecated = await VerifiedStoreAsync(sfx);
        const string period = "from=2031-05-01&to=2031-05-31";

        var verified = await MakeAsync(a, store, "Verified Shop", "Via Verificata 1", "2031-05-02", "EUR", "10.00");
        var first = await MakeAsync(a, null, "Mercato Sintetico Srl", "V. Roma 1", "2031-05-03", "EUR", "20.00");
        var second = await MakeAsync(a, null, "MERCATO  SINTETICO SRL", "Via Roma, 1", "2031-05-04", "EUR", "5.50");
        var elsewhere = await MakeAsync(a, null, $"Altro Negozio {sfx}", null, "2031-05-05", "EUR", "7.25");
        var nameless = await MakeAsync(a, null, null, null, "2031-05-06", "EUR", "3.00");
        var usd = await PublishDirectAsync(owner, "USD", 4.00m, new DateOnly(2031, 5, 7), "Mercato Sintetico Srl", "Via Roma 1");
        // Same name and street, two postal codes: two more groups, never merged with each other or with the group without one.
        var capA = await MakeAsync(a, null, "Mercato Sintetico Srl", "Via Roma 1, 20100 Milano", "2031-05-09", "EUR", "2.00");
        var capB = await MakeAsync(a, null, "Mercato Sintetico Srl", "Via Roma 1, 20121 Milano", "2031-05-10", "EUR", "1.00");
        // A receipt of a store that stops being verified falls back to its printed merchant group (R3-L1).
        var lapsed = await MakeAsync(a, deprecated, "Negozio Sospeso", "Via Sospesa 2", "2031-05-11", "EUR", "4.00");
        await ExecuteAsync("UPDATE catalog.stores SET status = 'Deprecated', is_verified = false WHERE id = @id", ("id", deprecated));
        await MakeAsync(peer, null, "Mercato Sintetico Srl", "Via Roma 1", "2031-05-08", "EUR", "99.00");

        // The key stays on the server; clients see only its opaque handle, scoped to the workspace (R8-L1).
        const string noCapKey = "pmk1:MERCATO SINTETICO SRL|VIA ROMA 1|";
        string Handle(string key) => PrintedMerchantKey.Handle(owner.WorkspaceId!.Value, key)!;
        var noCap = Handle(noCapKey);
        var lapsedKey = Handle("pmk1:NEGOZIO SOSPESO|VIA SOSPESA 2|");
        Assert.Matches("^[A-Za-z0-9_-]{22}$", noCap);
        Assert.NotEqual(noCap, PrintedMerchantKey.Handle(other.WorkspaceId!.Value, noCapKey));
        // The handle is persisted on each published revision and exposed on the revision read (null without a printed name).
        var firstRead = await GetAsync(a, $"/api/v1/receipts/{first.Receipt}/revisions/{first.Revision}");
        Assert.Equal(noCap, firstRead.GetProperty("printedKey").GetString());
        Assert.DoesNotContain("pmk1:", firstRead.GetRawText());
        Assert.Equal(Handle($"{noCapKey}20100"), (await GetAsync(a, $"/api/v1/receipts/{capA.Receipt}/revisions/{capA.Revision}")).GetProperty("printedKey").GetString());
        Assert.Equal(JsonValueKind.Null, (await GetAsync(a, $"/api/v1/receipts/{nameless.Receipt}/revisions/{nameless.Revision}")).GetProperty("printedKey").ValueKind);

        var before = await GetAsync(a, "/api/v1/spending/summary?" + period);
        AssertGroupsAddUp(before);
        var eur = Currency(before, "EUR");
        var dollars = Currency(before, "USD");
        Assert.Equal((8, "52.75"), (eur.GetProperty("totals").GetProperty("receiptCount").GetInt32(), eur.GetProperty("totals").GetProperty("declaredDue").GetString()));
        Assert.Equal((1, "4.00"), (dollars.GetProperty("totals").GetProperty("receiptCount").GetInt32(), dollars.GetProperty("totals").GetProperty("declaredDue").GetString()));

        // The verified chain holds only its verified store; everything else sits in the unverified bucket and says so.
        var chains = eur.GetProperty("chains").EnumerateArray().ToArray();
        var verifiedChain = Assert.Single(chains, row => row.GetProperty("chainId").ValueKind != JsonValueKind.Null);
        Assert.Equal((chain, "Verified"), (verifiedChain.GetProperty("chainId").GetGuid(), verifiedChain.GetProperty("identity").GetString()));
        Assert.Equal("Verified", Assert.Single(verifiedChain.GetProperty("stores").EnumerateArray()).GetProperty("identity").GetString());
        var bucket = Assert.Single(chains, row => row.GetProperty("chainId").ValueKind == JsonValueKind.Null);
        Assert.Equal("Unverified", bucket.GetProperty("identity").GetString());
        var groups = bucket.GetProperty("stores").EnumerateArray().ToArray();
        Assert.Equal(new[] { "PrintedUnverified", "PrintedUnverified", "PrintedUnverified", "PrintedUnverified", "PrintedUnverified", "Unknown" },
            groups.Select(group => group.GetProperty("identity").GetString()).ToArray());
        Assert.All(groups, group => Assert.Equal(JsonValueKind.Null, group.GetProperty("storeId").ValueKind));
        JsonElement Group(string key) => Assert.Single(groups, group => group.GetProperty("printedKey").GetString() == key);
        var printed = Group(noCap);
        Assert.Equal((2, "25.50"), (printed.GetProperty("totals").GetProperty("receiptCount").GetInt32(), printed.GetProperty("totals").GetProperty("declaredDue").GetString()));
        // The printed text is shown as printed: one of the spellings of the group, never the normalized key.
        Assert.Contains(printed.GetProperty("printedName").GetString(), new[] { "Mercato Sintetico Srl", "MERCATO  SINTETICO SRL" });
        Assert.Contains(printed.GetProperty("printedAddress").GetString(), new[] { "V. Roma 1", "Via Roma, 1" });
        Assert.Equal("2.00", Group(Handle($"{noCapKey}20100")).GetProperty("totals").GetProperty("declaredDue").GetString());
        Assert.Equal("1.00", Group(Handle($"{noCapKey}20121")).GetProperty("totals").GetProperty("declaredDue").GetString());
        Assert.DoesNotContain("pmk1:", before.GetRawText());
        Assert.Equal("4.00", Group(lapsedKey).GetProperty("totals").GetProperty("declaredDue").GetString());
        Assert.Equal(JsonValueKind.Null, groups[^1].GetProperty("printedKey").ValueKind);
        Assert.Equal("3.00", groups[^1].GetProperty("totals").GetProperty("declaredDue").GetString());
        // Same printed merchant in another currency is another group: currencies are never added together.
        var usdGroup = Assert.Single(Assert.Single(dollars.GetProperty("chains").EnumerateArray()).GetProperty("stores").EnumerateArray());
        Assert.Equal((noCap, "PrintedUnverified"), (usdGroup.GetProperty("printedKey").GetString(), usdGroup.GetProperty("identity").GetString()));

        // Drill-down per group, keyset paged; another workspace with the same key sees only its own receipt.
        var group = Uri.EscapeDataString(noCap);
        var rows = await GetAsync(a, $"/api/v1/spending/receipts?{period}&currency=EUR&printedGroup={group}&limit=1");
        var firstPage = Assert.Single(rows.GetProperty("items").EnumerateArray());
        var cursor = rows.GetProperty("nextCursor").GetString();
        Assert.NotNull(cursor);
        var secondPage = Assert.Single((await GetAsync(a, $"/api/v1/spending/receipts?{period}&currency=EUR&printedGroup={group}&limit=1&cursor={Uri.EscapeDataString(cursor)}"))
            .GetProperty("items").EnumerateArray());
        Assert.Equal(new[] { second.Receipt, first.Receipt }, new[] { firstPage, secondPage }.Select(item => item.GetProperty("receiptId").GetGuid()).ToArray());
        Assert.Equal(second.Revision, firstPage.GetProperty("revisionId").GetGuid());
        Assert.Equal(("PrintedUnverified", "5.50", "EUR", "2031-05-04", true, noCap), (firstPage.GetProperty("identity").GetString(), firstPage.GetProperty("declaredDue").GetString(),
            firstPage.GetProperty("currency").GetString(), firstPage.GetProperty("purchaseDate").GetString(), firstPage.GetProperty("storeLink").GetProperty("possible").GetBoolean(),
            firstPage.GetProperty("printedKey").GetString()));
        // A printed group without a currency spans currencies (each receipt keeps its own).
        Assert.Equal(new[] { usd.Receipt, second.Receipt, first.Receipt },
            Ids(await GetAsync(a, $"/api/v1/spending/receipts?{period}&printedGroup={group}")));
        var lapsedRow = Assert.Single((await GetAsync(a, $"/api/v1/spending/receipts?{period}&printedGroup={Uri.EscapeDataString(lapsedKey)}")).GetProperty("items").EnumerateArray());
        Assert.Equal((lapsed.Receipt, "PrintedUnverified", deprecated), (lapsedRow.GetProperty("receiptId").GetGuid(), lapsedRow.GetProperty("identity").GetString(),
            lapsedRow.GetProperty("storeId").GetGuid()));
        var unknownRow = Assert.Single((await GetAsync(a, $"/api/v1/spending/receipts?{period}&unknownGroup=true&currency=EUR")).GetProperty("items").EnumerateArray());
        Assert.Equal((nameless.Receipt, "Unknown"), (unknownRow.GetProperty("receiptId").GetGuid(), unknownRow.GetProperty("identity").GetString()));
        Assert.Equal(verified.Receipt, Assert.Single((await GetAsync(a, $"/api/v1/spending/receipts?{period}&storeId={store}")).GetProperty("items").EnumerateArray()).GetProperty("receiptId").GetGuid());
        // SQL keyset with unknownStore: every receipt without a verified store exactly once, newest first.
        var unverified = await PageAllAsync(a, $"/api/v1/spending/receipts?{period}&unknownStore=true&limit=3");
        Assert.Equal(new[] { lapsed, capB, capA, usd, nameless, elsewhere, second, first }.Select(item => item.Receipt).ToArray(), unverified);
        Assert.Empty((await GetAsync(peer, $"/api/v1/spending/receipts?{period}&storeId={store}")).GetProperty("items").EnumerateArray());
        // Another workspace with the same printed merchant has another handle: this one finds nothing there, its own finds its receipt.
        var peerHandle = PrintedMerchantKey.Handle(other.WorkspaceId!.Value, noCapKey);
        Assert.Empty((await GetAsync(peer, $"/api/v1/spending/receipts?{period}&printedGroup={group}&linked=any")).GetProperty("items").EnumerateArray());
        var peerGroup = await GetAsync(peer, $"/api/v1/spending/receipts?{period}&printedGroup={peerHandle}&linked=any");
        Assert.DoesNotContain(first.Receipt.ToString(), peerGroup.GetRawText());
        Assert.Equal(1, peerGroup.GetProperty("items").GetArrayLength());

        foreach (var (bad, code) in new[]
                 {
                     ("storeId=" + Guid.Empty, "invalid_store_filter"), ("unknownGroup=true&printedGroup=" + group, "invalid_store_filter"),
                     ("unknownGroup=true&storeId=" + store, "invalid_store_filter"), ("limit=0", "invalid_limit"), ("limit=101", "invalid_limit"),
                     ("cursor=not-a-cursor", "invalid_cursor"), ("from=2031-06-01&to=2031-05-01", "invalid_period"), ("currency=EURO", "invalid_currency"),
                     ("printedGroup=X", "invalid_printed_group"), ("printedGroup=" + Uri.EscapeDataString("pmk0:MERCATO||"), "invalid_printed_group"),
                     // The raw key is never accepted as a group (R8-L1), nor a handle-sized value outside the base64url alphabet.
                     ("printedGroup=" + Uri.EscapeDataString(noCapKey), "invalid_printed_group"),
                     ("printedGroup=" + Uri.EscapeDataString(new string('+', 22)), "invalid_printed_group"),
                     ("linked=any", "invalid_store_filter"), ($"printedGroup={group}&linked=bogus", "invalid_store_filter"),
                     ($"printedGroup={group}&storeId={store}", "invalid_store_filter"), ($"printedGroup={group}&unknownStore=true&linked=any", "invalid_store_filter")
                 })
        {
            using var response = await a.Http.GetAsync("/api/v1/spending/receipts?" + bad);
            Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{bad} -> {(int)response.StatusCode}");
            Assert.Equal(code, (await BodyAsync(response)).GetProperty("code").GetString());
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
        var movedChain = Assert.Single(Currency(after, "EUR").GetProperty("chains").EnumerateArray(), row => row.GetProperty("chainId").ValueKind != JsonValueKind.Null);
        Assert.Equal((3, "35.50"), (movedChain.GetProperty("totals").GetProperty("receiptCount").GetInt32(), movedChain.GetProperty("totals").GetProperty("declaredDue").GetString()));
        var left = Assert.Single(Currency(after, "EUR").GetProperty("chains").EnumerateArray(), row => row.GetProperty("chainId").ValueKind == JsonValueKind.Null);
        Assert.Equal(5, left.GetProperty("stores").GetArrayLength());
        Assert.Empty((await GetAsync(a, $"/api/v1/spending/receipts?{period}&currency=EUR&printedGroup={group}")).GetProperty("items").EnumerateArray());
        Assert.Equal(3, (await GetAsync(a, $"/api/v1/spending/receipts?{period}&storeId={store}")).GetProperty("items").GetArrayLength());
        // SQL keyset with chainId.
        Assert.Equal(new[] { second.Receipt, first.Receipt, verified.Receipt }, await PageAllAsync(a, $"/api/v1/spending/receipts?{period}&chainId={chain}&limit=1"));

        // linked=unlinked (default) is the summary's group; linked=any also finds the receipts of that printed merchant that now have a store.
        Assert.Equal(new[] { usd.Receipt }, Ids(await GetAsync(a, $"/api/v1/spending/receipts?{period}&printedGroup={group}")));
        Assert.Equal(new[] { usd.Receipt }, Ids(await GetAsync(a, $"/api/v1/spending/receipts?{period}&printedGroup={group}&linked=unlinked")));
        var any = (await GetAsync(a, $"/api/v1/spending/receipts?{period}&printedGroup={group}&linked=any&limit=2")).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(new[] { usd.Receipt, second.Receipt }, any.Select(item => item.GetProperty("receiptId").GetGuid()).ToArray());
        Assert.Equal(("Verified", store, noCap), (any[1].GetProperty("identity").GetString(), any[1].GetProperty("storeId").GetGuid(), any[1].GetProperty("printedKey").GetString()));
        Assert.Equal(new[] { usd.Receipt, second.Receipt, first.Receipt },
            await PageAllAsync(a, $"/api/v1/spending/receipts?{period}&printedGroup={group}&linked=any&limit=1"));
        // The relink wrote a new revision: it carries the key as well.
        var relinkedRevision = any[1].GetProperty("revisionId").GetGuid();
        Assert.NotEqual(second.Revision, relinkedRevision);
        Assert.Equal(noCap, (await GetAsync(a, $"/api/v1/receipts/{second.Receipt}/revisions/{relinkedRevision}")).GetProperty("printedKey").GetString());
        Assert.Single((await GetAsync(a, $"/api/v1/spending/receipts?{period}&currency=USD&printedGroup={group}")).GetProperty("items").EnumerateArray());
        Assert.Equal(1, (await GetAsync(peer, $"/api/v1/spending/receipts?{period}&printedGroup={peerHandle}&linked=any")).GetProperty("items").GetArrayLength());

        // R7-M2: a store/chain drill-down lists only receipts of a store that is verified now, like the summary groups them. A store
        // of the same chain that is deprecated afterwards keeps its receipt in the printed group, never under the chain or the store.
        const string june = "from=2031-06-01&to=2031-06-30";
        var sibling = await CreatedIdAsync(curator, "/api/v1/catalog/stores", new { chainId = chain, storeCode = "S" + sfx[..5], address = $"Via Sorella {sfx[..3]} 3", city = "Prova" });
        var kept = await MakeAsync(a, store, "Verified Shop", "Via Verificata 1", "2031-06-02", "EUR", "6.00");
        var orphan = await MakeAsync(a, sibling, "Negozio Sorella", "Via Sorella 3", "2031-06-03", "EUR", "8.00");
        Assert.Equal(new[] { orphan.Receipt, kept.Receipt }, Ids(await GetAsync(a, $"/api/v1/spending/receipts?{june}&chainId={chain}")));
        await ExecuteAsync("UPDATE catalog.stores SET status = 'Deprecated', is_verified = false WHERE id = @id", ("id", sibling));
        Assert.Equal(new[] { kept.Receipt }, Ids(await GetAsync(a, $"/api/v1/spending/receipts?{june}&chainId={chain}")));
        Assert.Equal(new[] { kept.Receipt }, await PageAllAsync(a, $"/api/v1/spending/receipts?{june}&chainId={chain}&limit=1"));
        Assert.Empty((await GetAsync(a, $"/api/v1/spending/receipts?{june}&storeId={sibling}")).GetProperty("items").EnumerateArray());
        var juneSummary = await GetAsync(a, "/api/v1/spending/summary?" + june);
        AssertGroupsAddUp(juneSummary);
        var juneChain = Assert.Single(Currency(juneSummary, "EUR").GetProperty("chains").EnumerateArray(), row => row.GetProperty("chainId").ValueKind != JsonValueKind.Null);
        Assert.Equal("6.00", juneChain.GetProperty("totals").GetProperty("declaredDue").GetString());
        var orphanRow = Assert.Single((await GetAsync(a, $"/api/v1/spending/receipts?{june}&printedGroup={Handle(PrintedMerchantKey.Of("Negozio Sorella", "Via Sorella 3")!)}")).GetProperty("items").EnumerateArray());
        Assert.Equal((orphan.Receipt, "PrintedUnverified"), (orphanRow.GetProperty("receiptId").GetGuid(), orphanRow.GetProperty("identity").GetString()));
    }

    // ---- A06: own prices regardless of consent and identity ------------------------------------------------------------

    [PostgresFact]
    public async Task Own_purchases_are_listed_without_consent_with_series_keys_promotion_kinds_and_no_price_for_unknown_quantities()
    {
        var owner = await factory.NewOwnerAsync();
        var other = await factory.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var curator = await LoginAsync(factory.CuratorMember);
        using var peer = await LoginAsync(other);
        var sfx = Suffix();
        var (_, store) = await ChainAndStoreAsync(curator, sfx);
        var product = await CreatedIdAsync(curator, "/api/v1/catalog/products", new { canonicalName = $"Acqua Sintetica {sfx}" });
        var large = await CreatedIdAsync(curator, $"/api/v1/catalog/products/{product}/formats",
            new { netQuantity = 1.5m, netUnit = "l", saleUnit = "pz", validFrom = "2026-01-01" });
        var small = await CreatedIdAsync(curator, $"/api/v1/catalog/products/{product}/formats",
            new { netQuantity = 0.5m, netUnit = "l", saleUnit = "pz", validFrom = "2026-01-01" });
        var merged = await CreatedIdAsync(curator, "/api/v1/catalog/products", new { canonicalName = $"Prodotto Fuso {sfx}" });
        const string period = "from=2031-06-01&to=2031-06-30";
        var sku = $"COCA COLA ZERO 1,5L {sfx}";

        // The same unresolved SKU at two prices and dates, at a store and at no store at all; resolved purchases in two formats,
        // one with an unknown quantity, and one of a product that a curator merge later takes out of the verified catalog.
        var early = await MakeAsync(a, null, "Bar Sintetico", null, "2031-06-03", "EUR", "1.69", new Line(sku, "1.69"));
        var late = await MakeAsync(a, store, "Verified Shop", null, "2031-06-17", "EUR", "1.89", new Line(sku, "1.89"));
        var resolved = await MakeAsync(a, store, "Verified Shop", null, "2031-06-10", "EUR", "0.89", new Line($"ACQUA {sfx}", "0.89", Product: product, Format: large));
        var smaller = await MakeAsync(a, store, "Verified Shop", null, "2031-06-11", "EUR", "0.50", new Line($"ACQUA PICCOLA {sfx}", "0.50", Product: product, Format: small));
        var noQuantity = await MakeAsync(a, store, "Verified Shop", null, "2031-06-12", "EUR", "1.20", new Line($"ACQUA SFUSA {sfx}", "1.20", Quantity: null, Product: product, Format: large));
        var lapsed = await MakeAsync(a, store, "Verified Shop", null, "2031-06-13", "EUR", "2.00", new Line($"FUSO {sfx}", "2.00", Product: merged));
        var survivor = await CreatedIdAsync(curator, "/api/v1/catalog/products", new { canonicalName = $"Superstite {sfx}" });
        var detail = await GetAsync(curator, $"/api/v1/catalog/products/{merged}");
        using (var merge = await SendAsync(curator, HttpMethod.Post, $"/api/v1/catalog/products/{merged}/merge",
                   new { intoProductId = survivor, expectedVersion = detail.GetProperty("version").GetInt64(), expectedIntoVersion = 1 }, Guid.NewGuid().ToString("N")))
            Assert.Equal(HttpStatusCode.OK, merge.StatusCode);

        var search = await GetAsync(a, $"/api/v1/prices/personal?{period}&q=coca");
        var items = search.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(new[] { "1.89", "1.69" }, items.Select(item => item.GetProperty("lineNet").GetString()).ToArray());
        Assert.Equal(new[] { late.Receipt, early.Receipt }, items.Select(item => item.GetProperty("receiptId").GetGuid()).ToArray());
        Assert.All(items, item =>
        {
            Assert.Equal(("Unresolved", "PrintedText", false, "IdentityUnresolved", "Regular"), (item.GetProperty("identity").GetString(),
                item.GetProperty("matchedOn").GetString(), item.GetProperty("comparable").GetBoolean(), item.GetProperty("comparableReason").GetString(),
                item.GetProperty("promotion").GetString()));
            Assert.Equal(JsonValueKind.Null, item.GetProperty("productId").ValueKind);
            Assert.Equal(sku, item.GetProperty("printedDescription").GetString());
            // A price of an unresolved line belongs to no series: it is never compared.
            Assert.All(item.GetProperty("prices").EnumerateArray(), price => Assert.Equal(JsonValueKind.Null, price.GetProperty("seriesKey").ValueKind));
        });
        Assert.Equal(store, items[0].GetProperty("storeId").GetGuid());
        Assert.Equal(JsonValueKind.Null, items[1].GetProperty("storeId").ValueKind);
        Assert.Equal(early.Revision, items[1].GetProperty("revisionId").GetGuid());

        // Verified identity: two formats are two pack series but one volume series; text matches the verified name.
        var verified = (await GetAsync(a, $"/api/v1/prices/personal?{period}&identity=Verified")).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(new[] { noQuantity.Receipt, smaller.Receipt, resolved.Receipt }, verified.Select(item => item.GetProperty("receiptId").GetGuid()).ToArray());
        JsonElement Price(JsonElement item, string basis) => Assert.Single(item.GetProperty("prices").EnumerateArray(), price => price.GetProperty("basis").GetString() == basis);
        var (largeItem, smallItem) = (verified[2], verified[1]);
        Assert.All(new[] { largeItem, smallItem }, item =>
        {
            Assert.Equal(("Verified", true, product), (item.GetProperty("identity").GetString(), item.GetProperty("comparable").GetBoolean(), item.GetProperty("productId").GetGuid()));
            Assert.Equal(JsonValueKind.Null, item.GetProperty("comparableReason").ValueKind);
            Assert.Equal(("Pack", "pack"), (Price(item, "Pack").GetProperty("seriesBasis").GetString(), Price(item, "Pack").GetProperty("unit").GetString()));
            Assert.Equal(("Volume", "l"), (Price(item, "Volume").GetProperty("seriesBasis").GetString(), Price(item, "Volume").GetProperty("unit").GetString()));
            Assert.StartsWith("ps1:", Price(item, "Volume").GetProperty("seriesKey").GetString());
        });
        Assert.NotEqual(Price(largeItem, "Pack").GetProperty("seriesKey").GetString(), Price(smallItem, "Pack").GetProperty("seriesKey").GetString());
        Assert.Equal(Price(largeItem, "Volume").GetProperty("seriesKey").GetString(), Price(smallItem, "Volume").GetProperty("seriesKey").GetString());
        // R3-H1: an unknown quantity derives no unit or normalized price; the realized line net stays visible.
        var unknownQuantity = verified[0];
        Assert.Equal(("Verified", false, "QuantityUnknown", "1.20", "Unknown"), (unknownQuantity.GetProperty("identity").GetString(),
            unknownQuantity.GetProperty("comparable").GetBoolean(), unknownQuantity.GetProperty("comparableReason").GetString(),
            unknownQuantity.GetProperty("lineNet").GetString(), unknownQuantity.GetProperty("quantityOrigin").GetString()));
        Assert.Empty(unknownQuantity.GetProperty("prices").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, unknownQuantity.GetProperty("saleQuantity").ValueKind);
        Assert.Equal("ProductName", Assert.Single((await GetAsync(a, $"/api/v1/prices/personal?{period}&q=acqua%20sintetica&formatId={small}")).GetProperty("items").EnumerateArray())
            .GetProperty("matchedOn").GetString());

        // Filters: productId and formatId select verified products only (the merged product is no longer one); basis; store.
        Assert.Equal(3, (await GetAsync(a, $"/api/v1/prices/personal?{period}&productId={product}")).GetProperty("items").GetArrayLength());
        Assert.Empty((await GetAsync(a, $"/api/v1/prices/personal?{period}&productId={merged}")).GetProperty("items").EnumerateArray());
        Assert.Equal("Unresolved", Assert.Single((await GetAsync(a, $"/api/v1/prices/personal?{period}&q=fuso")).GetProperty("items").EnumerateArray())
            .GetProperty("identity").GetString());
        Assert.Equal(new[] { smaller.Receipt }, Ids(await GetAsync(a, $"/api/v1/prices/personal?{period}&formatId={small}")));
        var volume = await GetAsync(a, $"/api/v1/prices/personal?{period}&basis=Volume");
        Assert.Equal(new[] { smaller.Receipt, resolved.Receipt }, Ids(volume));
        Assert.All(volume.GetProperty("items").EnumerateArray(), item => Assert.Equal("Volume", Assert.Single(item.GetProperty("prices").EnumerateArray()).GetProperty("basis").GetString()));
        Assert.Empty((await GetAsync(a, $"/api/v1/prices/personal?{period}&basis=NetMass")).GetProperty("items").EnumerateArray());
        Assert.Equal(3, (await GetAsync(a, $"/api/v1/prices/personal?{period}&identity=Unresolved")).GetProperty("items").GetArrayLength());
        Assert.Equal(5, (await GetAsync(a, $"/api/v1/prices/personal?{period}&storeId={store}")).GetProperty("items").GetArrayLength());
        Assert.Equal(0, (await GetAsync(a, $"/api/v1/prices/personal?{period}&q=nothing-like-this-{sfx}")).GetProperty("items").GetArrayLength());
        Assert.Equal(6, (await GetAsync(a, $"/api/v1/prices/personal?{period}&promo=no")).GetProperty("items").GetArrayLength());
        Assert.Empty((await GetAsync(a, $"/api/v1/prices/personal?{period}&promo=yes")).GetProperty("items").EnumerateArray());

        // Promotion kinds, read by the same builder as the market projection: a general discount on the line or included in its
        // base, a personal coupon, a discount of unknown attribution, and a document discount that cannot be attributed to a line.
        await DiscountAsync(owner, late, DiscountAttribution.General);
        await DiscountAsync(owner, resolved, DiscountAttribution.General, includedInBase: true);
        await DiscountAsync(owner, smaller, DiscountAttribution.Personal);
        await DiscountAsync(owner, noQuantity, DiscountAttribution.Unknown);
        await DiscountAsync(owner, early, DiscountAttribution.General, onLine: false);
        var promoted = (await GetAsync(a, $"/api/v1/prices/personal?{period}&promo=yes")).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(new[] { (late.Receipt, "GeneralPromotion"), (smaller.Receipt, "Personal"), (resolved.Receipt, "GeneralPromotion") },
            promoted.Select(item => (item.GetProperty("receiptId").GetGuid(), item.GetProperty("promotion").GetString()!)).ToArray());
        var unattributed = await PageAllAsync(a, $"/api/v1/prices/personal?{period}&promo=unknown&limit=1");
        Assert.Equal(new[] { noQuantity.Receipt, early.Receipt }, unattributed);
        Assert.Equal(new[] { lapsed.Receipt }, Ids(await GetAsync(a, $"/api/v1/prices/personal?{period}&promo=no")));
        Assert.Equal("Unknown", Assert.Single((await GetAsync(a, $"/api/v1/prices/personal?{period}&q=coca&promo=unknown")).GetProperty("items").EnumerateArray())
            .GetProperty("promotion").GetString());

        // Consent was never needed, and nothing was shared: the market is empty and the peer sees none of these lines.
        Assert.False((await GetAsync(a, "/api/v1/contributions/price-sources")).GetProperty("summary").GetProperty("sharingEnabled").GetBoolean());
        Assert.Equal(0, (await GetAsync(peer, $"/api/v1/market/prices?productId={product}")).GetProperty("observationCount").GetInt32());
        Assert.Empty((await GetAsync(peer, $"/api/v1/prices/personal?{period}&q=coca")).GetProperty("items").EnumerateArray());
        Assert.Empty((await GetAsync(peer, $"/api/v1/prices/personal?{period}")).GetProperty("items").EnumerateArray());
        foreach (var bad in new[] { "identity=Maybe", "promo=maybe", "basis=Nope", "basis=1", "formatId=" + Guid.Empty, "q=" + new string('x', 121),
                     "currency=EURO", "limit=0", "limit=101", "from=2031-07-01&to=2031-06-01", "cursor=not-a-cursor" })
        {
            using var response = await a.Http.GetAsync($"/api/v1/prices/personal?{bad}");
            Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{bad} -> {(int)response.StatusCode}");
        }
    }

    // ---- R7-L5: the SQL promotion predicate agrees with DiscountFacts ------------------------------------------------------

    [PostgresFact]
    public async Task The_promotion_filter_selects_exactly_the_lines_whose_shown_promotion_matches_for_every_discount_shape()
    {
        var owner = await factory.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        const string period = "from=2031-08-01&to=2031-08-31";
        // Every discount shape a published revision can hold on a one-line receipt, with the promotion DiscountFacts gives it.
        var shapes = new (DiscountAttribution? Attribution, bool OnLine, bool InBase, string Expected)[]
        {
            (null, true, false, "Regular"),
            (DiscountAttribution.General, true, false, "GeneralPromotion"),
            (DiscountAttribution.Personal, true, false, "Personal"),
            (DiscountAttribution.Unknown, true, false, "Unknown"),
            (DiscountAttribution.General, true, true, "GeneralPromotion"),
            (DiscountAttribution.Personal, true, true, "Personal"),
            (DiscountAttribution.General, false, false, "Unknown"),
            (DiscountAttribution.Unknown, false, false, "Unknown"),
            // A personal discount on the document is the customer's own: it never makes the other lines promotional.
            (DiscountAttribution.Personal, false, false, "Regular")
        };
        var expected = new Dictionary<Guid, string?>();
        for (var index = 0; index < shapes.Length; index++)
        {
            var shape = shapes[index];
            var made = await MakeAsync(a, null, "Negozio Promo", "Via Promo 1", $"2031-08-{index + 1:00}", "EUR", "2.00");
            if (shape.Attribution is { } attribution) await DiscountAsync(owner, made, attribution, shape.OnLine, shape.InBase);
            expected[made.Receipt] = shape.Expected;
        }

        // Unfiltered, the promotion shown is always the shared builder's (DiscountFacts), whatever the SQL predicate says.
        var shown = (await GetAsync(a, $"/api/v1/prices/personal?{period}&limit=100")).GetProperty("items").EnumerateArray()
            .ToDictionary(row => row.GetProperty("receiptId").GetGuid(), row => row.GetProperty("promotion").GetString());
        Assert.Equal(expected.OrderBy(entry => entry.Key).ToArray(), shown.OrderBy(entry => entry.Key).ToArray());
        // Each filter (narrowed in SQL first) returns exactly the lines whose shown promotion belongs to it: nothing lost, nothing extra.
        foreach (var (filter, kinds) in new[] { ("no", new[] { "Regular" }), ("yes", new[] { "GeneralPromotion", "Personal" }), ("unknown", new[] { "Unknown" }) })
            Assert.Equal(shown.Where(entry => kinds.Contains(entry.Value)).Select(entry => entry.Key).Order().ToArray(),
                Ids(await GetAsync(a, $"/api/v1/prices/personal?{period}&promo={filter}&limit=100")).Order().ToArray());
    }

    // ---- R8-L5: a filter decided in code reads at most the scan budget per request -----------------------------------------

    [PostgresFact]
    public async Task A_filter_decided_in_code_reads_at_most_the_scan_budget_and_resumes_where_the_scan_stopped()
    {
        var owner = await factory.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var curator = await LoginAsync(factory.CuratorMember);
        var sfx = Suffix();
        var (product, format) = await ProductAsync(curator, $"Pelati Budget {sfx}");
        // The oldest line has a mass price; 2,250 newer lines have none (no format), so basis=NetMass can only drop them in code.
        var priced = await MakeAsync(a, null, "Negozio Budget", "Via Budget 1", "2031-09-01", "EUR", "1.20", new Line($"Pelati Budget {sfx}", "1.20", "1", product, format));
        for (var day = 10; day < 15; day++) await ManyLinesAsync(a, $"2031-09-{day}", 450);

        const string url = "/api/v1/prices/personal?from=2031-09-01&to=2031-09-30&basis=NetMass&limit=5";
        var first = await GetAsync(a, url);
        // 2,000 rows read and none kept: the page is empty but not the end, and continues where the scan stopped.
        Assert.Empty(first.GetProperty("items").EnumerateArray());
        var cursor = first.GetProperty("nextCursor").GetString();
        Assert.NotNull(cursor);
        var second = await GetAsync(a, $"{url}&cursor={Uri.EscapeDataString(cursor)}");
        Assert.Equal(priced.Receipt, Assert.Single(second.GetProperty("items").EnumerateArray()).GetProperty("receiptId").GetGuid());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("nextCursor").ValueKind);
        // A filter decided in SQL is exact and not budgeted: full pages, the last line reached by the keyset.
        var regular = await GetAsync(a, "/api/v1/prices/personal?from=2031-09-01&to=2031-09-30&promo=no&limit=100");
        Assert.Equal(100, regular.GetProperty("items").GetArrayLength());
        Assert.NotNull(regular.GetProperty("nextCursor").GetString());
    }

    // ---- A07: consent, diagnostics and re-evaluation -----------------------------------------------------------------------

    [PostgresFact]
    public async Task Sources_explain_why_nothing_is_shared_with_contextual_actions_and_a_reevaluation_recovers_them_without_consent_or_duplicates()
    {
        var owner = await factory.NewOwnerAsync();
        var other = await factory.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var curator = await LoginAsync(factory.CuratorMember);
        using var peer = await LoginAsync(other);
        var sfx = Suffix();
        var (_, store) = await ChainAndStoreAsync(curator, sfx);
        var (product, format) = await ProductAsync(curator, $"Pelati Diagnostici {sfx}");

        // R1: nothing known. R2: all known (only consent missing). R3: store known, quantity missing. R4: product known, store missing.
        var unknown = await MakeAsync(a, null, "Bar Diagnostico", null, "2031-07-01", "EUR", "3.00", new Line($"VOCE IGNOTA {sfx}", "3.00"));
        var ready = await MakeAsync(a, store, "Verified Shop", null, "2031-07-02", "EUR", "3.00", new Line($"PELATI {sfx}", "3.00", Product: product, Format: format));
        var noQuantity = await MakeAsync(a, store, "Verified Shop", null, "2031-07-03", "EUR", "3.00", new Line($"PELATI {sfx}", "3.00", Quantity: null, Product: product, Format: format));
        var noStore = await MakeAsync(a, null, "Verified Shop", "Via Senza Negozio 9", "2031-07-04", "EUR", "3.50", new Line($"PELATI {sfx}", "3.50", Product: product, Format: format));
        var receipts = new[] { unknown, ready, noQuantity, noStore }.Select(item => item.Receipt).ToArray();
        var newestFirst = new[] { noStore, noQuantity, ready, unknown }.Select(item => item.Receipt).ToArray();

        var diagnostics = await GetAsync(a, "/api/v1/contributions/price-sources?limit=200");
        JsonElement Source(Made made) => diagnostics.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("receiptId").GetGuid() == made.Receipt);
        Assert.Equal(newestFirst, diagnostics.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("receiptId").GetGuid()));
        Assert.False(diagnostics.GetProperty("summary").GetProperty("sharingEnabled").GetBoolean());
        Assert.Equal(4, diagnostics.GetProperty("summary").GetProperty("total").GetInt32());
        AssertSource(Source(unknown), "PendingIdentity", "VerifiedIdentityRequired", "ProposeOrLinkProduct", ["ProposeOrLinkProduct", "AssociateStore"], $"VOCE IGNOTA {sfx}", "2031-07-01");
        AssertSource(Source(ready), "PendingAuthorization", "PriceOptInRequired", "EnableSharing", ["EnableSharing"], $"PELATI {sfx}", "2031-07-02");
        AssertSource(Source(noQuantity), "PendingReview", "QuantityUncertain", "CorrectQuantity", ["CorrectQuantity"], $"PELATI {sfx}", "2031-07-03");
        AssertSource(Source(noStore), "PendingIdentity", "VerifiedIdentityRequired", "AssociateStore", ["AssociateStore"], $"PELATI {sfx}", "2031-07-04");
        Assert.Equal(product, Source(ready).GetProperty("productId").GetGuid());
        Assert.Equal((true, true), (Source(unknown).GetProperty("missingProduct").GetBoolean(), Source(unknown).GetProperty("missingStore").GetBoolean()));

        // Keyset pages (receipt day, source id): every source once; the summary comes with the first page only.
        var seen = new List<Guid>();
        string? cursor = null;
        do
        {
            var page = await GetAsync(a, "/api/v1/contributions/price-sources?limit=1" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)));
            Assert.Equal(cursor is null ? JsonValueKind.Object : JsonValueKind.Null, page.GetProperty("summary").ValueKind);
            seen.AddRange(page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("receiptId").GetGuid()));
            cursor = page.GetProperty("nextCursor").GetString();
        } while (cursor is not null);
        Assert.Equal(newestFirst, seen);

        // Filters by receipt, status and reason; the summary is scoped like the list.
        var byReceipt = await GetAsync(a, $"/api/v1/contributions/price-sources?receiptId={noQuantity.Receipt}");
        Assert.Equal("QuantityUncertain", Assert.Single(byReceipt.GetProperty("items").EnumerateArray()).GetProperty("reason").GetString());
        Assert.Equal(1, byReceipt.GetProperty("summary").GetProperty("total").GetInt32());
        var byReason = await GetAsync(a, "/api/v1/contributions/price-sources?reason=VerifiedIdentityRequired&status=PendingIdentity&current=true");
        Assert.Equal(new[] { noStore.Receipt, unknown.Receipt }, Ids(byReason));
        var summary = diagnostics.GetProperty("summary");
        Assert.Contains(summary.GetProperty("byReason").EnumerateArray(), row => row.GetProperty("reason").GetString() == "PriceOptInRequired" &&
            row.GetProperty("suggestedAction").GetString() == "EnableSharing" && row.GetProperty("count").GetInt32() == 1);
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
        using (var probe = await SendAsync(peer, HttpMethod.Post, Reevaluate, new { receiptIds = new[] { ready.Receipt } }, Guid.NewGuid().ToString("N")))
            Assert.Equal(HttpStatusCode.NotFound, probe.StatusCode);
        using (var anonymous = factory.CreateBrowser())
        using (var unauthenticated = await anonymous.PostAsJsonAsync(Reevaluate, new { }))
            Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        foreach (var bad in new object[] { new { receiptIds = Array.Empty<Guid>() }, new { receiptIds = new[] { Guid.Empty } },
                     new { receiptIds = Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()).ToArray() } })
        {
            using var response = await SendAsync(a, HttpMethod.Post, Reevaluate, bad);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        }

        // R4-3: the body is bounded before it is parsed (declared length or streamed), and a malformed body is a 400.
        var oversized = "{\"receiptIds\":[" + string.Join(",", Enumerable.Range(0, 450).Select(_ => $"\"{Guid.NewGuid()}\"")) + "]}";
        Assert.True(Encoding.UTF8.GetByteCount(oversized) > 16 * 1024);
        await AssertRawAsync(a, new StringContent(oversized, Encoding.UTF8, "application/json"), HttpStatusCode.RequestEntityTooLarge, "payload_too_large");
        await AssertRawAsync(a, new UnsizedContent(Encoding.UTF8.GetBytes(oversized)), HttpStatusCode.RequestEntityTooLarge, "payload_too_large");
        await AssertRawAsync(a, new StringContent("{\"receiptIds\":", Encoding.UTF8, "application/json"), HttpStatusCode.BadRequest, "invalid_body");
        await AssertRawAsync(a, new StringContent("null", Encoding.UTF8, "application/json"), HttpStatusCode.BadRequest, "invalid_body");
        // Another media type is refused by routing (the endpoint accepts application/json only) before any byte is read.
        await AssertRawAsync(a, new StringContent("{}", Encoding.UTF8, "text/plain"), HttpStatusCode.UnsupportedMediaType, null);

        // Re-evaluating without consent changes nothing and never enables sharing; evaluated is the projection's own count.
        var key = Guid.NewGuid().ToString("N");
        var none = await ReevaluateAsync(a, new { receiptIds = receipts }, key);
        Assert.Equal((0, 4), (none.GetProperty("changed").GetInt32(), none.GetProperty("evaluated").GetInt32()));
        Assert.Equal(4, none.GetProperty("summary").GetProperty("total").GetInt32());
        using (var replay = await SendAsync(a, HttpMethod.Post, Reevaluate, new { receiptIds = receipts }, key))
            Assert.Equal("true", replay.Headers.GetValues("Idempotent-Replayed").Single());
        var one = await ReevaluateAsync(a, new { receiptIds = new[] { ready.Receipt } });
        Assert.Equal((1, 1), (one.GetProperty("evaluated").GetInt32(), one.GetProperty("summary").GetProperty("total").GetInt32()));
        Assert.False((await ReevaluateAsync(a, new { })).GetProperty("summary").GetProperty("sharingEnabled").GetBoolean());
        Assert.Equal(0, (await GetAsync(peer, $"/api/v1/market/prices?productId={product}")).GetProperty("observationCount").GetInt32());
        Assert.Empty(await ObservationsAsync(product));

        // Opt-in publishes only what is eligible: R2 now, never R1, R3 or R4.
        await DecideAsync(a, "Price", true);
        Assert.Equal(1, (await GetAsync(peer, $"/api/v1/market/prices?productId={product}")).GetProperty("observationCount").GetInt32());
        var shared = Assert.Single((await GetAsync(a, $"/api/v1/contributions/price-sources?receiptId={ready.Receipt}")).GetProperty("items").EnumerateArray());
        Assert.Equal("Published", shared.GetProperty("status").GetString());
        Assert.Equal("PendingIdentity", Assert.Single((await GetAsync(a, $"/api/v1/contributions/price-sources?receiptId={noStore.Receipt}")).GetProperty("items").EnumerateArray()).GetProperty("status").GetString());

        // R3-M4: a source stuck on the opt-in (missed trigger) while consent is active now says Reevaluate, and the owner's re-evaluation recovers it.
        var observations = (await ObservationsAsync(product)).Select(row => row.Id).Order().ToArray();
        await ExecuteAsync("UPDATE personal.price_observation_sources SET status = 'PendingAuthorization', reason = 'PriceOptInRequired' WHERE id = @id",
            ("id", shared.GetProperty("id").GetGuid()));
        var stuck = Assert.Single((await GetAsync(a, $"/api/v1/contributions/price-sources?receiptId={ready.Receipt}")).GetProperty("items").EnumerateArray());
        Assert.Equal("Reevaluate", stuck.GetProperty("suggestedAction").GetString());
        Assert.Equal(new[] { "Reevaluate" }, stuck.GetProperty("suggestedActions").EnumerateArray().Select(row => row.GetString()!).ToArray());
        Assert.Contains((await GetAsync(a, "/api/v1/contributions/price-sources")).GetProperty("summary").GetProperty("byReason").EnumerateArray(),
            row => row.GetProperty("reason").GetString() == "PriceOptInRequired" && row.GetProperty("suggestedAction").GetString() == "Reevaluate");
        Assert.Equal(1, (await ReevaluateAsync(a, new { receiptIds = new[] { ready.Receipt } })).GetProperty("changed").GetInt32());
        Assert.Equal("Published", Assert.Single((await GetAsync(a, $"/api/v1/contributions/price-sources?receiptId={ready.Receipt}")).GetProperty("items").EnumerateArray()).GetProperty("status").GetString());
        Assert.Equal(observations, (await ObservationsAsync(product)).Select(row => row.Id).Order().ToArray());

        // Identity correction: the store association (B1) re-evaluates the sources of R4 and publishes them.
        var body = new { storeId = store, selections = new[] { new { receiptId = noStore.Receipt, expectedRevisionId = noStore.Revision } } };
        using (var relinked = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/store-relink", body, Guid.NewGuid().ToString("N")))
            Assert.Equal(HttpStatusCode.OK, relinked.StatusCode);
        Assert.Equal(2, (await GetAsync(peer, $"/api/v1/market/prices?productId={product}")).GetProperty("observationCount").GetInt32());
        var live = Assert.Single((await GetAsync(a, $"/api/v1/contributions/price-sources?receiptId={noStore.Receipt}&current=true")).GetProperty("items").EnumerateArray());
        Assert.Equal(("Published", "Eligible"), (live.GetProperty("status").GetString(), live.GetProperty("reason").GetString()));

        // A source stuck on an identity that is now complete and verified says Reevaluate too, and is recovered once, on the same observation.
        observations = (await ObservationsAsync(product)).Select(row => row.Id).Order().ToArray();
        await ExecuteAsync("UPDATE personal.price_observation_sources SET status = 'PendingIdentity', reason = 'VerifiedIdentityRequired' WHERE id = @id",
            ("id", live.GetProperty("id").GetGuid()));
        Assert.Equal("Reevaluate", Assert.Single((await GetAsync(a, $"/api/v1/contributions/price-sources?receiptId={noStore.Receipt}&current=true")).GetProperty("items").EnumerateArray())
            .GetProperty("suggestedAction").GetString());
        Assert.Equal(1, (await ReevaluateAsync(a, new { receiptIds = new[] { noStore.Receipt } })).GetProperty("changed").GetInt32());
        Assert.Equal(0, (await ReevaluateAsync(a, new { receiptIds = new[] { noStore.Receipt } })).GetProperty("changed").GetInt32());
        Assert.Equal("Published", Assert.Single((await GetAsync(a, $"/api/v1/contributions/price-sources?receiptId={noStore.Receipt}&current=true")).GetProperty("items").EnumerateArray()).GetProperty("status").GetString());
        Assert.Equal(observations, (await ObservationsAsync(product)).Select(row => row.Id).Order().ToArray());
        Assert.Equal(2, (await GetAsync(peer, $"/api/v1/market/prices?productId={product}")).GetProperty("observationCount").GetInt32());
        await MarketPriceTests.AssertPriceInvariantsAsync(factory);

        // Revocation withdraws what was shared while the personal prices stay.
        await DecideAsync(a, "Price", false);
        Assert.Equal(0, (await GetAsync(peer, $"/api/v1/market/prices?productId={product}")).GetProperty("observationCount").GetInt32());
        Assert.Equal(3, (await GetAsync(a, "/api/v1/prices/personal?from=2031-07-01&to=2031-07-31&identity=Verified")).GetProperty("items").GetArrayLength());
        Assert.Equal("PendingAuthorization", Assert.Single((await GetAsync(a, $"/api/v1/contributions/price-sources?receiptId={ready.Receipt}&current=true")).GetProperty("items").EnumerateArray()).GetProperty("status").GetString());
        await MarketPriceTests.AssertPriceInvariantsAsync(factory);
    }

    // ---- B3 residual R7-L1 / N3: a verified store of a suspended chain is not a verified store anywhere ------------------

    [PostgresFact]
    public async Task A_verified_store_of_a_suspended_chain_is_unverified_for_spending_price_diagnostics_and_market_reads()
    {
        var owner = await factory.NewOwnerAsync();
        var other = await factory.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var curator = await LoginAsync(factory.CuratorMember);
        using var peer = await LoginAsync(other);
        var sfx = Suffix();
        var (chain, store) = await ChainAndStoreAsync(curator, sfx);
        var (product, format) = await ProductAsync(curator, $"Pelati Catena Ferma {sfx}");
        await DecideAsync(a, "Price", true);
        const string period = "from=2031-09-01&to=2031-09-30";
        var made = await MakeAsync(a, store, "Negozio Catena Ferma", "Via Ferma 5", "2031-09-02", "EUR", "3.00",
            new Line($"PELATI {sfx}", "3.00", Product: product, Format: format));
        var handle = PrintedMerchantKey.Handle(owner.WorkspaceId!.Value, PrintedMerchantKey.Of("Negozio Catena Ferma", "Via Ferma 5"))!;
        JsonElement EurChains(JsonElement summary) => Currency(summary, "EUR").GetProperty("chains");
        async Task<JsonElement> SourceAsync() => Assert.Single((await GetAsync(a, $"/api/v1/contributions/price-sources?receiptId={made.Receipt}&current=true"))
            .GetProperty("items").EnumerateArray());
        async Task<int> MarketCountAsync() => (await GetAsync(peer, $"/api/v1/market/prices?productId={product}")).GetProperty("observationCount").GetInt32();

        // Before: a verified store of a verified chain, a published price that the market shows.
        var before = await GetAsync(a, "/api/v1/spending/summary?" + period);
        var verifiedChain = Assert.Single(EurChains(before).EnumerateArray());
        Assert.Equal((chain, "Verified"), (verifiedChain.GetProperty("chainId").GetGuid(), verifiedChain.GetProperty("identity").GetString()));
        Assert.Equal(new[] { made.Receipt }, Ids(await GetAsync(a, $"/api/v1/spending/receipts?{period}&chainId={chain}")));
        var source = await SourceAsync();
        Assert.Equal("Published", source.GetProperty("status").GetString());
        Assert.Equal(1, await MarketCountAsync());

        // The chain is suspended; the store record itself stays Verified.
        await ExecuteAsync("UPDATE catalog.retail_chains SET status = 'Conflicting' WHERE id = @id", ("id", chain));

        // Spending: the receipt falls back to its printed merchant group and leaves the chain and store drill-downs.
        var during = await GetAsync(a, "/api/v1/spending/summary?" + period);
        AssertGroupsAddUp(during);
        var bucket = Assert.Single(EurChains(during).EnumerateArray());
        Assert.Equal((JsonValueKind.Null, "Unverified"), (bucket.GetProperty("chainId").ValueKind, bucket.GetProperty("identity").GetString()));
        var group = Assert.Single(bucket.GetProperty("stores").EnumerateArray());
        Assert.Equal(("PrintedUnverified", handle, JsonValueKind.Null), (group.GetProperty("identity").GetString(), group.GetProperty("printedKey").GetString(),
            group.GetProperty("storeId").ValueKind));
        Assert.Equal(Currency(before, "EUR").GetProperty("totals").GetRawText(), Currency(during, "EUR").GetProperty("totals").GetRawText());
        Assert.Empty(Ids(await GetAsync(a, $"/api/v1/spending/receipts?{period}&chainId={chain}")));
        Assert.Empty(Ids(await GetAsync(a, $"/api/v1/spending/receipts?{period}&storeId={store}")));
        var row = Assert.Single((await GetAsync(a, $"/api/v1/spending/receipts?{period}&printedGroup={Uri.EscapeDataString(handle)}")).GetProperty("items").EnumerateArray());
        Assert.Equal((made.Receipt, "PrintedUnverified", store), (row.GetProperty("receiptId").GetGuid(), row.GetProperty("identity").GetString(), row.GetProperty("storeId").GetGuid()));
        Assert.Equal(new[] { made.Receipt }, Ids(await GetAsync(a, $"/api/v1/spending/receipts?{period}&unknownStore=true")));

        // Market (N3): the still-active observation of that store is not read while its chain is suspended.
        Assert.Equal(0, await MarketCountAsync());

        // Diagnostics: a source waiting on identity, with product and store present, waits for the curator (nothing to re-evaluate).
        await ExecuteAsync("UPDATE personal.price_observation_sources SET status = 'PendingIdentity', reason = 'VerifiedIdentityRequired' WHERE id = @id",
            ("id", source.GetProperty("id").GetGuid()));
        var waiting = await SourceAsync();
        Assert.Equal(("WaitForCuratorReview", false, false), (waiting.GetProperty("suggestedAction").GetString(),
            waiting.GetProperty("missingProduct").GetBoolean(), waiting.GetProperty("missingStore").GetBoolean()));
        Assert.Contains((await GetAsync(a, $"/api/v1/contributions/price-sources?receiptId={made.Receipt}")).GetProperty("summary").GetProperty("byReason").EnumerateArray(),
            reason => reason.GetProperty("reason").GetString() == "VerifiedIdentityRequired" && reason.GetProperty("suggestedAction").GetString() == "WaitForCuratorReview");

        // Reinstated: the source can be re-evaluated, is published again on the same observation, and every read is back.
        await ExecuteAsync("UPDATE catalog.retail_chains SET status = 'Verified' WHERE id = @id", ("id", chain));
        Assert.Equal("Reevaluate", (await SourceAsync()).GetProperty("suggestedAction").GetString());
        var observations = (await ObservationsAsync(product)).Select(item => item.Id).Order().ToArray();
        Assert.Equal(1, (await ReevaluateAsync(a, new { receiptIds = new[] { made.Receipt } })).GetProperty("changed").GetInt32());
        Assert.Equal("Published", (await SourceAsync()).GetProperty("status").GetString());
        Assert.Equal(observations, (await ObservationsAsync(product)).Select(item => item.Id).Order().ToArray());
        Assert.Equal(1, await MarketCountAsync());
        Assert.Equal(new[] { made.Receipt }, Ids(await GetAsync(a, $"/api/v1/spending/receipts?{period}&chainId={chain}")));
        await MarketPriceTests.AssertPriceInvariantsAsync(factory);
    }

    [PostgresFact]
    public async Task Reevaluation_racing_a_revocation_never_leaves_a_shared_price_without_consent()
    {
        var owner = await factory.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var curator = await LoginAsync(factory.CuratorMember);
        var sfx = Suffix();
        var (_, store) = await ChainAndStoreAsync(curator, sfx);
        var (product, format) = await ProductAsync(curator, $"Pelati Concorrenti {sfx}");
        await DecideAsync(a, "Price", true);
        for (var day = 1; day <= 3; day++)
            await MakeAsync(a, store, "Verified Shop", null, $"2031-08-0{day}", "EUR", "3.00", new Line($"PELATI {sfx}", "3.00", Product: product, Format: format));
        Assert.Equal(3, await PublishedSourcesAsync(owner));

        for (var round = 0; round < 5; round++)
        {
            await DecideAsync(a, "Price", true);
            var reevaluate = SendAsync(a, HttpMethod.Post, Reevaluate, new { }, Guid.NewGuid().ToString("N"));
            var revoke = SendAsync(a, HttpMethod.Put, "/api/v1/contributions/Price", new { authorized = false }, Guid.NewGuid().ToString("N"));
            await Task.WhenAll(reevaluate, revoke);
            using var reevaluated = await reevaluate;
            using var revoked = await revoke;
            Assert.True(reevaluated.StatusCode == HttpStatusCode.OK, await reevaluated.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
            // Whatever the order, the revocation wins: nothing of this workspace stays shared.
            Assert.Equal(0, await PublishedSourcesAsync(owner));
            Assert.DoesNotContain(await ObservationsAsync(product), row => row.IsActive);
            await MarketPriceTests.AssertPriceInvariantsAsync(factory);
        }
    }

    [PostgresFact]
    public async Task Reevaluation_is_rate_limited_per_user()
    {
        var owner = await factory.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        for (var call = 0; call < 20; call++)
        {
            using var response = await SendAsync(a, HttpMethod.Post, Reevaluate, new { receiptIds = Array.Empty<Guid>() });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        }
        using (var limited = await SendAsync(a, HttpMethod.Post, Reevaluate, new { }))
            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        // Another user keeps its own budget.
        using var b = await LoginAsync(await factory.NewOwnerAsync());
        Assert.Equal(0, (await ReevaluateAsync(b, new { })).GetProperty("evaluated").GetInt32());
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

    private static Guid[] Ids(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("receiptId").GetGuid()).ToArray();

    /// <summary>Follows nextCursor to the end and returns the receipt ids in order (each page must be non-empty while a cursor is given).</summary>
    private static async Task<Guid[]> PageAllAsync(Client client, string url)
    {
        var ids = new List<Guid>();
        string? cursor = null;
        for (var page = 0; page < 50; page++)
        {
            var body = await GetAsync(client, url + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)));
            var items = Ids(body);
            Assert.NotEmpty(items);
            ids.AddRange(items);
            cursor = body.GetProperty("nextCursor").GetString();
            if (cursor is null) return ids.ToArray();
        }
        throw new InvalidOperationException("Paging did not end.");
    }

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

    /// <summary>A confirmed manual receipt of many unresolved one-cent product lines (no format, so no mass price).</summary>
    private static async Task ManyLinesAsync(Client client, string day, int count)
    {
        var body = new
        {
            header = new { merchantName = "Negozio Budget", merchantAddress = "Via Budget 1", purchaseDate = day, currency = "EUR",
                receiptNumber = Guid.NewGuid().ToString("N"), declaredTotal = (count * 0.01m).ToString("0.00", CultureInfo.InvariantCulture) },
            lines = Enumerable.Range(1, count).Select(index => new
            {
                description = $"Voce budget {index}", kind = "Product", quantity = "1", saleUnit = "piece", unitPrice = "0.01", lineAmount = "0.01"
            }).ToArray()
        };
        using var response = await SendAsync(client, HttpMethod.Post, "/api/v1/receipts", body, Guid.NewGuid().ToString("N"));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var created = await BodyAsync(response);
        var receipt = created.GetProperty("receiptId").GetGuid();
        var draft = created.GetProperty("draftId").GetGuid();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/receipts/{receipt}/drafts/{draft}/confirm") { Content = JsonContent.Create(new { }) };
        request.Headers.Add("X-CSRF-TOKEN", client.Token);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        request.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        using var confirmed = await client.Http.SendAsync(request);
        Assert.True(confirmed.StatusCode == HttpStatusCode.Created, await confirmed.Content.ReadAsStringAsync());
    }

    /// <summary>A published receipt in a currency the confirmation flow does not accept yet (rows written directly, like the spending summary tests do).</summary>
    private async Task<Made> PublishDirectAsync(IdentityDatabase.TestAccount account, string currency, decimal total, DateOnly day, string merchant, string address)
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
        return new Made(receipt.Id, revision.Id);
    }

    /// <summary>
    /// Fixture only: adds a discount to the published revision of a one-line receipt (on the line, included in the line's base, or
    /// on the document), as an extraction with discount evidence would have published it.
    /// </summary>
    private async Task DiscountAsync(IdentityDatabase.TestAccount owner, Made made, DiscountAttribution attribution, bool onLine = true, bool includedInBase = false)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(owner.WorkspaceId!.Value);
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var line = await db.ReceiptLineVersions.AsNoTracking().SingleAsync(row => row.SnapshotId == made.Revision && row.IsPublished);
        Guid? parent = includedInBase
            ? (await db.EconomicComponents.AsNoTracking().SingleAsync(row => row.SnapshotId == made.Revision && row.IsPublished &&
                row.Kind == EconomicComponentKind.Base && row.LineVersionId == line.Id)).Id
            : null;
        var fragment = new RawPrintedFragment { Id = Guid.NewGuid(), WorkspaceId = line.WorkspaceId, ReceiptId = line.ReceiptId, SnapshotId = made.Revision,
            IsPublished = true, PageIndex = 0, Origin = FragmentOrigin.Printed, Sequence = 99, RawText = "SCONTO", Kind = FragmentKind.Discount };
        db.Add(fragment);
        await db.SaveChangesAsync();
        db.Add(new ReceiptEconomicComponent
        {
            Id = Guid.NewGuid(), WorkspaceId = line.WorkspaceId, ReceiptId = line.ReceiptId, SnapshotId = made.Revision, IsPublished = true,
            PrimarySourceFragmentId = fragment.Id, LineVersionId = onLine && !includedInBase ? line.Id : null, ParentComponentId = parent,
            EventKey = "x4-discount", Kind = EconomicComponentKind.Discount, SignedAmount = -0.10m,
            Inclusion = includedInBase ? EconomicInclusion.IncludedInOther : EconomicInclusion.Counted, Attribution = attribution,
            Reason = includedInBase ? "Discount included in the line amount" : null
        });
        await db.SaveChangesAsync();
    }

    private async Task<int> PublishedSourcesAsync(IdentityDatabase.TestAccount owner)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        return await db.PriceObservationSources.IgnoreQueryFilters().AsNoTracking()
            .CountAsync(row => row.WorkspaceId == owner.WorkspaceId && row.Status == PriceSourceStatus.Published);
    }

    private async Task<(Guid Chain, Guid Store)> ChainAndStoreAsync(Client curator, string sfx)
    {
        var chain = await CreatedIdAsync(curator, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena X4B2 {sfx}", country = "IT" });
        var store = await CreatedIdAsync(curator, "/api/v1/catalog/stores", new { chainId = chain, storeCode = "B2" + sfx[..5], address = $"Via Prova {sfx[..3]} 1", city = "Prova" });
        return (chain, store);
    }

    /// <summary>A verified chain and store written directly (no store code), so the test can later deprecate the store in SQL.</summary>
    private async Task<Guid> VerifiedStoreAsync(string sfx)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var chain = new RetailChain { Id = Guid.NewGuid(), CanonicalName = $"Catena Sospesa {sfx}", NormalizedName = $"CATENA SOSPESA {sfx}".ToUpperInvariant(), Country = "IT" };
        var store = new Store { Id = Guid.NewGuid(), ChainId = chain.Id, Country = "IT", Address = "Via Sospesa 2", City = "Prova", IsVerified = true };
        db.AddRange(chain, store);
        await db.SaveChangesAsync();
        return store.Id;
    }

    private async Task<(Guid Product, Guid Format)> ProductAsync(Client curator, string name)
    {
        var product = await CreatedIdAsync(curator, "/api/v1/catalog/products", new { canonicalName = name });
        var format = await CreatedIdAsync(curator, $"/api/v1/catalog/products/{product}/formats",
            new { netQuantity = 400m, netUnit = "g", drainedQuantity = 300m, drainedUnit = "g", saleUnit = "pz", validFrom = "2026-01-01" });
        return (product, format);
    }

    private async Task<JsonElement> ReevaluateAsync(Client client, object body, string? key = null)
    {
        using var response = await SendAsync(client, HttpMethod.Post, Reevaluate, body, key ?? Guid.NewGuid().ToString("N"));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await BodyAsync(response);
    }

    private static async Task AssertRawAsync(Client client, HttpContent content, HttpStatusCode status, string? code)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Reevaluate) { Content = content };
        request.Headers.Add("X-CSRF-TOKEN", client.Token);
        using var response = await client.Http.SendAsync(request);
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        if (code is not null) Assert.Equal(code, (await BodyAsync(response)).GetProperty("code").GetString());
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

    /// <summary>A JSON body sent without a Content-Length (chunked): the bound must hold on the bytes actually read.</summary>
    private sealed class UnsizedContent : HttpContent
    {
        private readonly byte[] bytes;

        public UnsizedContent(byte[] bytes)
        {
            this.bytes = bytes;
            Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) => stream.WriteAsync(bytes).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
