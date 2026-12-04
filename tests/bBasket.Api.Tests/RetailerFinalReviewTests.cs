using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>
/// X4 final backend review decisions (docs/reviews/20261203-X4-final-backend-review.md, B3-fix): prices follow the suspension of a
/// store and of its chain, one "verified store" rule everywhere, the legal entity country on approval, the chain check when the
/// printed merchant name changes, and paged chain search. Same fixture and helpers as the retailer proposal tests; all synthetic.
/// </summary>
public sealed partial class RetailerProposalTests
{
    // ---- R7-M3: suspending a store and its chain withdraws the observed price; both must come back ---------------------

    [PostgresFact]
    public async Task Suspending_a_contributed_store_and_its_chain_withdraws_the_price_until_both_are_reinstated()
    {
        var owner = await Fixture.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var b = await LoginAsync(Fixture.AccountB);
        var sfx = Suffix();
        var name = $"Insegna Prezzo {sfx}";
        var address = $"Via Prezzo {sfx[..3]} 4";
        await DecideAsync(a, "Catalog", true);
        await DecideAsync(a, "Price", true);
        var bundle = await SubmittedAsync(a, Bundle(name, Digits(11), $"PZ-{sfx[..4]}", address));
        using var approved = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle.Id}/approve", new { expectedVersion = bundle.Version });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var ids = (await BodyAsync(approved)).GetProperty("mappings").EnumerateArray()
            .ToDictionary(row => row.GetProperty("key").GetString()!, row => row.GetProperty("canonicalId").GetGuid());
        var (chain, store) = (ids["chain"], ids["store"]);
        // A curator-origin product: only the retailer records depend on the owner's authorization.
        var product = await CreatedIdAsync(b, "/api/v1/catalog/products", new { canonicalName = $"Passata Prezzo {sfx}" });
        var format = await CreatedIdAsync(b, $"/api/v1/catalog/products/{product}/formats",
            new { netQuantity = 700m, netUnit = "g", saleUnit = "pz", validFrom = "2026-01-01" });
        var receipt = await PricedReceiptAsync(a, store, name, address, product, format);

        var published = Assert.Single(await PriceSourcesAsync(receipt));
        Assert.Equal(PriceSourceStatus.Published, published.Status);
        Assert.NotNull(published.ObservationId);
        Assert.True((await ObservationAsync(published.ObservationId!.Value)).IsActive);

        // Revocation suspends chain, legal entity and store: the price is withdrawn in the same commit.
        await DecideAsync(a, "Catalog", false);
        var suspended = Assert.Single(await PriceSourcesAsync(receipt));
        Assert.Equal((PriceSourceStatus.PendingIdentity, "IdentitySuspended", published.ObservationId), (suspended.Status, suspended.Reason, suspended.ObservationId));
        Assert.False((await ObservationAsync(published.ObservationId.Value)).IsActive);
        await MarketPriceTests.AssertPriceInvariantsAsync(Fixture);

        // The store alone is not enough: its chain is still suspended, so the store is not a verified store yet.
        await ResolveItemAsync(b, store);
        Assert.Equal(PriceSourceStatus.PendingIdentity, Assert.Single(await PriceSourcesAsync(receipt)).Status);
        Assert.False((await ObservationAsync(published.ObservationId.Value)).IsActive);
        using (var hidden = await a.Http.GetAsync($"/api/v1/catalog/stores/{store}")) Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);

        // Reinstating the chain re-verifies the same source and reactivates the same observation, once.
        await ResolveItemAsync(b, chain);
        var again = Assert.Single(await PriceSourcesAsync(receipt));
        Assert.Equal((published.Id, PriceSourceStatus.Published, published.ObservationId), (again.Id, again.Status, again.ObservationId));
        Assert.True((await ObservationAsync(published.ObservationId.Value)).IsActive);
        await using (var scope = Fixture.Services.CreateAsyncScope())
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<BasketDbContext>().PriceObservations.AsNoTracking().CountAsync(row => row.ProductId == product));
        await MarketPriceTests.AssertPriceInvariantsAsync(Fixture);
        // No residue in the shared review queue: the legal entity (it does not gate prices) is retired.
        await ResolveItemAsync(b, ids["legal"], "Deprecate");
        await DecideAsync(a, "Price", false);
    }

    // ---- R7-L1 / R8-L2: one "verified store" rule: a store of a suspended chain is unusable everywhere ------------------

    [PostgresFact]
    public async Task A_verified_store_of_a_suspended_chain_is_hidden_from_reads_and_refused_by_draft_and_relink()
    {
        var owner = await Fixture.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var b = await LoginAsync(Fixture.AccountB);
        var sfx = Suffix();
        var chain = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Ferma {sfx}", country = "IT" });
        var street = $"Via Ferma {sfx[..4]} 6";
        var store = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = chain, storeCode = "FM" + sfx[..4], address = street, postalCode = "00100" });
        // Before: every read finds it.
        Assert.Equal(new[] { store }, await StoreSearchIdsAsync(a, $"ferma {sfx[..4]}", chain));
        var receipt = await NewReceiptAsync(a, null, $"Insegna Libera {sfx}", street, null);
        var revision = await ConfirmAsync(a, receipt);

        await using (var scope = Fixture.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<BasketDbContext>().Database
                .ExecuteSqlAsync($"UPDATE catalog.retail_chains SET status = 'Conflicting' WHERE id = {chain}");
        await using (var scope = Fixture.Services.CreateAsyncScope())
        {
            var row = await scope.ServiceProvider.GetRequiredService<BasketDbContext>().Stores.AsNoTracking().SingleAsync(item => item.Id == store);
            Assert.Equal((CatalogStatus.Verified, true), (row.Status, row.IsVerified));
        }

        Assert.Empty(await StoreSearchIdsAsync(a, $"ferma {sfx[..4]}", null));
        using (var read = await a.Http.GetAsync($"/api/v1/catalog/stores/{store}")) Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Empty((await GetAsync(a, $"/api/v1/catalog/stores?chainId={chain}")).EnumerateArray());
        foreach (var lookup in new object[]
                 {
                     new { address = street, country = "IT", postalCode = "00100" },
                     new { chainId = chain, storeCode = "FM" + sfx[..4], address = street, country = "IT" }
                 })
        {
            using var candidates = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/stores/candidates", lookup);
            Assert.Equal(HttpStatusCode.OK, candidates.StatusCode);
            Assert.Empty((await BodyAsync(candidates)).GetProperty("candidates").EnumerateArray());
        }
        var draft = await NewReceiptAsync(a, null, $"Insegna Libera {sfx}", street, null);
        using (var patch = await PatchStoreAsync(a, draft, store, "1"))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, patch.StatusCode);
            Assert.Equal("invalid_receipt_store", (await BodyAsync(patch)).GetProperty("code").GetString());
        }
        using (var preview = await a.Http.GetAsync($"/api/v1/catalog/store-relink-preview?storeId={store}&receiptId={receipt.Receipt}"))
            Assert.False(preview.IsSuccessStatusCode);
        using (var relink = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/store-relink",
                   new { storeId = store, selections = new[] { new { receiptId = receipt.Receipt, expectedRevisionId = revision } } }))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, relink.StatusCode);
            Assert.Equal("invalid_receipt_store", (await BodyAsync(relink)).GetProperty("code").GetString());
        }
    }

    // ---- B3 residual R7-L1: curator aliases, private overrides and retailer codes take only a verified store --------------

    [PostgresFact]
    public async Task Aliases_overrides_and_retailer_codes_refuse_a_suspended_store_or_chain()
    {
        var owner = await Fixture.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var b = await LoginAsync(Fixture.AccountB);
        var sfx = Suffix();
        var chain = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Alias Ferma {sfx}", country = "IT" });
        var store = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = chain, storeCode = "AF" + sfx[..4], address = $"Via Alias {sfx[..4]} 2" });
        var product = await CreatedIdAsync(b, "/api/v1/catalog/products", new { canonicalName = $"Passata Alias {sfx}" });
        var round = 0;
        async Task<HttpResponseMessage[]> PostAllAsync()
        {
            round++;
            return
            [
                await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/aliases",
                    new { chainId = chain, storeId = store, rawExample = $"PASSATA ALIAS {sfx} R{round}", productId = product }),
                await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/aliases/overrides",
                    new { chainId = chain, storeId = store, rawText = $"PASSATA OVERRIDE {sfx} R{round}", productId = product }),
                await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/retailer-product-codes",
                    new { chainId = chain, storeId = store, printedCode = $"AF{sfx[..4]}-{round}", productId = product })
            ];
        }
        async Task AssertAllAsync(HttpStatusCode status, string? code)
        {
            foreach (var response in await PostAllAsync())
                using (response)
                {
                    var body = await response.Content.ReadAsStringAsync();
                    Assert.True(response.StatusCode == status, $"{response.RequestMessage!.RequestUri}: {body}");
                    if (code is not null) Assert.Equal(code, JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
                }
        }
        async Task SqlAsync(FormattableString sql)
        {
            await using var scope = Fixture.Services.CreateAsyncScope();
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<BasketDbContext>().Database.ExecuteSqlAsync(sql));
        }

        // A suspended store of a verified chain: same 422 as a store of another chain (the proposal path already answers so).
        await SqlAsync($"UPDATE catalog.stores SET status = 'Conflicting', is_verified = FALSE WHERE id = {store}");
        await AssertAllAsync(HttpStatusCode.UnprocessableEntity, "store_chain_mismatch");
        // Reinstated, the same requests are accepted.
        await SqlAsync($"UPDATE catalog.stores SET status = 'Verified', is_verified = TRUE WHERE id = {store}");
        await AssertAllAsync(HttpStatusCode.Created, null);
        // A verified store of a suspended chain: the chain itself is refused first.
        await SqlAsync($"UPDATE catalog.retail_chains SET status = 'Conflicting' WHERE id = {chain}");
        await AssertAllAsync(HttpStatusCode.UnprocessableEntity, "unknown_retail_chain");
    }

    // ---- B5 (X4.09 D7): parked records are named by the server whatever their state, for curators only -----------------

    [PostgresFact]
    public async Task Review_items_carry_a_server_label_of_the_suspended_record_for_curators_only()
    {
        var owner = await Fixture.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var b = await LoginAsync(Fixture.AccountB);
        var sfx = Suffix();
        var brand = await CreatedIdAsync(b, "/api/v1/catalog/brands", new { name = $"Marca Sospesa {sfx}" });
        var product = await CreatedIdAsync(b, "/api/v1/catalog/products", new { canonicalName = $"Passata Sospesa {sfx}", brandId = brand, variant = "Classica" });
        var chain = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Sospesa {sfx}", country = "IT" });
        var legal = await CreatedIdAsync(b, "/api/v1/catalog/legal-entities", new { legalName = $"Societa Sospesa {sfx}", country = "IT", vatNumber = Digits(11) });
        var store = await CreatedIdAsync(b, "/api/v1/catalog/stores",
            new { chainId = chain, storeCode = "SS" + sfx[..4], address = $"Via Sospesa {sfx[..4]} 7", postalCode = "00100", city = "Roma" });
        var expected = new Dictionary<Guid, string>
        {
            [product] = $"Passata Sospesa {sfx} · Classica · Marca Sospesa {sfx}",
            [chain] = $"Catena Sospesa {sfx} (IT)",
            [legal] = $"Societa Sospesa {sfx} (IT)",
        };

        // Suspended records parked for review, dated first in the queue (it lists the oldest open items, at most 100).
        var items = new Dictionary<Guid, Guid>();
        await using (var scope = Fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            // The code is stored normalized: the label shows it as stored.
            var code = await db.Stores.AsNoTracking().Where(row => row.Id == store).Select(row => row.VerifiedStoreCode).SingleAsync();
            expected[store] = $"Catena Sospesa {sfx} · Via Sospesa {sfx[..4]} 7, 00100 Roma (codice {code})";
            await db.Database.ExecuteSqlAsync($"""
                UPDATE catalog.commercial_products SET status = 'Conflicting' WHERE id = {product};
                UPDATE catalog.retail_chains SET status = 'Conflicting' WHERE id = {chain};
                UPDATE catalog.retailer_legal_entities SET status = 'Conflicting' WHERE id = {legal};
                UPDATE catalog.stores SET status = 'Conflicting', is_verified = FALSE WHERE id = {store};
                """);
            var created = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
            foreach (var (type, id) in new[] { (ProposalTargetType.CommercialProduct, product), (ProposalTargetType.Store, store),
                         (ProposalTargetType.RetailerLegalEntity, legal), (ProposalTargetType.RetailChain, chain) })
            {
                var item = new CatalogReviewItem
                {
                    Id = Guid.NewGuid(), EntityType = type, EntityId = id, Reason = "SourceRevoked", Status = ReviewItemStatus.Open, CreatedAt = created
                };
                db.CatalogReviewItems.Add(item);
                items[id] = item.Id;
            }
            await db.SaveChangesAsync();
        }
        // The public reads do not return a suspended record: only the review list can name it.
        using (var read = await a.Http.GetAsync($"/api/v1/catalog/stores/{store}")) Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);

        var listed = (await GetAsync(b, "/api/v1/catalog/review/items?limit=100")).EnumerateArray()
            .Where(row => expected.ContainsKey(row.GetProperty("entityId").GetGuid())).ToArray();
        Assert.Equal(4, listed.Length);
        foreach (var row in listed)
        {
            var id = row.GetProperty("entityId").GetGuid();
            Assert.Equal((expected[id], "Conflicting"), (row.GetProperty("recordLabel").GetString(), row.GetProperty("currentRecordStatus").GetString()));
        }

        // Not reachable by a non-curator.
        using (var denied = await a.Http.GetAsync("/api/v1/catalog/review/items"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.DoesNotContain(sfx, await denied.Content.ReadAsStringAsync());
        }

        // The resolution answers with the label too (the record is now Deprecated); the items leave the open queue.
        foreach (var (id, item) in items)
        {
            using var resolved = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/items/{item}/resolve", new { resolution = "Deprecate" },
                Guid.NewGuid().ToString("N"));
            Assert.True(resolved.StatusCode == HttpStatusCode.OK, await resolved.Content.ReadAsStringAsync());
            var view = await BodyAsync(resolved);
            Assert.Equal((expected[id], "Deprecated"), (view.GetProperty("recordLabel").GetString(), view.GetProperty("currentRecordStatus").GetString()));
        }
    }

    // ---- R8-L3: the legal entity of a proposed store operates in the store's country ------------------------------------

    [PostgresFact]
    public async Task Approving_a_store_with_a_legal_entity_of_another_country_is_refused_and_the_review_shows_the_operator()
    {
        var owner = await Fixture.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var b = await LoginAsync(Fixture.AccountB);
        var sfx = Suffix();
        await DecideAsync(a, "Catalog", true);
        var foreign = await CreatedIdAsync(b, "/api/v1/catalog/legal-entities", new { legalName = $"Societe Estera {sfx}", country = "FR", vatNumber = Digits(11) });

        // A legal entity proposed in the same bundle, of another country than the store.
        var proposedVat = Digits(11);
        var mixed = await SubmittedAsync(a,
        [
            new { key = "chain", type = "RetailChain", name = $"Catena Paese {sfx}", country = "IT", aliases = Array.Empty<string>() },
            new { key = "legal", type = "RetailerLegalEntity", name = $"Societe Proposta {sfx}", country = "FR", vatNumber = proposedVat },
            new { key = "store", type = "Store", chainKey = "chain", legalEntityKey = "legal", address = $"Via Paese {sfx[..3]} 1", city = "Roma" }
        ]);
        var review = await GetAsync(b, $"/api/v1/catalog/review/proposal-bundles/{mixed.Id}");
        // Italian descriptions, the store in the client's format (address, CAP city, code), naming its operator.
        var described = review.GetProperty("items").EnumerateArray()
            .ToDictionary(row => row.GetProperty("key").GetString()!, row => row.GetProperty("description").GetString());
        Assert.Equal(new Dictionary<string, string?>
        {
            ["chain"] = $"Catena Paese {sfx} (IT)",
            ["legal"] = $"Societe Proposta {sfx} (FR) · P. IVA {proposedVat}",
            ["store"] = $"Via Paese {sfx[..3]} 1, Roma · gestito da Societe Proposta {sfx} (FR) · P. IVA {proposedVat}"
        }, described);
        using (var refused = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{mixed.Id}/approve", new { expectedVersion = mixed.Version }))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            var problem = await BodyAsync(refused);
            Assert.Equal(("legal_entity_country_mismatch", "store"), (problem.GetProperty("code").GetString(), problem.GetProperty("key").GetString()));
        }

        // An existing legal entity of another country, referenced by id: refused too, and the review names it.
        var existing = await SubmittedAsync(a,
        [
            new { key = "chain", type = "RetailChain", name = $"Catena Estera {sfx}", country = "IT", aliases = Array.Empty<string>() },
            new { key = "store", type = "Store", chainKey = "chain", legalEntityId = foreign, address = $"Via Estera {sfx[..3]} 2", city = "Roma" }
        ]);
        var existingReview = await GetAsync(b, $"/api/v1/catalog/review/proposal-bundles/{existing.Id}");
        Assert.Contains($"gestito da Societe Estera {sfx} (FR) · P. IVA ",
            Assert.Single(existingReview.GetProperty("items").EnumerateArray(), row => row.GetProperty("key").GetString() == "store").GetProperty("description").GetString());
        using (var refused = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{existing.Id}/approve", new { expectedVersion = existing.Version }))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            Assert.Equal("legal_entity_country_mismatch", (await BodyAsync(refused)).GetProperty("code").GetString());
        }
        await using (var scope = Fixture.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            Assert.False(await db.Stores.AsNoTracking().AnyAsync(row => row.LegalEntityId == foreign));
            Assert.False(await db.RetailChains.AsNoTracking().AnyAsync(row => row.CanonicalName == $"Catena Paese {sfx}" || row.CanonicalName == $"Catena Estera {sfx}"));
        }
    }

    // ---- R8-I2: changing the printed merchant name re-checks the chain of the store already set ------------------------

    [PostgresFact]
    public async Task Changing_the_merchant_name_to_another_known_chain_while_a_store_is_set_is_refused()
    {
        var owner = await Fixture.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        using var b = await LoginAsync(Fixture.AccountB);
        var sfx = Suffix();
        var one = await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Nome Uno {sfx}", country = "IT" });
        await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Nome Due {sfx}", country = "IT" });
        var store = await CreatedIdAsync(b, "/api/v1/catalog/stores", new { chainId = one, address = $"Via Nome {sfx[..3]} 1" });
        var receipt = await NewReceiptAsync(a, store, $"Catena Nome Uno {sfx}", $"Via Nome {sfx[..3]} 1", null);

        // The name of another verified chain with the store kept: refused, nothing changes.
        using (var wrong = await PatchMerchantAsync(a, receipt, $"CATENA NOME DUE {sfx}", "1"))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
            Assert.Equal("store_chain_mismatch", (await BodyAsync(wrong)).GetProperty("code").GetString());
        }
        var unchanged = (await GetAsync(a, $"/api/v1/receipts/{receipt.Receipt}/drafts/{receipt.Draft}")).GetProperty("header");
        Assert.Equal(($"Catena Nome Uno {sfx}", store), (unchanged.GetProperty("merchantName").GetString(), unchanged.GetProperty("storeId").GetGuid()));
        // Another spelling of the same chain, or a name of no known chain, keeps the store.
        using (var same = await PatchMerchantAsync(a, receipt, $"catena nome uno {sfx}", "1")) Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        using (var unknown = await PatchMerchantAsync(a, receipt, $"Insegna Ignota {sfx}", "2")) Assert.Equal(HttpStatusCode.OK, unknown.StatusCode);
        Assert.Equal(store, (await GetAsync(a, $"/api/v1/receipts/{receipt.Receipt}/drafts/{receipt.Draft}")).GetProperty("header").GetProperty("storeId").GetGuid());
    }

    // ---- R9-M2: retail chains are paged with a cursor, like the store search --------------------------------------------

    [PostgresFact]
    public async Task Retail_chains_are_searched_with_keyset_paging_beyond_one_page()
    {
        using var a = await LoginAsync(Fixture.AccountA);
        using var b = await LoginAsync(Fixture.AccountB);
        var sfx = Suffix();
        var created = new List<Guid>();
        foreach (var index in new[] { "A", "B", "C" })
            created.Add(await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Pagina {sfx} {index}", country = "IT" }));
        await CreatedIdAsync(b, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena Pagina {sfx} D", country = "FR" });

        var seen = new List<Guid>();
        string? cursor = null;
        var pages = 0;
        do
        {
            using var response = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/retail-chains/search", new { q = $"Catena Pagina {sfx}", country = "IT", cursor, limit = 2 });
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            var page = await BodyAsync(response);
            var items = page.GetProperty("items").EnumerateArray().ToArray();
            Assert.InRange(items.Length, 1, 2);
            Assert.All(items, row => Assert.Equal("IT", row.GetProperty("country").GetString()));
            seen.AddRange(items.Select(row => row.GetProperty("id").GetGuid()));
            cursor = page.GetProperty("nextCursor").GetString();
            pages++;
        }
        while (cursor is not null && pages < 10);
        Assert.Equal(2, pages);
        Assert.Equal(created, seen);

        foreach (var (body, code) in new (object, string)[]
                 {
                     (new { q = "Catena", cursor = "not-a-cursor" }, "invalid_cursor"), (new { q = "Catena", limit = 101 }, "invalid_limit"),
                     (new { q = "Catena", country = "ITA" }, "invalid_country")
                 })
        {
            using var bad = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/retail-chains/search", body);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
            Assert.Equal(code, (await BodyAsync(bad)).GetProperty("code").GetString());
        }
        using (var unknownMember = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/retail-chains/search", new { q = "Catena", name = "x" }))
            Assert.Equal(HttpStatusCode.BadRequest, unknownMember.StatusCode);
        // The released GET list keeps its shape (first page only).
        Assert.Equal(3, (await GetAsync(a, $"/api/v1/catalog/retail-chains?q={Uri.EscapeDataString($"Catena Pagina {sfx}")}&country=IT")).GetArrayLength());
    }

    // ---- R8-L4 / B3 N1: the command the store search endpoint emits is served by the trigram index of the search column ---

    [PostgresFact]
    public async Task The_store_search_endpoint_emits_a_search_text_predicate_served_by_the_trigram_index()
    {
        var owner = await Fixture.NewOwnerAsync();
        using var a = await LoginAsync(owner);
        // Two 3+ letter words, letters only (no civic folding), unique to this test so its command is told apart from any other.
        var marker = string.Concat(Suffix().Select(c => (char)('k' + Convert.ToInt32(c.ToString(), 16))));
        using var capture = new SearchCommandCapture(marker);
        Npgsql.NpgsqlCommand? command = null;
        // EF re-reads whether a diagnostic listener is enabled at most once per second: retry until the command is seen.
        for (var attempt = 0; attempt < 5 && command is null; attempt++)
        {
            if (attempt > 0) await Task.Delay(TimeSpan.FromMilliseconds(1100));
            Assert.Empty(await StoreSearchIdsAsync(a, $"cerca {marker}", null));
            command = capture.Last;
        }
        Assert.NotNull(command);

        // The predicate is on the single search column, once per query word ...
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(command.CommandText, @"\bsearch_text\b""?\s+LIKE\s",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count);
        // ... and the command, as sent with its parameters, is answerable from ix_stores_search_text_trgm. The test table is tiny, so
        // every way to read the stores except a bitmap index scan with an index condition is disabled for this transaction only: the
        // plan then reads the stores through the search index or not at all (a disabled scan, and the assertion fails).
        await using var connection = new Npgsql.NpgsqlConnection(Fixture.Connection);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        foreach (var setting in new[] { "enable_seqscan", "enable_indexscan", "enable_indexonlyscan" })
            await using (var off = new Npgsql.NpgsqlCommand($"SET LOCAL {setting} = off", connection, transaction)) await off.ExecuteNonQueryAsync();
        await using var explain = new Npgsql.NpgsqlCommand("EXPLAIN " + command.CommandText, connection, transaction);
        foreach (Npgsql.NpgsqlParameter parameter in command.Parameters) explain.Parameters.Add(parameter.Clone());
        var plan = new List<string>();
        await using (var reader = await explain.ExecuteReaderAsync())
            while (await reader.ReadAsync()) plan.Add(reader.GetString(0));
        var text = string.Join('\n', plan);
        Assert.Contains("ix_stores_search_text_trgm", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Seq Scan on stores", text, StringComparison.Ordinal);
    }

    /// <summary>
    /// Copies the store search commands EF executes (DiagnosticListener "Microsoft.EntityFrameworkCore", CommandExecuting event) whose
    /// parameters carry <c>marker</c>: the SQL text and parameters exactly as the endpoint sends them.
    /// </summary>
    private sealed class SearchCommandCapture : IObserver<System.Diagnostics.DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private static readonly string Executing = Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuting.Name!;
        private readonly string marker;
        private readonly List<IDisposable> subscriptions = [];
        private readonly object gate = new();
        private Npgsql.NpgsqlCommand? last;

        public SearchCommandCapture(string marker)
        {
            this.marker = marker;
            subscriptions.Add(System.Diagnostics.DiagnosticListener.AllListeners.Subscribe(this));
        }

        public Npgsql.NpgsqlCommand? Last { get { lock (gate) return last; } }

        public void OnNext(System.Diagnostics.DiagnosticListener listener)
        {
            if (listener.Name != Microsoft.EntityFrameworkCore.DbLoggerCategory.Name) return;
            lock (gate) subscriptions.Add(listener.Subscribe(this, name => name == Executing));
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (value.Key != Executing || value.Value is not Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData { Command: Npgsql.NpgsqlCommand sent } ||
                !sent.CommandText.Contains("search_text", StringComparison.Ordinal) ||
                !sent.Parameters.Cast<Npgsql.NpgsqlParameter>().Any(row => row.Value is string pattern && pattern.Contains(marker, StringComparison.OrdinalIgnoreCase)))
                return;
            var copy = new Npgsql.NpgsqlCommand(sent.CommandText);
            foreach (Npgsql.NpgsqlParameter parameter in sent.Parameters) copy.Parameters.Add(parameter.Clone());
            lock (gate) last = copy;
        }

        public void OnCompleted() { }
        public void OnError(Exception error) { }

        public void Dispose()
        {
            lock (gate) foreach (var subscription in subscriptions) subscription.Dispose();
        }
    }

    // ---- Helpers ------------------------------------------------------------------------------------------------

    private static async Task<Guid[]> StoreSearchIdsAsync(Client client, string q, Guid? chainId)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/v1/catalog/stores/search", new { q, chainId });
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await BodyAsync(response)).GetProperty("items").EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToArray();
    }

    private static async Task<HttpResponseMessage> PatchMerchantAsync(Client client, NewReceipt receipt, string merchant, string version)
    {
        var draft = await GetAsync(client, $"/api/v1/receipts/{receipt.Receipt}/drafts/{receipt.Draft}");
        var header = JsonSerializer.SerializeToNode(draft.GetProperty("header"))!.AsObject();
        header["merchantName"] = merchant;
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/v1/receipts/{receipt.Receipt}/drafts/{receipt.Draft}")
            { Content = JsonContent.Create(new { header }) };
        request.Headers.Add("X-CSRF-TOKEN", client.Token);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return await client.Http.SendAsync(request);
    }

    /// <summary>A confirmed manual receipt at a verified store with one line resolved to a verified product and format.</summary>
    private static async Task<Guid> PricedReceiptAsync(Client client, Guid store, string merchant, string address, Guid product, Guid format)
    {
        var body = new
        {
            header = new { storeId = store, merchantName = merchant, merchantAddress = address, purchaseDate = "2026-11-30", currency = "EUR",
                receiptNumber = Guid.NewGuid().ToString("N"), declaredTotal = "1.80" },
            lines = new[]
            {
                new { description = "Passata sintetica", kind = "Product", quantity = "1", saleUnit = "piece", unitPrice = "1.80", lineAmount = "1.80",
                    resolutionChange = true, productId = product, formatId = format }
            }
        };
        using var response = await SendAsync(client, HttpMethod.Post, "/api/v1/receipts", body, Guid.NewGuid().ToString("N"));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var created = await BodyAsync(response);
        var receipt = new NewReceipt(created.GetProperty("receiptId").GetGuid(), created.GetProperty("draftId").GetGuid(), Guid.Empty);
        await ConfirmAsync(client, receipt);
        return receipt.Receipt;
    }

    /// <summary>Resolves the open review item of a record (looked up directly: the shared queue lists the oldest items first).</summary>
    private async Task ResolveItemAsync(Client curator, Guid record, string resolution = "Reinstate")
    {
        Guid item;
        await using (var scope = Fixture.Services.CreateAsyncScope())
            item = await scope.ServiceProvider.GetRequiredService<BasketDbContext>().CatalogReviewItems.AsNoTracking()
                .Where(row => row.EntityId == record && row.Status == ReviewItemStatus.Open).Select(row => row.Id).SingleAsync();
        using var resolved = await SendAsync(curator, HttpMethod.Post, $"/api/v1/catalog/review/items/{item}/resolve", new { resolution });
        Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
    }

    private async Task<List<PriceObservationSource>> PriceSourcesAsync(Guid receipt)
    {
        await using var scope = Fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<BasketDbContext>().PriceObservationSources.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.ReceiptId == receipt).ToListAsync();
    }

    private async Task<PriceObservation> ObservationAsync(Guid id)
    {
        await using var scope = Fixture.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<BasketDbContext>().PriceObservations.AsNoTracking().SingleAsync(row => row.Id == id);
    }
}
