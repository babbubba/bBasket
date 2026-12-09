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
/// T28: private price sources projected into the shared market. Each test grants and revokes the general Price opt-in of its
/// own owner workspace (<see cref="IdentityDatabase.NewOwnerAsync"/>), so no test depends on another's consent state, and checks
/// the global invariants: no active observation without a Published source, no Published source without a current authorized
/// Price authorization.
/// </summary>
[Collection(nameof(IdentityDatabase))]
public sealed class MarketPriceTests(IdentityDatabase factory)
{
    private sealed record Client(HttpClient Http, string Token) : IDisposable
    {
        public void Dispose() => Http.Dispose();
    }

    private sealed record Catalog(Guid Chain, Guid Store, Guid Product, Guid Format, string Name);
    private sealed record Receipt(Guid Id, Guid Draft, Guid Line, long DraftVersion);
    private sealed record Confirmed(Guid Revision, long ReceiptVersion);

    // ---- Acceptance --------------------------------------------------------------------------------------------

    [PostgresFact]
    public async Task Unknown_line_becomes_pending_identity_then_relink_publishes_once_and_another_workspace_reads_the_same_price_without_metadata()
    {
        var owner = await factory.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var sfx = Suffix();
        var (chain, store) = await ChainAndStoreAsync(b, sfx);
        await DecideAsync(a, "Catalog", true);
        await DecideAsync(a, "Alias", true);
        await DecideAsync(a, "Price", true);
        try
        {
            var text = $"PELATI MARCA {sfx} 400G";
            var first = await NewReceiptAsync(a, store, text);
            var firstConfirmed = await ConfirmAsync(a, first);
            var pending = Assert.Single(await SourcesAsync(first.Id));
            Assert.Equal((PriceSourceStatus.PendingIdentity, "VerifiedIdentityRequired", null), (pending.Status, pending.Reason, pending.ObservationId));
            var open = await NewReceiptAsync(a, store, text);

            // Catalog identity arrives through the contribution flow; the published revision is relinked explicitly.
            using var from = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/proposals/from-line", new
            {
                receiptId = open.Id, draftId = open.Draft, lineIdentityId = open.Line, expectedDraftVersion = 1,
                suggestion = new { name = $"Pelati {sfx}", brandHint = $"Marca {sfx}", formatHint = "400 g" }
            });
            Assert.Equal(HttpStatusCode.Created, from.StatusCode);
            var bundle = (await BodyAsync(from)).GetProperty("bundle").GetProperty("id").GetGuid();
            using var submitted = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundle}/submit", new { });
            var version = (await BodyAsync(submitted)).GetProperty("version").GetInt64();
            using var approved = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle}/approve", new { expectedVersion = version });
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
            var ids = (await BodyAsync(approved)).GetProperty("mappings").EnumerateArray()
                .ToDictionary(row => row.GetProperty("type").GetString()!, row => row.GetProperty("canonicalId").GetGuid());
            var product = ids["CommercialProduct"];

            // Approval alone neither touches published history nor shares anything.
            Assert.Empty(Items(await MarketAsync(peer, product)));
            Assert.Equal([PriceSourceStatus.PendingIdentity], (await SourcesAsync(first.Id)).Select(row => row.Status).ToArray());

            var relink = new { selections = new[] { new { receiptId = first.Id, lineIdentityId = first.Line, expectedRevisionId = firstConfirmed.Revision } } };
            var key = Guid.NewGuid().ToString("N");
            using var relinked = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundle}/relink", relink, key);
            Assert.Equal(HttpStatusCode.OK, relinked.StatusCode);
            var secondRevision = (await BodyAsync(relinked)).GetProperty("receipts")[0].GetProperty("revisionId").GetGuid();

            var sources = await SourcesAsync(first.Id);
            Assert.Equal(PriceSourceStatus.Withdrawn, Assert.Single(sources, row => row.RevisionId == firstConfirmed.Revision).Status);
            var published = Assert.Single(sources, row => row.RevisionId == secondRevision);
            Assert.Equal((PriceSourceStatus.Published, "Eligible"), (published.Status, published.Reason));
            Assert.NotNull(published.ObservationId);
            Assert.Equal("price-norm-v1+eligibility-v2", published.RuleVersion);

            // B reads the same market price: no source, actor, workspace, receipt or exact time.
            var market = await MarketAsync(peer, product);
            var item = Assert.Single(Items(market));
            Assert.Equal(1, market.GetProperty("observationCount").GetInt32());
            Assert.Equal(new[] { "basis", "chainId", "chainName", "comparableAmount", "currency", "date", "formatDrainedQuantity", "formatDrainedUnit",
                    "formatId", "formatNetQuantity", "formatNetUnit", "formatPackCount", "formatPerPieceUnit", "formatQuantityPerPiece",
                    "merchandiseName", "merchandiseProductId", "normalizedPrice",
                    "normalizedUnit", "productId", "productName", "promotion", "quality", "ruleVersion", "saleQuantity", "saleUnit", "seriesBasis", "seriesKey", "storeCity", "storeId",
                    "storeAddress", "unitSalePrice" }.Order().ToArray(),
                item.EnumerateObject().Select(property => property.Name).Order().ToArray());
            Assert.Equal(("2026-11-30", "3.0000", "7.500000", "NetMass", "kg", "Regular", "Normalized", "EUR", "1.000000", "pz", "3.000000"),
                (item.GetProperty("date").GetString(), item.GetProperty("comparableAmount").GetString(), item.GetProperty("normalizedPrice").GetString(),
                    item.GetProperty("basis").GetString(), item.GetProperty("normalizedUnit").GetString(), item.GetProperty("promotion").GetString(),
                    item.GetProperty("quality").GetString(), item.GetProperty("currency").GetString(), item.GetProperty("saleQuantity").GetString(),
                    item.GetProperty("saleUnit").GetString(), item.GetProperty("unitSalePrice").GetString()));
            Assert.Equal(ids["ProductFormat"], item.GetProperty("formatId").GetGuid());
            AssertNoPrivateData(owner, market.GetRawText(), first, published.Id, published.ObservationId!.Value);

            // The owner sees status and reason of the sources; another workspace never sees them.
            var own = await GetAsync(a, "/api/v1/contributions/price-sources?status=Published");
            Assert.Equal(published.Id, Assert.Single(own.GetProperty("items").EnumerateArray(), row => row.GetProperty("receiptId").GetGuid() == first.Id).GetProperty("id").GetGuid());
            Assert.DoesNotContain(first.Id.ToString(), (await GetAsync(peer, "/api/v1/contributions/price-sources")).GetRawText());

            // Retry, replay, re-run and a repeated grant (backfill retry) create nothing new.
            using var replay = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundle}/relink", relink, key);
            Assert.Equal("true", replay.Headers.GetValues("Idempotent-Replayed").Single());
            using var rerun = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundle}/relink", relink);
            Assert.True((await BodyAsync(rerun)).GetProperty("receipts")[0].GetProperty("noOp").GetBoolean());
            await DecideAsync(a, "Price", true);
            var after = await SourcesAsync(first.Id);
            Assert.Equal(2, after.Count);
            Assert.Equal(published.ObservationId, Assert.Single(after, row => row.Status == PriceSourceStatus.Published).ObservationId);
            Assert.Single(await ObservationsAsync(product));

            // A new receipt of the open draft (auto-linked by the approval) is published without any per-price action.
            var openVersion = (await GetAsync(a, $"/api/v1/receipts/{open.Id}/drafts/{open.Draft}")).GetProperty("draftVersion").GetInt64();
            await ConfirmAsync(a, open, version: openVersion);
            Assert.Equal(2, (await MarketAsync(peer, product)).GetProperty("observationCount").GetInt32());
            await AssertInvariantsAsync();
        }
        finally { await DecideAsync(a, "Price", false); await DecideAsync(a, "Catalog", false); await DecideAsync(a, "Alias", false); }
    }

    [PostgresFact]
    public async Task Correction_withdraws_the_old_observation_and_publishes_a_new_one_and_void_withdraws_it()
    {
        var owner = await factory.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var catalog = await SetupCatalogAsync(b);
        await DecideAsync(a, "Price", true);
        try
        {
            var receipt = await NewReceiptAsync(a, catalog);
            var confirmed = await ConfirmAsync(a, receipt);
            var first = Assert.Single(await SourcesAsync(receipt.Id));
            Assert.Equal(PriceSourceStatus.Published, first.Status);
            Assert.Equal(["7.500000"], Prices(await MarketAsync(peer, catalog.Product)));

            // Correction: price 3.00 -> 3.20 (new revision); the old source/observation are withdrawn, a new pair is created.
            using var revise = await SendAsync(a, HttpMethod.Post, $"/api/v1/receipts/{receipt.Id}/revise", new { reason = "Fixture correction" }, version: confirmed.ReceiptVersion);
            Assert.Equal(HttpStatusCode.Created, revise.StatusCode);
            var next = await BodyAsync(revise);
            var draft = next.GetProperty("draftId").GetGuid();
            var header = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>((await GetAsync(a, $"/api/v1/receipts/{receipt.Id}/drafts/{draft}")).GetProperty("header").GetRawText())!;
            header["declaredTotal"] = JsonSerializer.SerializeToElement("3.20");
            using var edit = await SendAsync(a, HttpMethod.Patch, $"/api/v1/receipts/{receipt.Id}/drafts/{draft}", new
            {
                header,
                lines = new[] { new { lineIdentityId = (Guid?)receipt.Line, description = catalog.Name, kind = "Product", quantity = "1", saleUnit = "piece", unitPrice = "3.20", lineAmount = "3.20" } }
            }, version: next.GetProperty("draftVersion").GetInt64());
            Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
            var editedVersion = (await BodyAsync(edit)).GetProperty("draftVersion").GetInt64();
            using var corrected = await SendAsync(a, HttpMethod.Post, $"/api/v1/receipts/{receipt.Id}/drafts/{draft}/confirm",
                new { basePublishedRevisionId = confirmed.Revision }, version: editedVersion);
            Assert.Equal(HttpStatusCode.Created, corrected.StatusCode);
            var correctedBody = await BodyAsync(corrected);

            var sources = await SourcesAsync(receipt.Id);
            var old = Assert.Single(sources, row => row.RevisionId == confirmed.Revision);
            var fresh = Assert.Single(sources, row => row.RevisionId == correctedBody.GetProperty("revisionId").GetGuid());
            Assert.Equal((PriceSourceStatus.Withdrawn, "ReceiptRevisionSuperseded"), (old.Status, old.Reason));
            Assert.Equal(PriceSourceStatus.Published, fresh.Status);
            Assert.NotEqual(old.ObservationId, fresh.ObservationId);
            var observations = await ObservationsAsync(catalog.Product);
            Assert.False(observations.Single(row => row.Id == old.ObservationId).IsActive);
            Assert.True(observations.Single(row => row.Id == fresh.ObservationId).IsActive);
            Assert.Equal(["8.000000"], Prices(await MarketAsync(peer, catalog.Product)));

            using var voided = await SendAsync(a, HttpMethod.Post, $"/api/v1/receipts/{receipt.Id}/void", new { reason = "Fixture void" },
                version: correctedBody.GetProperty("receiptVersion").GetInt64());
            Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
            Assert.All(await SourcesAsync(receipt.Id), row => Assert.Equal(PriceSourceStatus.Withdrawn, row.Status));
            Assert.DoesNotContain(await ObservationsAsync(catalog.Product), row => row.IsActive);
            Assert.Empty(Items(await MarketAsync(peer, catalog.Product)));
            await AssertInvariantsAsync();
        }
        finally { await DecideAsync(a, "Price", false); }
    }

    [PostgresFact]
    public async Task Opt_in_off_shares_nothing_on_publishes_automatically_revoke_withdraws_and_reauthorization_reuses_the_same_observation()
    {
        var owner = await factory.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var catalog = await SetupCatalogAsync(b);
        await DecideAsync(a, "Price", false);
        try
        {
            // Opt-in off: verified identity, derivable price, but nothing is shared.
            var receipt = await NewReceiptAsync(a, catalog);
            var confirmed = await ConfirmAsync(a, receipt);
            var source = Assert.Single(await SourcesAsync(receipt.Id));
            Assert.Equal((PriceSourceStatus.PendingAuthorization, "PriceOptInRequired", null), (source.Status, source.Reason, source.ObservationId));
            Assert.Empty(await ObservationsAsync(catalog.Product));
            Assert.Empty(Items(await MarketAsync(peer, catalog.Product)));

            // The general opt-in publishes the history without reopening the receipt and without a click per price.
            await DecideAsync(a, "Price", true);
            var published = Assert.Single(await SourcesAsync(receipt.Id));
            Assert.Equal((source.Id, PriceSourceStatus.Published), (published.Id, published.Status));
            var observation = Assert.Single(await ObservationsAsync(catalog.Product));
            Assert.True(observation.IsActive);
            Assert.Equal(published.ObservationId, observation.Id);
            Assert.Equal(confirmed.Revision, (await GetAsync(a, $"/api/v1/receipts/{receipt.Id}")).GetProperty("publishedRevisionId").GetGuid());
            Assert.Equal(1, (await MarketAsync(peer, catalog.Product)).GetProperty("observationCount").GetInt32());
            await DecideAsync(a, "Price", true);
            Assert.Single(await ObservationsAsync(catalog.Product));

            // Revocation withdraws the workspace's observations in its own commit; the source stays for re-authorization.
            await DecideAsync(a, "Price", false);
            var revoked = Assert.Single(await SourcesAsync(receipt.Id));
            Assert.Equal((PriceSourceStatus.PendingAuthorization, "PriceOptInRequired"), (revoked.Status, revoked.Reason));
            Assert.False(Assert.Single(await ObservationsAsync(catalog.Product)).IsActive);
            Assert.Empty(Items(await MarketAsync(peer, catalog.Product)));
            await AssertInvariantsAsync();

            // Re-authorization re-verifies and reactivates the same source and observation: no duplicates.
            await DecideAsync(a, "Price", true);
            var again = Assert.Single(await SourcesAsync(receipt.Id));
            Assert.Equal((source.Id, PriceSourceStatus.Published, published.ObservationId), (again.Id, again.Status, again.ObservationId));
            var reactivated = Assert.Single(await ObservationsAsync(catalog.Product));
            Assert.Equal((observation.Id, true), (reactivated.Id, reactivated.IsActive));
            Assert.Equal(1, (await MarketAsync(peer, catalog.Product)).GetProperty("observationCount").GetInt32());

            // History from before the projection (no source rows at all) is backfilled on the next grant, not by reopening.
            await DecideAsync(a, "Price", false);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
                await db.Database.ExecuteSqlAsync($"DELETE FROM personal.price_observation_sources WHERE receipt_id = {receipt.Id}");
                await db.Database.ExecuteSqlAsync($"DELETE FROM pricing.price_observations WHERE id = {observation.Id}");
            }
            Assert.Empty(await SourcesAsync(receipt.Id));
            await DecideAsync(a, "Price", true);
            var backfilled = Assert.Single(await SourcesAsync(receipt.Id));
            Assert.Equal((confirmed.Revision, PriceSourceStatus.Published), (backfilled.RevisionId, backfilled.Status));
            Assert.Equal(1, (await MarketAsync(peer, catalog.Product)).GetProperty("observationCount").GetInt32());
            await DecideAsync(a, "Price", true);
            Assert.Single(await SourcesAsync(receipt.Id));
            Assert.Single(await ObservationsAsync(catalog.Product));
            await AssertInvariantsAsync();
        }
        finally { await DecideAsync(a, "Price", false); }
    }

    [PostgresFact]
    public async Task Personal_price_stays_private_to_its_owner_whether_or_not_it_is_shared_with_the_market()
    {
        var owner = await factory.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var catalog = await SetupCatalogAsync(b);
        await DecideAsync(a, "Price", false);
        try
        {
            var receipt = await NewReceiptAsync(a, catalog);
            await ConfirmAsync(a, receipt);
            var personal = $"/api/v1/prices/personal?productId={catalog.Product}";

            // Opt-in off: the owner reads the price in the personal history, the market and other workspaces see nothing.
            var own = Assert.Single((await GetAsync(a, personal)).GetProperty("items").EnumerateArray());
            Assert.Equal("3.00", own.GetProperty("lineNet").GetString());
            Assert.Empty((await GetAsync(peer, personal)).GetProperty("items").EnumerateArray());
            Assert.Empty(Items(await MarketAsync(peer, catalog.Product)));

            // Opt-in on: the same price is a market observation for another workspace, without the owner's source or receipt.
            await DecideAsync(a, "Price", true);
            var source = Assert.Single(await SourcesAsync(receipt.Id));
            var market = await MarketAsync(peer, catalog.Product);
            Assert.Equal("7.500000", Assert.Single(Items(market)).GetProperty("normalizedPrice").GetString());
            AssertNoPrivateData(owner, market.GetRawText(), receipt, source.Id, source.ObservationId!.Value);
            Assert.Empty((await GetAsync(peer, personal)).GetProperty("items").EnumerateArray());
            Assert.DoesNotContain(receipt.Id.ToString(), (await GetAsync(peer, "/api/v1/contributions/price-sources")).GetRawText());
            await DecideAsync(a, "Price", true);
            Assert.Single(await ObservationsAsync(catalog.Product));

            // Revocation withdraws it once; the owner's personal history is untouched.
            await DecideAsync(a, "Price", false);
            Assert.Empty(Items(await MarketAsync(peer, catalog.Product)));
            Assert.Single(await ObservationsAsync(catalog.Product), row => !row.IsActive);
            Assert.Single((await GetAsync(a, personal)).GetProperty("items").EnumerateArray());
            await AssertInvariantsAsync();
        }
        finally { await DecideAsync(a, "Price", false); }
    }

    [PostgresFact]
    public async Task Catalog_suspension_withdraws_the_price_and_reinstating_the_identity_reactivates_the_same_observation_once()
    {
        var owner = await factory.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var sfx = Suffix();
        var (chain, store) = await ChainAndStoreAsync(b, sfx);
        await DecideAsync(a, "Catalog", true);
        await DecideAsync(a, "Price", true);
        try
        {
            // A contribution-origin product (suspended when A revokes the Catalog authorization).
            using var bundle = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/proposals", new
            {
                items = new object[]
                {
                    new { key = "p", type = "CommercialProduct", name = $"Sospeso {sfx}" },
                    new { key = "f", type = "ProductFormat", productKey = "p", netQuantity = 500m, netUnit = "g", saleUnit = "pz", validFrom = "2026-01-01" }
                }
            });
            Assert.Equal(HttpStatusCode.Created, bundle.StatusCode);
            var bundleBody = await BodyAsync(bundle);
            var bundleId = bundleBody.GetProperty("id").GetGuid();
            using var submitted = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundleId}/submit", new { });
            var version = (await BodyAsync(submitted)).GetProperty("version").GetInt64();
            using var approved = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundleId}/approve", new { expectedVersion = version });
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
            var ids = (await BodyAsync(approved)).GetProperty("mappings").EnumerateArray()
                .ToDictionary(row => row.GetProperty("key").GetString()!, row => row.GetProperty("canonicalId").GetGuid());
            var catalog = new Catalog(chain, store, ids["p"], ids["f"], $"Sospeso {sfx}");

            var receipt = await NewReceiptAsync(a, catalog);
            await ConfirmAsync(a, receipt);
            var published = Assert.Single(await SourcesAsync(receipt.Id));
            Assert.Equal(PriceSourceStatus.Published, published.Status);
            Assert.Equal(1, (await MarketAsync(peer, catalog.Product)).GetProperty("observationCount").GetInt32());

            // Suspension of the identity (source authorization revoked): the price is withdrawn in the same commit.
            await DecideAsync(a, "Catalog", false);
            var suspended = Assert.Single(await SourcesAsync(receipt.Id));
            Assert.Equal((PriceSourceStatus.PendingIdentity, "IdentitySuspended", published.ObservationId), (suspended.Status, suspended.Reason, suspended.ObservationId));
            Assert.False(Assert.Single(await ObservationsAsync(catalog.Product)).IsActive);
            Assert.Empty(Items(await MarketAsync(peer, catalog.Product)));

            // Reinstating the identity re-verifies the same source and reactivates the same observation, once.
            async Task ReinstateAsync(Guid record)
            {
                var item = Assert.Single((await GetAsync(b, "/api/v1/catalog/review/items?limit=100")).EnumerateArray(), row => row.GetProperty("entityId").GetGuid() == record);
                using var reinstated = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/items/{item.GetProperty("id").GetGuid()}/resolve", new { resolution = "Reinstate" });
                Assert.Equal(HttpStatusCode.OK, reinstated.StatusCode);
            }
            // The product alone is not enough: the format of the line is still suspended.
            await ReinstateAsync(catalog.Product);
            Assert.Equal(PriceSourceStatus.PendingIdentity, Assert.Single(await SourcesAsync(receipt.Id)).Status);
            Assert.Empty(Items(await MarketAsync(peer, catalog.Product)));
            await ReinstateAsync(catalog.Format);
            var again = Assert.Single(await SourcesAsync(receipt.Id));
            Assert.Equal((published.Id, PriceSourceStatus.Published, published.ObservationId), (again.Id, again.Status, again.ObservationId));
            Assert.True(Assert.Single(await ObservationsAsync(catalog.Product)).IsActive);
            Assert.Equal(1, (await MarketAsync(peer, catalog.Product)).GetProperty("observationCount").GetInt32());

            // A curator merge makes the merged product non-Verified: its prices are suspended too.
            var target = (await CreatedAsync(b, "/api/v1/catalog/products", new { canonicalName = $"Superstite {sfx}" })).GetProperty("id").GetGuid();
            var detail = await GetAsync(b, $"/api/v1/catalog/products/{catalog.Product}");
            using var merged = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/products/{catalog.Product}/merge",
                new { intoProductId = target, expectedVersion = detail.GetProperty("version").GetInt64(), expectedIntoVersion = 1 });
            Assert.Equal(HttpStatusCode.OK, merged.StatusCode);
            Assert.Equal("IdentitySuspended", Assert.Single(await SourcesAsync(receipt.Id)).Reason);
            Assert.Empty(Items(await MarketAsync(peer, catalog.Product)));
            await AssertInvariantsAsync();
        }
        finally { await DecideAsync(a, "Price", false); await DecideAsync(a, "Catalog", false); }
    }

    [PostgresFact]
    public async Task With_the_automatic_publication_suspended_a_reinstated_identity_republishes_only_owner_entered_amounts()
    {
        // ADR-36 addendum (2026-12-09): the curator's reinstatement is a catalog trigger, never the owner's word on an amount.
        var owner = await factory.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var sfx = Suffix();
        var (chain, store) = await ChainAndStoreAsync(b, sfx);
        await DecideAsync(a, "Catalog", true);
        await DecideAsync(a, "Price", true);
        factory.PricePublication.TrustExtractedAmounts = false;
        try
        {
            using var bundle = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/proposals", new
            {
                items = new object[]
                {
                    new { key = "p", type = "CommercialProduct", name = $"Sospensione {sfx}" },
                    new { key = "f", type = "ProductFormat", productKey = "p", netQuantity = 500m, netUnit = "g", saleUnit = "pz", validFrom = "2026-01-01" }
                }
            });
            Assert.Equal(HttpStatusCode.Created, bundle.StatusCode);
            var bundleId = (await BodyAsync(bundle)).GetProperty("id").GetGuid();
            using var submitted = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundleId}/submit", new { });
            var version = (await BodyAsync(submitted)).GetProperty("version").GetInt64();
            using var approved = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundleId}/approve", new { expectedVersion = version });
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
            var ids = (await BodyAsync(approved)).GetProperty("mappings").EnumerateArray()
                .ToDictionary(row => row.GetProperty("key").GetString()!, row => row.GetProperty("canonicalId").GetGuid());
            var catalog = new Catalog(chain, store, ids["p"], ids["f"], $"Sospensione {sfx}");

            var extracted = await NewReceiptAsync(a, catalog);
            await using (var scope = factory.Services.CreateAsyncScope())
                await scope.ServiceProvider.GetRequiredService<BasketDbContext>().Database.ExecuteSqlAsync(
                    $"UPDATE personal.receipt_line_versions SET amount_association = 'Verified' WHERE snapshot_id = {extracted.Draft} AND NOT is_published");
            var typed = await NewReceiptAsync(a, catalog, "2.00");
            await ConfirmAsync(a, extracted);
            await ConfirmAsync(a, typed);
            Assert.Equal((PriceSourceStatus.PendingReview, "AutomaticPublicationSuspended", (Guid?)null),
                Triple(Assert.Single(await SourcesAsync(extracted.Id))));
            var published = Assert.Single(await SourcesAsync(typed.Id));
            Assert.Equal(PriceSourceStatus.Published, published.Status);
            Assert.Equal(1, (await MarketAsync(peer, catalog.Product)).GetProperty("observationCount").GetInt32());

            await DecideAsync(a, "Catalog", false);
            Assert.All((await SourcesAsync(extracted.Id)).Concat(await SourcesAsync(typed.Id)),
                row => Assert.Equal((PriceSourceStatus.PendingIdentity, "IdentitySuspended"), (row.Status, row.Reason)));
            foreach (var record in new[] { catalog.Product, catalog.Format })
            {
                var item = Assert.Single((await GetAsync(b, "/api/v1/catalog/review/items?limit=100")).EnumerateArray(), row => row.GetProperty("entityId").GetGuid() == record);
                using var reinstated = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/items/{item.GetProperty("id").GetGuid()}/resolve", new { resolution = "Reinstate" });
                Assert.Equal(HttpStatusCode.OK, reinstated.StatusCode);
            }
            Assert.Equal((PriceSourceStatus.PendingReview, "AutomaticPublicationSuspended", (Guid?)null),
                Triple(Assert.Single(await SourcesAsync(extracted.Id))));
            var back = Assert.Single(await SourcesAsync(typed.Id));
            Assert.Equal((PriceSourceStatus.Published, published.ObservationId), (back.Status, back.ObservationId));
            Assert.Single(await ObservationsAsync(catalog.Product));
            Assert.Equal(1, (await MarketAsync(peer, catalog.Product)).GetProperty("observationCount").GetInt32());
            await AssertInvariantsAsync();
        }
        finally
        {
            factory.PricePublication.TrustExtractedAmounts = true;
            await DecideAsync(a, "Price", false); await DecideAsync(a, "Catalog", false);
        }
    }

    private static (PriceSourceStatus, string?, Guid?) Triple(PriceObservationSource source) => (source.Status, source.Reason, source.ObservationId);

    [PostgresFact]
    public async Task Publishing_racing_a_revocation_never_leaves_an_active_observation_without_authorization()
    {
        var owner = await factory.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var catalog = await SetupCatalogAsync(b);
        await DecideAsync(a, "Price", true);
        try
        {
            // Deterministic interleaving: a revocation transaction holds the authorization row (not committed) while A confirms.
            var receipt = await NewReceiptAsync(a, catalog);
            var workspace = owner.WorkspaceId!.Value;
            await using var revoker = new NpgsqlConnection(factory.Connection);
            await revoker.OpenAsync();
            await using var transaction = await revoker.BeginTransactionAsync();
            var current = await ScalarAsync<long>(revoker, transaction, """
                SELECT version FROM personal.contribution_authorizations
                WHERE workspace_id = @w AND type = 'Price' AND scope_id IS NULL AND is_current FOR UPDATE
                """, ("w", workspace));
            await ExecuteAsync(revoker, transaction, """
                UPDATE personal.contribution_authorizations SET is_current = false
                WHERE workspace_id = @w AND type = 'Price' AND scope_id IS NULL AND is_current
                """, ("w", workspace));
            await ExecuteAsync(revoker, transaction, """
                INSERT INTO personal.contribution_authorizations (id, workspace_id, type, scope_id, version, is_current, is_authorized, decided_by_user_id, decided_at, reason)
                VALUES (@id, @w, 'Price', NULL, @v, true, false, @u, now(), 'race')
                """, ("id", Guid.NewGuid()), ("w", workspace), ("v", current + 1), ("u", owner.Id));

            var confirming = ConfirmAsync(a, receipt);
            await WaitForBlockedStatementAsync();
            Assert.False(confirming.IsCompleted);
            await transaction.CommitAsync();
            await confirming;
            var source = Assert.Single(await SourcesAsync(receipt.Id));
            Assert.Equal((PriceSourceStatus.PendingAuthorization, null), (source.Status, source.ObservationId));
            Assert.DoesNotContain(await ObservationsAsync(catalog.Product), row => row.IsActive);
            Assert.Empty(Items(await MarketAsync(peer, catalog.Product)));
            await AssertInvariantsAsync();

            // Real concurrency: whatever the order, the final state has the revocation and no active observation of A.
            for (var round = 0; round < 5; round++)
            {
                await DecideAsync(a, "Price", true);
                var racing = await NewReceiptAsync(a, catalog);
                var confirm = ConfirmAsync(a, racing);
                var revoke = SendAsync(a, HttpMethod.Put, "/api/v1/contributions/Price", new { authorized = false });
                await Task.WhenAll(confirm, revoke);
                using var revokeResponse = await revoke;
                Assert.Equal(HttpStatusCode.OK, revokeResponse.StatusCode);
                Assert.DoesNotContain(await ObservationsAsync(catalog.Product), row => row.IsActive);
                Assert.DoesNotContain(await SourcesAsync(racing.Id), row => row.Status == PriceSourceStatus.Published);
                await AssertInvariantsAsync();
            }
        }
        finally { await DecideAsync(a, "Price", false); }
    }

    [PostgresFact]
    public async Task First_grant_is_visible_to_a_confirmation_that_waits_for_the_workspace_decision()
    {
        var account = IdentityDatabase.TestAccount.Create(withWorkspace: true);
        await factory.SeedAsync(account);
        using var owner = await LoginAsync(account);
        using var curator = await LoginAsync(factory.CuratorMember);
        var catalog = await SetupCatalogAsync(curator);
        var receipt = await NewReceiptAsync(owner, catalog);
        var workspace = account.WorkspaceId!.Value;

        await using var grant = new NpgsqlConnection(factory.Connection);
        await grant.OpenAsync();
        await using var transaction = await grant.BeginTransactionAsync();
        await ExecuteAsync(grant, transaction, "SELECT pg_advisory_xact_lock(hashtextextended(@key, 19))",
            ("key", $"authorization:{workspace:N}:Price"));
        Assert.Equal(0L, await ScalarAsync<long>(grant, transaction, """
            SELECT count(*) FROM personal.contribution_authorizations WHERE workspace_id = @w AND type = 'Price'
            """, ("w", workspace)));

        var confirming = ConfirmAsync(owner, receipt);
        await WaitForBlockedStatementAsync();
        Assert.False(confirming.IsCompleted);
        await ExecuteAsync(grant, transaction, """
            INSERT INTO personal.contribution_authorizations (id, workspace_id, type, version, is_current, is_authorized, decided_by_user_id, decided_at)
            VALUES (@id, @w, 'Price', 1, true, true, @u, now())
            """, ("id", Guid.NewGuid()), ("w", workspace), ("u", account.Id));
        await transaction.CommitAsync();
        await confirming;

        Assert.Equal(PriceSourceStatus.Published, Assert.Single(await SourcesAsync(receipt.Id)).Status);
        Assert.Single(Items(await MarketAsync(curator, catalog.Product)));
        await AssertInvariantsAsync();
    }

    [PostgresFact]
    public async Task Unknown_attribution_and_personal_coupons_give_no_market_value_until_the_discount_is_attributed()
    {
        var owner = await factory.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var catalog = await SetupCatalogAsync(b);
        await DecideAsync(a, "Price", true);
        try
        {
            // Fixture only: seed explicitly attributed economic evidence in the draft before normal confirmation.
            async Task<Receipt> DraftWithDiscountAsync(string attribution)
            {
                var lineInput = new
                {
                    description = catalog.Name, kind = "Product", quantity = "1", saleUnit = "piece", unitPrice = "3.00", lineAmount = "3.00",
                    resolutionChange = true, productId = catalog.Product, formatId = catalog.Format
                };
                var receipt = await CreateReceiptAsync(a, catalog.Store, lineInput, "2.50", "2026-11-30");
                await using var scope = factory.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
                var line = await db.ReceiptLineVersions.IgnoreQueryFilters().SingleAsync(row => row.SnapshotId == receipt.Draft && !row.IsPublished);
                var workspace = owner.WorkspaceId!.Value;
                var fragment = Guid.NewGuid();
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO personal.raw_printed_fragments (id, workspace_id, receipt_id, snapshot_id, is_published, origin, sequence, raw_text, kind)
                    VALUES ({fragment}, {workspace}, {receipt.Id}, {receipt.Draft}, false, 'Manual', 100, 'SCONTO', 'Discount')
                    """);
                await db.Database.ExecuteSqlAsync($"""
                    INSERT INTO personal.economic_components (id, workspace_id, receipt_id, snapshot_id, is_published, primary_source_fragment_id, line_version_id,
                        event_key, kind, signed_amount, inclusion, attribution)
                    VALUES ({Guid.NewGuid()}, {workspace}, {receipt.Id}, {receipt.Draft}, false, {line.ManualSourceFragmentId}, {line.Id},
                        'fixture-base', 'Base', 3.00, 'Counted', 'Unknown'),
                        ({Guid.NewGuid()}, {workspace}, {receipt.Id}, {receipt.Draft}, false, {fragment}, {line.Id},
                        'fixture-discount', 'Discount', -0.50, 'Counted', {attribution})
                    """);
                return receipt;
            }

            var unknownReceipt = await DraftWithDiscountAsync("Unknown");
            await ConfirmAsync(a, unknownReceipt);
            var unknown = Assert.Single(await SourcesAsync(unknownReceipt.Id));
            Assert.Equal((PriceSourceStatus.PendingReview, "AttributionUnknown"), (unknown.Status, unknown.Reason));
            Assert.Empty(await ObservationsAsync(catalog.Product));
            Assert.Empty(Items(await MarketAsync(peer, catalog.Product)));

            // A personal discount is separable: the shelf price is rebuilt (net + discount) and flagged Personal-separated.
            var personalReceipt = await DraftWithDiscountAsync("Personal");
            await ConfirmAsync(a, personalReceipt);
            Assert.Equal(PriceSourceStatus.Published, Assert.Single(await SourcesAsync(personalReceipt.Id)).Status);
            Assert.Equal(PriceSourceStatus.PendingReview, Assert.Single(await SourcesAsync(unknownReceipt.Id)).Status);
            var item = Assert.Single(Items(await MarketAsync(peer, catalog.Product)));
            Assert.Equal(("3.0000", "Personal"), (item.GetProperty("comparableAmount").GetString(), item.GetProperty("promotion").GetString()));
            await AssertInvariantsAsync();
        }
        finally { await DecideAsync(a, "Price", false); }
    }

    [PostgresFact]
    public async Task Market_reads_filter_page_and_order_only_comparable_prices()
    {
        var owner = await factory.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var catalog = await SetupCatalogAsync(b);
        var (otherChain, otherStore) = await ChainAndStoreAsync(b, Suffix());
        await DecideAsync(a, "Price", true);
        try
        {
            await ConfirmAsync(a, await NewReceiptAsync(a, catalog, amount: "3.00", day: "2026-11-28"));
            await ConfirmAsync(a, await NewReceiptAsync(a, catalog with { Store = otherStore, Chain = otherChain }, amount: "2.80", day: "2026-11-29"));
            var all = await MarketAsync(peer, catalog.Product);
            Assert.Equal(["2026-11-29", "2026-11-28"], Dates(all));
            Assert.True(all.GetProperty("comparison").GetProperty("comparable").GetBoolean());
            Assert.All(Items(all), row => Assert.Equal(("400.000000", "g", "Via Prova 1"),
                (row.GetProperty("formatNetQuantity").GetString(), row.GetProperty("formatNetUnit").GetString(),
                row.GetProperty("storeAddress").GetString())));

            // Cheapest first, only because the filtered set is comparable (same product, currency, basis, promo policy).
            Assert.Equal(["7.000000", "7.500000"], Prices(await MarketAsync(peer, catalog.Product, "&order=price")));
            var drained = await MarketAsync(peer, catalog.Product, "&basis=DrainedMass&order=price&limit=1");
            Assert.Equal(2, drained.GetProperty("observationCount").GetInt32());
            var drainedFirst = Assert.Single(Items(drained));
            Assert.Equal(("DrainedMass", "kg", "300.000000", "9.3333333333"), (drainedFirst.GetProperty("basis").GetString(),
                drainedFirst.GetProperty("normalizedUnit").GetString(), drainedFirst.GetProperty("formatDrainedQuantity").GetString(),
                drainedFirst.GetProperty("normalizedPrice").GetString()));
            var drainedNext = await MarketAsync(peer, catalog.Product,
                $"&basis=DrainedMass&order=price&limit=1&cursor={drained.GetProperty("nextCursor").GetString()}");
            Assert.Equal(["10.000000"], Prices(drainedNext));
            Assert.Equal(["2.800000", "3.000000"], Prices(await MarketAsync(peer, catalog.Product, "&basis=Pack&order=price")));
            Assert.Equal(2, (await ObservationsAsync(catalog.Product)).Count);
            Assert.Equal(["2026-11-29"], Dates(await MarketAsync(peer, catalog.Product, $"&storeId={otherStore}")));
            Assert.Equal(["2026-11-28"], Dates(await MarketAsync(peer, catalog.Product, "&to=2026-11-28")));
            Assert.Equal(2, (await MarketAsync(peer, catalog.Product, "&currency=EUR&basis=NetMass&promo=Regular")).GetProperty("observationCount").GetInt32());
            Assert.Empty(Items(await MarketAsync(peer, catalog.Product, "&currency=USD")));
            Assert.Empty(Items(await MarketAsync(peer, catalog.Product, "&promo=GeneralPromotion")));
            Assert.Empty(Items(await MarketAsync(peer, catalog.Product, $"&chainId={Guid.NewGuid()}")));

            // Pagination by cursor, both orders.
            var page = await MarketAsync(peer, catalog.Product, "&limit=1");
            Assert.Equal(2, page.GetProperty("observationCount").GetInt32());
            var cursor = page.GetProperty("nextCursor").GetString()!;
            var second = await MarketAsync(peer, catalog.Product, $"&limit=1&cursor={Uri.EscapeDataString(cursor)}");
            Assert.Equal("2026-11-28", Assert.Single(Items(second)).GetProperty("date").GetString());
            Assert.Equal(JsonValueKind.Null, second.GetProperty("nextCursor").ValueKind);
            var priced = await MarketAsync(peer, catalog.Product, "&limit=1&order=price");
            var pricedNext = await MarketAsync(peer, catalog.Product, $"&limit=1&order=price&cursor={Uri.EscapeDataString(priced.GetProperty("nextCursor").GetString()!)}");
            Assert.Equal(["7.000000", "7.500000"], Prices(priced).Concat(Prices(pricedNext)).ToArray());

            // A pack price (format unknown) is another basis: no price ordering across bases, but each basis stays readable.
            await ConfirmAsync(a, await NewReceiptAsync(a, catalog with { Format = Guid.Empty }, amount: "3.10", day: "2026-11-30"));
            var mixed = await MarketAsync(peer, catalog.Product);
            Assert.False(mixed.GetProperty("comparison").GetProperty("comparable").GetBoolean());
            Assert.Equal("IncompatibleBasis", mixed.GetProperty("comparison").GetProperty("reason").GetString());
            using var notComparable = await peer.Http.GetAsync($"/api/v1/market/prices?productId={catalog.Product}&order=price");
            Assert.Equal(HttpStatusCode.UnprocessableEntity, notComparable.StatusCode);
            Assert.Equal("not_comparable", (await BodyAsync(notComparable)).GetProperty("code").GetString());
            var pack = Assert.Single(Items(await MarketAsync(peer, catalog.Product, "&basis=Pack&quality=PackPrice")));
            Assert.Equal(("3.100000", "PackPrice", "pack"), (pack.GetProperty("normalizedPrice").GetString(), pack.GetProperty("quality").GetString(), pack.GetProperty("normalizedUnit").GetString()));
            Assert.Equal(2, (await MarketAsync(peer, catalog.Product, "&basis=NetMass")).GetProperty("observationCount").GetInt32());
            Assert.Equal(2, (await MarketAsync(peer, catalog.Product, $"&formatId={catalog.Format}&quality=Normalized")).GetProperty("observationCount").GetInt32());
            Assert.Equal(JsonValueKind.Null, Assert.Single(Items(await MarketAsync(peer, catalog.Product, "&quality=PackPrice")))
                .GetProperty("formatNetQuantity").ValueKind);

            // Trend series (same rule as the personal prices): a mass price is one series across formats, a pack price is one series
            // per format, and a pack price without format belongs to no series.
            var bigger = (await CreatedAsync(b, $"/api/v1/catalog/products/{catalog.Product}/formats",
                new { netQuantity = 800m, netUnit = "g", saleUnit = "pz", validFrom = "2026-01-01" })).GetProperty("id").GetGuid();
            await ConfirmAsync(a, await NewReceiptAsync(a, catalog with { Format = bigger }, amount: "5.60", day: "2026-11-27"));
            var mass = Items(await MarketAsync(peer, catalog.Product, "&basis=NetMass"));
            Assert.Equal(3, mass.Length);
            Assert.Single(mass.Select(row => row.GetProperty("seriesKey").GetString()).Distinct());
            Assert.All(mass, row => Assert.Equal("NetMass", row.GetProperty("seriesBasis").GetString()));
            Assert.StartsWith("ps1:", mass[0].GetProperty("seriesKey").GetString());
            var packs = Items(await MarketAsync(peer, catalog.Product, "&basis=Pack"));
            Assert.Equal(4, packs.Length);
            Assert.All(packs, row => Assert.Equal("Pack", row.GetProperty("seriesBasis").GetString()));
            var byFormat = packs.Where(row => row.GetProperty("formatId").ValueKind != JsonValueKind.Null)
                .GroupBy(row => row.GetProperty("formatId").GetGuid())
                .ToDictionary(group => group.Key, group => group.Select(row => row.GetProperty("seriesKey").GetString()).Distinct().ToArray());
            Assert.Equal(2, byFormat.Count);
            Assert.All(byFormat.Values, keys => Assert.NotNull(Assert.Single(keys)));
            Assert.NotEqual(byFormat[catalog.Format][0], byFormat[bigger][0]);
            Assert.Equal(JsonValueKind.Null, Assert.Single(packs, row => row.GetProperty("formatId").ValueKind == JsonValueKind.Null)
                .GetProperty("seriesKey").ValueKind);

            // Validation and access.
            foreach (var bad in new[] { "", "&limit=0", "&limit=101", "&currency=EURO", "&basis=Nope", "&promo=Nope", "&order=Nope",
                "&quality=Nope", "&from=2026-12-01&to=2026-11-01", "&cursor=%25" })
            {
                using var response = await peer.Http.GetAsync(bad == "" ? "/api/v1/market/prices" : $"/api/v1/market/prices?productId={catalog.Product}{bad}");
                Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            }
            using var anonymous = factory.CreateBrowser();
            using var denied = await anonymous.GetAsync($"/api/v1/market/prices?productId={catalog.Product}");
            Assert.Contains(denied.StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });
            await AssertInvariantsAsync();
        }
        finally { await DecideAsync(a, "Price", false); }
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------

    private static JsonElement[] Items(JsonElement market) => market.GetProperty("items").EnumerateArray().ToArray();
    private static string[] Dates(JsonElement market) => Items(market).Select(row => row.GetProperty("date").GetString()!).ToArray();
    private static string[] Prices(JsonElement market) => Items(market).Select(row => row.GetProperty("normalizedPrice").GetString()!).ToArray();

    private static void AssertNoPrivateData(IdentityDatabase.TestAccount owner, string text, Receipt receipt, Guid sourceId, Guid observationId)
    {
        foreach (var secret in new[] { owner.WorkspaceId.ToString()!, owner.Id.ToString(), owner.Email, receipt.Id.ToString(),
                     receipt.Line.ToString(), sourceId.ToString(), observationId.ToString(), "workspace", "actor", "sourceId", "receiptId", "createdAt", "time" })
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<JsonElement> MarketAsync(Client client, Guid product, string query = "")
    {
        using var response = await client.Http.GetAsync($"/api/v1/market/prices?productId={product}{query}");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await BodyAsync(response);
    }

    private async Task<List<PriceObservationSource>> SourcesAsync(Guid receipt)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        return await db.PriceObservationSources.IgnoreQueryFilters().AsNoTracking().Where(row => row.ReceiptId == receipt).OrderBy(row => row.UpdatedAt).ToListAsync();
    }

    private async Task<List<PriceObservation>> ObservationsAsync(Guid product)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        return await db.PriceObservations.AsNoTracking().Where(row => row.ProductId == product).ToListAsync();
    }

    private Task AssertInvariantsAsync() => AssertPriceInvariantsAsync(factory);

    /// <summary>Global invariants of the projection, checked in SQL over the whole database (shared with the diagnostics tests).</summary>
    internal static async Task AssertPriceInvariantsAsync(IdentityDatabase factory)
    {
        await using var connection = new NpgsqlConnection(factory.Connection);
        await connection.OpenAsync();
        Assert.Equal(0L, await ScalarAsync<long>(connection, null, """
            SELECT count(*) FROM pricing.price_observations o WHERE o.is_active AND NOT EXISTS
                (SELECT 1 FROM personal.price_observation_sources s WHERE s.observation_id = o.id AND s.status = 'Published')
            """));
        Assert.Equal(0L, await ScalarAsync<long>(connection, null, """
            SELECT count(*) FROM personal.price_observation_sources s WHERE s.status = 'Published' AND NOT EXISTS
                (SELECT 1 FROM pricing.price_observations o WHERE o.id = s.observation_id AND o.is_active)
            """));
        Assert.Equal(0L, await ScalarAsync<long>(connection, null, """
            SELECT count(*) FROM personal.price_observation_sources s WHERE s.status = 'Published' AND NOT EXISTS
                (SELECT 1 FROM personal.contribution_authorizations a WHERE a.workspace_id = s.workspace_id AND a.type = 'Price'
                    AND a.scope_id IS NULL AND a.is_current AND a.is_authorized AND a.id = s.authorization_id)
            """));
        Assert.Equal(0L, await ScalarAsync<long>(connection, null, """
            SELECT count(*) FROM (SELECT workspace_id, receipt_id, line_identity_id FROM personal.price_observation_sources
                WHERE status = 'Published' GROUP BY 1, 2, 3 HAVING count(*) > 1) d
            """));
        Assert.Equal(0L, await ScalarAsync<long>(connection, null, """
            SELECT count(*) FROM (SELECT observation_id FROM personal.price_observation_sources
                WHERE observation_id IS NOT NULL GROUP BY 1 HAVING count(*) > 1) d
            """));
    }

    private async Task WaitForBlockedStatementAsync()
    {
        await using var probe = new NpgsqlConnection(factory.Connection);
        await probe.OpenAsync();
        for (var attempt = 0; attempt < 150; attempt++)
        {
            if (await ScalarAsync<long>(probe, null, "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") > 0)
                return;
            await Task.Delay(100);
        }
        Assert.Fail("The publication never reached the authorization lock.");
    }

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<(Guid Chain, Guid Store)> ChainAndStoreAsync(Client curator, string sfx)
    {
        var chain = (await CreatedAsync(curator, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena T28 {sfx}", country = "IT" })).GetProperty("id").GetGuid();
        var store = (await CreatedAsync(curator, "/api/v1/catalog/stores", new { chainId = chain, storeCode = "S" + Suffix(), address = "Via Prova 1", city = "Prova" })).GetProperty("id").GetGuid();
        return (chain, store);
    }

    private async Task<Catalog> SetupCatalogAsync(Client curator)
    {
        var sfx = Suffix();
        var (chain, store) = await ChainAndStoreAsync(curator, sfx);
        var name = $"Pelati T28 {sfx}";
        var product = (await CreatedAsync(curator, "/api/v1/catalog/products", new { canonicalName = name })).GetProperty("id").GetGuid();
        var format = (await CreatedAsync(curator, $"/api/v1/catalog/products/{product}/formats",
            new { netQuantity = 400m, netUnit = "g", drainedQuantity = 300m, drainedUnit = "g", saleUnit = "pz", validFrom = "2026-01-01" }))
            .GetProperty("id").GetGuid();
        return new Catalog(chain, store, product, format, name);
    }

    /// <summary>A manual receipt with a line resolved to a verified product (Guid.Empty format = no format).</summary>
    private async Task<Receipt> NewReceiptAsync(Client client, Catalog catalog, string amount = "3.00", string day = "2026-11-30")
    {
        var line = new
        {
            description = catalog.Name, kind = "Product", quantity = "1", saleUnit = "piece", unitPrice = amount, lineAmount = amount,
            resolutionChange = true, productId = (Guid?)catalog.Product, formatId = catalog.Format == Guid.Empty ? (Guid?)null : catalog.Format
        };
        return await CreateReceiptAsync(client, catalog.Store, line, amount, day);
    }

    /// <summary>A manual receipt whose only line is unknown (no catalog identity yet).</summary>
    private Task<Receipt> NewReceiptAsync(Client client, Guid store, string description)
        => CreateReceiptAsync(client, store, new { description, kind = "Product", quantity = "1", saleUnit = "piece", unitPrice = "3.00", lineAmount = "3.00" }, "3.00", "2026-11-30");

    private static async Task<Receipt> CreateReceiptAsync(Client client, Guid store, object line, string total, string day)
    {
        var body = new
        {
            header = new { storeId = store, merchantName = "Synthetic shop", merchantAddress = "Synthetic location", purchaseDate = day, currency = "EUR",
                receiptNumber = Guid.NewGuid().ToString("N"), declaredTotal = total },
            lines = new[] { line }
        };
        using var response = await SendAsync(client, HttpMethod.Post, "/api/v1/receipts", body, key: Guid.NewGuid().ToString("N"));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var created = await BodyAsync(response);
        var receipt = created.GetProperty("receiptId").GetGuid();
        var draft = created.GetProperty("draftId").GetGuid();
        var view = await GetAsync(client, $"/api/v1/receipts/{receipt}/drafts/{draft}");
        return new Receipt(receipt, draft, view.GetProperty("lines")[0].GetProperty("lineIdentityId").GetGuid(), view.GetProperty("draftVersion").GetInt64());
    }

    private static async Task<Confirmed> ConfirmAsync(Client client, Receipt receipt, long? version = null)
    {
        using var response = await SendAsync(client, HttpMethod.Post, $"/api/v1/receipts/{receipt.Id}/drafts/{receipt.Draft}/confirm", new { },
            key: Guid.NewGuid().ToString("N"), version: version ?? receipt.DraftVersion);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var body = await BodyAsync(response);
        return new Confirmed(body.GetProperty("revisionId").GetGuid(), body.GetProperty("receiptVersion").GetInt64());
    }

    private async Task<Client> LoginAsync(IdentityDatabase.TestAccount account)
    {
        var http = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(http, account);
        return new Client(http, await IdentityHttpTests.GetCsrfAsync(http));
    }

    private static async Task<HttpResponseMessage> SendAsync(Client client, HttpMethod method, string url, object payload, string? key = null, long? version = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(payload) };
        request.Headers.Add("X-CSRF-TOKEN", client.Token);
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString("N"));
        if (version is not null) request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return await client.Http.SendAsync(request);
    }

    private static async Task<JsonElement> GetAsync(Client client, string url)
    {
        using var response = await client.Http.GetAsync(url);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await BodyAsync(response);
    }

    private static async Task<JsonElement> CreatedAsync(Client client, string url, object payload)
    {
        using var response = await SendAsync(client, HttpMethod.Post, url, payload);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return await BodyAsync(response);
    }

    private static async Task DecideAsync(Client client, string type, bool authorized)
    {
        using var response = await SendAsync(client, HttpMethod.Put, $"/api/v1/contributions/{type}", new { authorized });
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static Task<JsonElement> BodyAsync(HttpResponseMessage response) => response.Content.ReadFromJsonAsync<JsonElement>();

    private static string Suffix() => Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant();
}
