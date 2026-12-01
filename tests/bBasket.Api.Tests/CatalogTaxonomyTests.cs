using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace bBasket.Api.Tests;

[Collection(nameof(IdentityDatabase))]
public sealed class CatalogTaxonomyTests(IdentityDatabase factory)
{
    private static readonly Guid Alimentari = Guid.Parse("c0000000-0000-4000-8000-000000000001");
    private static readonly Guid Conserve = Guid.Parse("c0000000-0000-4000-8000-000000000011");

    [PostgresFact]
    public async Task Seed_taxonomy_is_global_verified_and_read_identically_by_every_workspace()
    {
        var (curator, curatorToken, user, userToken) = await ClientsAsync();
        using var _ = curator; using var __ = user;
        var treeA = await ReadAsync(user, "/api/v1/catalog/merchandise-categories");
        var treeB = await ReadAsync(curator, "/api/v1/catalog/merchandise-categories");
        Assert.Equal(treeA.GetRawText(), treeB.GetRawText());
        var roots = treeA.EnumerateArray().ToDictionary(row => row.GetProperty("name").GetString()!);
        Assert.True(roots.ContainsKey("Alimentari") && roots.ContainsKey("Non alimentari"));
        var alimentari = roots["Alimentari"];
        Assert.Equal(Alimentari, alimentari.GetProperty("id").GetGuid());
        Assert.Contains(alimentari.GetProperty("children").EnumerateArray(), row => row.GetProperty("id").GetGuid() == Conserve);
        Assert.Equal(9, alimentari.GetProperty("children").GetArrayLength());
        Assert.Equal(2, roots["Non alimentari"].GetProperty("children").GetArrayLength());

        var pelati = await ReadAsync(user, "/api/v1/catalog/merchandise-products?q=pelati");
        var tomato = Assert.Single(pelati.EnumerateArray(), row => row.GetProperty("canonicalName").GetString() == "Pomodori pelati");
        Assert.Equal(Conserve, tomato.GetProperty("categoryId").GetGuid());
        Assert.Equal("PerKg", tomato.GetProperty("preferredComparisonBasis").GetString());
        Assert.Contains("PELATI", tomato.GetProperty("synonyms").EnumerateArray().Select(row => row.GetString()));

        using var denied = await PostAsync(user, "/api/v1/catalog/brands", new { name = "Fixture brand " + Suffix() }, userToken);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var outsider = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(outsider, factory.NoAccess);
        using var noCatalogAccess = await outsider.GetAsync("/api/v1/catalog/merchandise-categories");
        Assert.Equal(HttpStatusCode.Forbidden, noCatalogAccess.StatusCode);
    }

    [PostgresFact]
    public async Task Proposed_taxonomy_is_hidden_from_ordinary_reads_and_the_tree_stays_acyclic_with_unique_siblings()
    {
        var (curator, token, user, _) = await ClientsAsync();
        using var _c = curator; using var _u = user;
        var name = "Nuova categoria " + Suffix();
        var proposed = await CreatedAsync(curator, token, "/api/v1/catalog/merchandise-categories",
            new { parentId = Alimentari, name, status = "Proposed" });
        var id = proposed.GetProperty("id").GetGuid();
        Assert.Equal("Proposed", proposed.GetProperty("status").GetString());

        Assert.DoesNotContain(Children(await ReadAsync(user, "/api/v1/catalog/merchandise-categories")), row => row.GetGuid() == id);
        using var userOptIn = await user.GetAsync("/api/v1/catalog/merchandise-categories?includeProposed=true");
        Assert.Equal(HttpStatusCode.Forbidden, userOptIn.StatusCode);
        Assert.Contains(Children(await ReadAsync(curator, "/api/v1/catalog/merchandise-categories?includeProposed=true")),
            row => row.GetGuid() == id);

        using var sibling = await PostAsync(curator, "/api/v1/catalog/merchandise-categories",
            new { parentId = Alimentari, name = name.ToUpperInvariant() }, token);
        Assert.Equal(HttpStatusCode.Conflict, sibling.StatusCode);
        using var rootDuplicate = await PostAsync(curator, "/api/v1/catalog/merchandise-categories", new { name = " alimentari " }, token);
        Assert.Equal(HttpStatusCode.Conflict, rootDuplicate.StatusCode);
        using var unknownParent = await PostAsync(curator, "/api/v1/catalog/merchandise-categories",
            new { parentId = Guid.NewGuid(), name = "Orfana " + Suffix() }, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknownParent.StatusCode);
        // A Verified child cannot hang under a Proposed parent.
        using var verifiedUnderProposed = await PostAsync(curator, "/api/v1/catalog/merchandise-categories",
            new { parentId = id, name = "Figlia " + Suffix() }, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, verifiedUnderProposed.StatusCode);

        var parent = (await CreatedAsync(curator, token, "/api/v1/catalog/merchandise-categories", new { name = "Ciclo A " + Suffix() }))
            .GetProperty("id").GetGuid();
        var child = (await CreatedAsync(curator, token, "/api/v1/catalog/merchandise-categories", new { parentId = parent, name = "Ciclo B " + Suffix() }))
            .GetProperty("id").GetGuid();
        var grandchild = (await CreatedAsync(curator, token, "/api/v1/catalog/merchandise-categories", new { parentId = child, name = "Ciclo C " + Suffix() }))
            .GetProperty("id").GetGuid();
        foreach (var (moved, target) in new[] { (parent, grandchild), (parent, child), (parent, parent) })
        {
            using var cycle = await PostAsync(curator, $"/api/v1/catalog/merchandise-categories/{moved}/move", new { parentId = target }, token);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, cycle.StatusCode);
            Assert.Equal("category_cycle", (await BodyAsync(cycle)).GetProperty("code").GetString());
        }
        using var legal = await PostAsync(curator, $"/api/v1/catalog/merchandise-categories/{grandchild}/move", new { parentId = Conserve }, token);
        Assert.Equal(HttpStatusCode.OK, legal.StatusCode);
    }

    [PostgresFact]
    public async Task Gtin_is_check_digit_validated_unique_when_verified_and_bound_to_its_own_product_formats()
    {
        var (curator, token, user, userToken) = await ClientsAsync();
        using var _c = curator; using var _u = user;
        var productA = await ProductAsync(curator, token);
        var productB = await ProductAsync(curator, token);
        var formatB = (await CreatedAsync(curator, token, $"/api/v1/catalog/products/{productB}/formats",
            new { netQuantity = 500m, netUnit = "g", saleUnit = "pz" })).GetProperty("id").GetGuid();
        var formatA = (await CreatedAsync(curator, token, $"/api/v1/catalog/products/{productA}/formats",
            new { netQuantity = 400m, netUnit = "g", saleUnit = "pz" })).GetProperty("id").GetGuid();

        var gtin = Gtin(13);
        var broken = gtin[..12] + (gtin[12] == '0' ? '1' : '0');
        using var invalid = await PostAsync(curator, $"/api/v1/catalog/products/{productA}/identifiers", new { gtin = broken }, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Equal("invalid_gtin", (await BodyAsync(invalid)).GetProperty("code").GetString());
        using var letters = await PostAsync(curator, $"/api/v1/catalog/products/{productA}/identifiers", new { gtin = "ABCDEFGHIJKLM" }, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, letters.StatusCode);
        using var userWrite = await PostAsync(user, $"/api/v1/catalog/products/{productA}/identifiers", new { gtin }, userToken);
        Assert.Equal(HttpStatusCode.Forbidden, userWrite.StatusCode);

        var created = await CreatedAsync(curator, token, $"/api/v1/catalog/products/{productA}/identifiers",
            new { gtin = $"{gtin[..4]} {gtin[4..]}", formatId = formatA });
        Assert.Equal("0" + gtin, created.GetProperty("gtin").GetString());
        using var duplicate = await PostAsync(curator, $"/api/v1/catalog/products/{productB}/identifiers", new { gtin }, token);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        // The same GTIN written as GTIN-14 with leading zeros is the same identity.
        using var padded = await PostAsync(curator, $"/api/v1/catalog/products/{productB}/identifiers", new { gtin = "0" + gtin }, token);
        Assert.Equal(HttpStatusCode.Conflict, padded.StatusCode);
        using var proposedDuplicate = await PostAsync(curator, $"/api/v1/catalog/products/{productB}/identifiers",
            new { gtin, status = "Proposed" }, token);
        Assert.Equal(HttpStatusCode.Created, proposedDuplicate.StatusCode);

        using var foreignFormat = await PostAsync(curator, $"/api/v1/catalog/products/{productA}/identifiers",
            new { gtin = Gtin(13), formatId = formatB }, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, foreignFormat.StatusCode);
        Assert.Equal("format_product_mismatch", (await BodyAsync(foreignFormat)).GetProperty("code").GetString());

        var eightDigits = Gtin(8);
        await CreatedAsync(curator, token, $"/api/v1/catalog/products/{productB}/identifiers", new { gtin = eightDigits });
        var lookupA = await ReadAsync(user, $"/api/v1/catalog/identifiers?gtin={gtin}");
        var lookupB = await ReadAsync(curator, $"/api/v1/catalog/identifiers?gtin={gtin}");
        Assert.Equal(lookupA.GetRawText(), lookupB.GetRawText());
        var hit = Assert.Single(lookupA.EnumerateArray());
        Assert.Equal(productA, hit.GetProperty("productId").GetGuid());
        Assert.Equal(formatA, hit.GetProperty("formatId").GetGuid());
        var bySearch = await ReadAsync(user, $"/api/v1/catalog/products?gtin={gtin}");
        Assert.Equal(productA, Assert.Single(bySearch.EnumerateArray()).GetProperty("id").GetGuid());
        var detailA = await ReadAsync(user, $"/api/v1/catalog/products/{productA}");
        var detailB = await ReadAsync(curator, $"/api/v1/catalog/products/{productA}");
        Assert.Equal(detailA.GetRawText(), detailB.GetRawText());
        Assert.Equal(formatA, Assert.Single(detailA.GetProperty("formats").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Single(detailA.GetProperty("identifiers").EnumerateArray());
        // The Proposed duplicate is invisible to ordinary reads of product B.
        Assert.Single((await ReadAsync(user, $"/api/v1/catalog/products/{productB}")).GetProperty("identifiers").EnumerateArray());
    }

    [PostgresFact]
    public async Task A_changed_pack_is_a_new_format_and_the_previous_one_is_only_closed()
    {
        var (curator, token, user, _) = await ClientsAsync();
        using var _c = curator; using var _u = user;
        var product = await ProductAsync(curator, token);
        var url = $"/api/v1/catalog/products/{product}/formats";
        var old = await CreatedAsync(curator, token, url, new
        {
            netQuantity = 400m, netUnit = "g", drainedQuantity = 240.5m, drainedUnit = "g", packCount = 1, saleUnit = "pz",
            validFrom = "2026-01-01"
        });
        var oldId = old.GetProperty("id").GetGuid();
        Assert.Equal(1, old.GetProperty("version").GetInt32());

        using var missingUnit = await PostAsync(curator, token: token, url: url, payload: new { netQuantity = 1m, saleUnit = "pz" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missingUnit.StatusCode);
        using var tooPrecise = await PostAsync(curator, token: token, url: url, payload: new { netQuantity = 1.0000001m, netUnit = "g", saleUnit = "pz" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooPrecise.StatusCode);

        var replacement = await CreatedAsync(curator, token, url, new
        {
            netQuantity = 380m, netUnit = "g", saleUnit = "pz", validFrom = "2026-06-01", supersedesFormatId = oldId
        });
        Assert.Equal(2, replacement.GetProperty("version").GetInt32());
        Assert.NotEqual(oldId, replacement.GetProperty("id").GetGuid());

        var formats = (await ReadAsync(user, $"/api/v1/catalog/products/{product}")).GetProperty("formats").EnumerateArray().ToArray();
        Assert.Equal(2, formats.Length);
        Assert.Equal(400m, formats[0].GetProperty("netQuantity").GetDecimal());
        Assert.Equal(240.5m, formats[0].GetProperty("drainedQuantity").GetDecimal());
        Assert.Equal("2026-06-01", formats[0].GetProperty("validTo").GetString());
        Assert.Equal(380m, formats[1].GetProperty("netQuantity").GetDecimal());
        Assert.Equal(JsonValueKind.Null, formats[1].GetProperty("validTo").ValueKind);

        // The database refuses to rewrite a published pack, even outside the API.
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlAsync(
            $"UPDATE catalog.product_formats SET net_quantity = 1 WHERE id = {oldId}"));
        var row = await db.ProductFormats.AsNoTracking().SingleAsync(format => format.Id == oldId);
        Assert.Equal(400m, row.NetQuantity);

        using var again = await PostAsync(curator, url, new { netQuantity = 350m, netUnit = "g", saleUnit = "pz", validFrom = "2026-09-01", supersedesFormatId = oldId }, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, again.StatusCode);
    }

    [PostgresFact]
    public async Task Retailer_codes_are_chain_scoped_never_gtins_and_verified_mappings_cannot_overlap()
    {
        var (curator, token, user, userToken) = await ClientsAsync();
        using var _c = curator; using var _u = user;
        var chainX = (await CreatedAsync(curator, token, "/api/v1/catalog/retail-chains", new { canonicalName = "Codes X " + Suffix(), country = "IT" })).GetProperty("id").GetGuid();
        var chainY = (await CreatedAsync(curator, token, "/api/v1/catalog/retail-chains", new { canonicalName = "Codes Y " + Suffix(), country = "IT" })).GetProperty("id").GetGuid();
        var storeY = (await CreatedAsync(curator, token, "/api/v1/catalog/stores", new { chainId = chainY, storeCode = "S1", address = "Via Codici 1" })).GetProperty("id").GetGuid();
        var productA = await ProductAsync(curator, token);
        var productB = await ProductAsync(curator, token);
        var formatA = (await CreatedAsync(curator, token, $"/api/v1/catalog/products/{productA}/formats",
            new { netQuantity = 1m, netUnit = "l", saleUnit = "pz" })).GetProperty("id").GetGuid();
        var code = "  ab-123 ";
        const string url = "/api/v1/catalog/retailer-product-codes";

        using var denied = await PostAsync(user, url, new { chainId = chainX, printedCode = code, productId = productA }, userToken);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var inX = await CreatedAsync(curator, token, url, new { chainId = chainX, printedCode = code, productId = productA, formatId = formatA, validFrom = "2026-01-01" });
        Assert.Equal("AB-123", inX.GetProperty("printedCode").GetString());
        var inY = await CreatedAsync(curator, token, url, new { chainId = chainY, printedCode = "AB-123", productId = productB });
        Assert.NotEqual(inX.GetProperty("id").GetGuid(), inY.GetProperty("id").GetGuid());

        using var overlap = await PostAsync(curator, url, new { chainId = chainX, printedCode = "ab-123", productId = productB, validFrom = "2026-03-01" }, token);
        Assert.Equal(HttpStatusCode.Conflict, overlap.StatusCode);
        using var wrongStore = await PostAsync(curator, url, new { chainId = chainX, storeId = storeY, printedCode = "ZZ9", productId = productA }, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongStore.StatusCode);
        Assert.Equal("store_chain_mismatch", (await BodyAsync(wrongStore)).GetProperty("code").GetString());
        using var foreignFormat = await PostAsync(curator, url, new { chainId = chainX, printedCode = "ZZ8", productId = productB, formatId = formatA }, token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, foreignFormat.StatusCode);
        var storeCode = await CreatedAsync(curator, token, url, new { chainId = chainY, storeId = storeY, printedCode = "AB-123", productId = productA });
        Assert.Equal(storeY, storeCode.GetProperty("storeId").GetGuid());

        // Same code with a different meaning once the first mapping is closed is allowed.
        await CreatedAsync(curator, token, url, new { chainId = chainX, printedCode = "CLOSED1", productId = productA, validFrom = "2026-01-01", validTo = "2026-02-01" });
        await CreatedAsync(curator, token, url, new { chainId = chainX, printedCode = "CLOSED1", productId = productB, validFrom = "2026-02-01" });

        var listX = await ReadAsync(user, $"{url}?chainId={chainX}&code=ab-123");
        Assert.Equal(inX.GetProperty("id").GetGuid(), Assert.Single(listX.EnumerateArray()).GetProperty("id").GetGuid());
        var listStore = await ReadAsync(curator, $"{url}?chainId={chainY}&storeId={storeY}&code=AB-123");
        Assert.Equal(2, listStore.GetArrayLength());
        using var noChain = await user.GetAsync($"{url}?code=AB-123");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noChain.StatusCode);
    }

    private async Task<(HttpClient Curator, string CuratorToken, HttpClient User, string UserToken)> ClientsAsync()
    {
        var curator = factory.CreateBrowser();
        var user = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(curator, factory.AccountB);
        await IdentityHttpTests.LoginAsync(user, factory.AccountA);
        return (curator, await IdentityHttpTests.GetCsrfAsync(curator), user, await IdentityHttpTests.GetCsrfAsync(user));
    }

    private static IEnumerable<JsonElement> Children(JsonElement tree)
    {
        foreach (var node in tree.EnumerateArray())
        {
            yield return node.GetProperty("id");
            foreach (var child in Children(node.GetProperty("children"))) yield return child;
        }
    }

    private static async Task<Guid> ProductAsync(HttpClient curator, string token)
        => (await CreatedAsync(curator, token, "/api/v1/catalog/products", new
        {
            canonicalName = "Prodotto sintetico " + Suffix(), merchandiseProductId = Guid.Parse("d0000000-0000-4000-8000-000000000001")
        })).GetProperty("id").GetGuid();

    /// <summary>A random GTIN of the given length with a valid check digit.</summary>
    private static string Gtin(int length)
    {
        var body = string.Concat(Enumerable.Range(0, length - 1).Select(_ => RandomNumberGenerator.GetInt32(10)));
        var sum = body.Select((digit, index) => (digit - '0') * ((length - 1 - index) % 2 == 1 ? 3 : 1)).Sum();
        return body + (10 - sum % 10) % 10;
    }

    private static async Task<JsonElement> CreatedAsync(HttpClient client, string token, string url, object payload)
    {
        using var response = await PostAsync(client, url, payload, token);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await BodyAsync(response);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, object payload, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(payload) };
        request.Headers.Add("X-CSRF-TOKEN", token);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ReadAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await BodyAsync(response);
    }

    private static Task<JsonElement> BodyAsync(HttpResponseMessage response) => response.Content.ReadFromJsonAsync<JsonElement>();
    private static string Suffix() => Guid.NewGuid().ToString("N");
}
