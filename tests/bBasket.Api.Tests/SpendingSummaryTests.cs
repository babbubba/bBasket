using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace bBasket.Api.Tests;

[Collection(nameof(IdentityDatabase))]
public sealed class SpendingSummaryTests(IdentityDatabase factory)
{
    private const string Summary = "/api/v1/spending/summary";
    private const string Prices = "/api/v1/prices/personal";
    private const string Period = "from=2023-02-01&to=2023-02-28";
    private static readonly DateOnly MonthStart = new(2023, 2, 1);

    [PostgresFact]
    public async Task Summary_uses_active_revisions_counts_each_due_once_and_partitions_private_applied_payments()
    {
        var chain = new RetailChain { Id = Guid.NewGuid(), Country = "IT", CanonicalName = "Synthetic spending chain" };
        var store = new Store { Id = Guid.NewGuid(), ChainId = chain.Id, Country = "IT", City = "Test City",
            VerifiedStoreCode = "summary-1", IsVerified = true };
        var peer = await factory.NewOwnerAsync();
        var owner = await factory.NewOwnerAsync();
        await using (var scope = WorkspaceScopeFor(owner))
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            db.AddRange(chain, store);
            await db.SaveChangesAsync();
            await PublishAsync(db, owner, "EUR", 10m, 10m, store.Id,
                payments: [(PaymentKind.Voucher, 3m, null, null), (PaymentKind.Cash, 7m, 10m, 3m)], previousDue: 40m);
            await PublishAsync(db, owner, "EUR", 7m, 6.5m,
                payments: [(PaymentKind.Card, 2m, null, null)]);
            await PublishAsync(db, owner, "EUR", -1m, -1m, store.Id, day: new DateOnly(2023, 2, 28));
            await PublishAsync(db, owner, "EUR", 22m, 22m, store.Id,
                payments: [(PaymentKind.Card, 22m, null, null)], voided: true);
            await PublishAsync(db, owner, "EUR", 99m, 99m, store.Id, day: new DateOnly(2023, 3, 1));
            await PublishAsync(db, owner, "USD", 20m, 20m, store.Id,
                payments: [(PaymentKind.Cash, 20m, 21m, 2m)]);
            await PublishAsync(db, owner, "XXX", 5m, 5m);
        }
        await using (var scope = WorkspaceScopeFor(peer))
            await PublishAsync(scope.ServiceProvider.GetRequiredService<BasketDbContext>(), peer, "EUR", 81m, 81m, store.Id);

        using var a = factory.CreateBrowser();
        using var b = factory.CreateBrowser();
        using var anonymous = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(a, owner);
        await IdentityHttpTests.LoginAsync(b, peer);
        using var unauthenticated = await anonymous.GetAsync(Summary);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

        var all = await ReadAsync(a, Period);
        Assert.Equal(new[] { "EUR", "USD", "XXX" }, all.EnumerateArray().Select(currency => currency.GetProperty("currency").GetString()).ToArray());
        var eur = all[0].GetProperty("totals");
        AssertTotals(eur, 3, "16.00", "15.50", "-0.50", 1, "12.00", 1, 1, 1);
        AssertTotals(all[1].GetProperty("totals"), 1, "20.00", "20.00", "0.00", 0, "20.00", 0, 1, 0);
        AssertTotals(all[2].GetProperty("totals"), 1, "5.00", "5.00", "0.00", 0, null, 0, 0, 1);

        var unknown = AssertSingle(await ReadAsync(a, Period + "&currency=eur&unknownStore=true"));
        var unknownChain = AssertSingle(unknown.GetProperty("chains"));
        Assert.Equal(JsonValueKind.Null, unknownChain.GetProperty("chainId").ValueKind);
        Assert.Equal(JsonValueKind.Null, AssertSingle(unknownChain.GetProperty("stores")).GetProperty("storeId").ValueKind);
        AssertTotals(unknown.GetProperty("totals"), 1, "7.00", "6.50", "-0.50", 1, "2.00", 0, 1, 0);

        var byChain = AssertSingle(await ReadAsync(a, Period + $"&currency=EUR&chainId={chain.Id}"));
        var foundChain = AssertSingle(byChain.GetProperty("chains"));
        Assert.Equal(chain.Id, foundChain.GetProperty("chainId").GetGuid());
        Assert.Equal(store.Id, AssertSingle(foundChain.GetProperty("stores")).GetProperty("storeId").GetGuid());
        AssertTotals(foundChain.GetProperty("totals"), 2, "9.00", "9.00", "0.00", 0, "10.00", 1, 0, 1);
        var byStore = AssertSingle(await ReadAsync(a, Period + $"&currency=EUR&storeId={store.Id}"));
        Assert.Equal(foundChain.GetProperty("totals").GetRawText(), byStore.GetProperty("totals").GetRawText());

        var peerResult = AssertSingle(await ReadAsync(b, Period + $"&storeId={store.Id}"));
        AssertTotals(peerResult.GetProperty("totals"), 1, "81.00", "81.00", "0.00", 0, null, 0, 0, 1);
        Assert.Empty((await ReadAsync(b, Period + "&unknownStore=true")).EnumerateArray());
        using var invalid = await a.GetAsync(Summary + "?from=2023-03-01&to=2023-02-28");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Equal("invalid_period", (await invalid.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [PostgresFact]
    public async Task Private_prices_keep_historical_formats_and_realized_amounts_without_requiring_consent()
    {
        var firstDay = new DateOnly(2024, 2, 1);
        var product = new CommercialProduct { Id = Guid.NewGuid(), CanonicalName = "Synthetic historic product",
            NormalizedName = "synthetic historic product", Status = CatalogStatus.Verified };
        var historic = new ProductFormat { Id = Guid.NewGuid(), ProductId = product.Id, NetQuantity = 400, NetUnit = "g",
            DrainedQuantity = 250, DrainedUnit = "g", SaleUnit = "pz", ValidFrom = firstDay,
            ValidTo = firstDay.AddDays(1), Status = CatalogStatus.Deprecated };
        var replacement = new ProductFormat { Id = Guid.NewGuid(), ProductId = product.Id, Version = 2, NetQuantity = 420, NetUnit = "g",
            SaleUnit = "pz", ValidFrom = firstDay.AddDays(1), Status = CatalogStatus.Verified };
        var owner = await factory.NewOwnerAsync();
        var peer = await factory.NewOwnerAsync();
        await using (var scope = WorkspaceScopeFor(owner))
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            db.AddRange(product, historic, replacement);
            await db.SaveChangesAsync();
            var earlier = await PublishAsync(db, owner, "EUR", 0.59m, 0.59m, day: firstDay);
            await LineAsync(db, earlier, product.Id, historic, 0.59m);
            var later = await PublishAsync(db, owner, "EUR", 0.65m, 0.65m, day: firstDay.AddDays(1));
            await LineAsync(db, later, product.Id, replacement, 0.65m);
            var voided = await PublishAsync(db, owner, "EUR", 19m, 19m, day: firstDay, voided: true);
            await LineAsync(db, voided, product.Id, replacement, 19m);
        }
        await using (var scope = WorkspaceScopeFor(peer))
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var peerPurchase = await PublishAsync(db, peer, "EUR", 8m, 8m, day: firstDay);
            await LineAsync(db, peerPurchase, product.Id, historic, 8m);
        }

        using var a = factory.CreateBrowser();
        using var b = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(a, owner);
        await IdentityHttpTests.LoginAsync(b, peer);
        var url = $"{Prices}?from=2024-02-01&to=2024-02-29&productId={product.Id}&currency=EUR&limit=1";
        var first = await a.GetFromJsonAsync<JsonElement>(url);
        var current = AssertSingle(first.GetProperty("items"));
        Assert.Equal("420", current.GetProperty("format").GetProperty("netQuantity").GetString());
        Assert.Equal("1.5476190476", UnitPrice(current, "NetMass"));
        var cursor = first.GetProperty("nextCursor").GetString();
        Assert.NotNull(cursor);
        var second = await a.GetFromJsonAsync<JsonElement>(url + "&cursor=" + Uri.EscapeDataString(cursor));
        var old = AssertSingle(second.GetProperty("items"));
        Assert.Equal("400", old.GetProperty("format").GetProperty("netQuantity").GetString());
        Assert.Equal("0.59", UnitPrice(old, "Pack"));
        Assert.Equal("1.475", UnitPrice(old, "NetMass"));
        Assert.Equal("2.36", UnitPrice(old, "DrainedMass"));
        Assert.Equal("0.59", old.GetProperty("lineNet").GetString());
        Assert.Equal("0.75", old.GetProperty("recordedUnitPrice").GetString());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("nextCursor").ValueKind);
        var peerPage = await b.GetFromJsonAsync<JsonElement>(url + "&q=HISTORIC");
        Assert.Equal("8.00", AssertSingle(peerPage.GetProperty("items")).GetProperty("lineNet").GetString());
        Assert.Equal(JsonValueKind.Null, peerPage.GetProperty("nextCursor").ValueKind);
    }

    [PostgresFact]
    public async Task Private_prices_page_same_day_lines_without_gaps_or_repeats_and_reject_bad_filters()
    {
        var day = new DateOnly(2024, 4, 10);
        var product = new CommercialProduct { Id = Guid.NewGuid(), CanonicalName = "Synthetic paging product",
            NormalizedName = "synthetic paging product", Status = CatalogStatus.Verified };
        var format = new ProductFormat { Id = Guid.NewGuid(), ProductId = product.Id, NetQuantity = 500, NetUnit = "g",
            SaleUnit = "pz", ValidFrom = day, Status = CatalogStatus.Verified };
        var owner = await factory.NewOwnerAsync();
        List<Guid> expected;
        await using (var scope = WorkspaceScopeFor(owner))
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            db.AddRange(product, format);
            await db.SaveChangesAsync();
            var revision = await PublishAsync(db, owner, "EUR", 3m, 3m, day: day);
            for (var i = 0; i < 3; i++) await LineAsync(db, revision, product.Id, format, 1m, i);
            expected = await db.ReceiptLineVersions.Where(line => line.SnapshotId == revision.Id)
                .Select(line => line.LineIdentityId).ToListAsync();
        }

        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, owner);
        var seen = new List<Guid>();
        string? cursor = null;
        for (var page = 0; page < 5; page++)
        {
            var url = $"{Prices}?productId={product.Id}&limit=2" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor));
            var body = await client.GetFromJsonAsync<JsonElement>(url);
            seen.AddRange(body.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("lineId").GetGuid()));
            cursor = body.GetProperty("nextCursor").GetString();
            if (cursor is null) break;
        }
        Assert.Equal(3, expected.Count);
        Assert.Equal(expected.Order(), seen.Order());

        foreach (var bad in new[] { "currency=EURO", "limit=0", "limit=101", "from=2024-05-01&to=2024-04-01", "cursor=not-a-cursor" })
        {
            using var response = await client.GetAsync($"{Prices}?{bad}");
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        }
    }

    private static string? UnitPrice(JsonElement row, string basis) => row.GetProperty("prices").EnumerateArray()
        .Single(price => price.GetProperty("basis").GetString() == basis).GetProperty("amount").GetString();

    private static async Task LineAsync(BasketDbContext db, ReceiptRevision revision, Guid productId, ProductFormat format, decimal net, int sequence = 0)
    {
        var identity = new ReceiptLineIdentity { Id = Guid.NewGuid(), ReceiptId = revision.ReceiptId,
            WorkspaceId = revision.WorkspaceId, CreatedAt = DateTimeOffset.UtcNow };
        db.Add(identity);
        db.Add(new ReceiptLineVersion
        {
            Id = Guid.NewGuid(), ReceiptId = revision.ReceiptId, WorkspaceId = revision.WorkspaceId,
            SnapshotId = revision.Id, IsPublished = true, LineIdentityId = identity.Id, Kind = ReceiptLineKind.Product,
            ProductId = productId, FormatId = format.Id, Quantity = 1, QuantitySource = ValueOrigin.Printed, SaleUnit = "piece", PrintedUnitPrice = 0.75m,
            NetAmount = net, Sequence = sequence, FormatNetQuantity = format.NetQuantity, FormatNetUnit = format.NetUnit
        });
        await db.SaveChangesAsync();
    }

    private AsyncServiceScope WorkspaceScopeFor(IdentityDatabase.TestAccount account)
    {
        var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(account.WorkspaceId!.Value);
        return scope;
    }

    private static async Task<ReceiptRevision> PublishAsync(BasketDbContext db, IdentityDatabase.TestAccount account, string currency,
        decimal declared, decimal computed, Guid? storeId = null, DateOnly? day = null,
        (PaymentKind Kind, decimal Applied, decimal? Tendered, decimal? Change)[]? payments = null,
        decimal? previousDue = null, bool voided = false)
    {
        var receipt = new Receipt { Id = Guid.NewGuid(), WorkspaceId = account.WorkspaceId!.Value, CreatedAt = DateTimeOffset.UtcNow };
        db.Receipts.Add(receipt);
        await db.SaveChangesAsync();
        var previous = previousDue.HasValue ? NewRevision(previousDue.Value, previousDue.Value, null) : null;
        if (previous is not null)
        {
            db.Add(previous);
            await db.SaveChangesAsync();
            db.ReceiptPayments.Add(new ReceiptPayment
            {
                Id = Guid.NewGuid(), WorkspaceId = receipt.WorkspaceId, ReceiptId = receipt.Id,
                SnapshotId = previous.Id, IsPublished = true, Kind = PaymentKind.Card, AppliedAmount = previousDue!.Value
            });
            await db.SaveChangesAsync();
        }
        var revision = NewRevision(declared, computed, previous?.Id);
        db.Add(revision);
        await db.SaveChangesAsync();
        foreach (var payment in payments ?? [])
            db.ReceiptPayments.Add(new ReceiptPayment
            {
                Id = Guid.NewGuid(), WorkspaceId = receipt.WorkspaceId, ReceiptId = receipt.Id, SnapshotId = revision.Id,
                IsPublished = true, Kind = payment.Kind, AppliedAmount = payment.Applied,
                Tendered = payment.Tendered, Change = payment.Change
            });
        await db.SaveChangesAsync();
        receipt.PublishedRevisionId = revision.Id;
        receipt.Status = voided ? ReceiptStatus.Voided : ReceiptStatus.Active;
        await db.SaveChangesAsync();
        return revision;

        ReceiptRevision NewRevision(decimal due, decimal calculated, Guid? parent) =>
            new()
            {
                Id = Guid.NewGuid(), WorkspaceId = receipt.WorkspaceId, ReceiptId = receipt.Id, PreviousRevisionId = parent,
                RevisionNumber = parent.HasValue ? 2 : 1, PublishedByUserId = account.Id, PublishedAt = DateTimeOffset.UtcNow,
                StoreId = storeId, PurchaseDate = day ?? MonthStart, Currency = currency, DeclaredTotal = due, ComputedDue = calculated,
                ReconciliationStatus = due == calculated ? ReconciliationStatus.Reconciled : ReconciliationStatus.Discrepancy,
                Reason = due == calculated ? null : "Synthetic discrepancy"
            };
    }

    private static async Task<JsonElement> ReadAsync(HttpClient client, string filters)
    {
        using var response = await client.GetAsync(Summary + "?" + filters);
        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.CacheControl?.Private);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        return result.GetProperty("currencies");
    }

    private static JsonElement AssertSingle(JsonElement values) => Assert.Single(values.EnumerateArray());

    private static void AssertTotals(JsonElement totals, int receipts, string declared, string computed, string difference,
        int discrepancies, string? applied, int covered, int partial, int missing)
    {
        Assert.Equal(receipts, totals.GetProperty("receiptCount").GetInt32());
        Assert.Equal(declared, totals.GetProperty("declaredDue").GetString());
        Assert.Equal(computed, totals.GetProperty("computedDue").GetString());
        Assert.Equal(difference, totals.GetProperty("difference").GetString());
        Assert.Equal(discrepancies, totals.GetProperty("discrepancyCount").GetInt32());
        Assert.Equal(applied, totals.GetProperty("appliedPayments").GetString());
        Assert.Equal(covered, totals.GetProperty("coveredPaymentCount").GetInt32());
        Assert.Equal(partial, totals.GetProperty("partialPaymentCount").GetInt32());
        Assert.Equal(missing, totals.GetProperty("missingPaymentCount").GetInt32());
    }
}
