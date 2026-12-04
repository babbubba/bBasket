using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace bBasket.Api.Tests;

[Collection(nameof(IdentityDatabase))]
public sealed class RetailerCatalogTests(IdentityDatabase factory)
{
    [PostgresFact]
    public async Task Global_retailer_writes_require_the_curator_grant_and_reads_are_shared()
    {
        using var user = factory.CreateBrowser();
        using var curator = factory.CreateBrowser();
        using var outsider = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(user, factory.AccountA);
        await IdentityHttpTests.LoginAsync(curator, factory.AccountB);
        await IdentityHttpTests.LoginAsync(outsider, factory.NoAccess);
        var userToken = await IdentityHttpTests.GetCsrfAsync(user);
        var curatorToken = await IdentityHttpTests.GetCsrfAsync(curator);

        var chain = new { canonicalName = "Synthetic Market " + Suffix(), country = "IT", aliases = new[] { "Synth Mkt" } };
        using var denied = await PostAsync(user, "/api/v1/catalog/retail-chains", chain, userToken);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var deniedStore = await PostAsync(user, "/api/v1/catalog/stores",
            new { chainId = Guid.NewGuid(), address = "Fixture road 1" }, userToken);
        Assert.Equal(HttpStatusCode.Forbidden, deniedStore.StatusCode);

        using var created = await PostAsync(curator, "/api/v1/catalog/retail-chains", chain, curatorToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var chainId = (await BodyAsync(created)).GetProperty("id").GetGuid();
        var shared = await ReadAsync(user, $"/api/v1/catalog/retail-chains/{chainId}");
        Assert.Equal("SYNTH MKT", shared.GetProperty("aliases")[0].GetString());
        var byAlias = await ReadAsync(user, "/api/v1/catalog/retail-chains?q=synth%20mkt");
        Assert.Contains(byAlias.EnumerateArray(), row => row.GetProperty("id").GetGuid() == chainId);
        using var noCatalogAccess = await outsider.GetAsync($"/api/v1/catalog/retail-chains/{chainId}");
        Assert.Equal(HttpStatusCode.Forbidden, noCatalogAccess.StatusCode);
    }

    [PostgresFact]
    public async Task Vat_never_identifies_a_store_codes_are_chain_scoped_and_lookup_only_returns_candidates()
    {
        using var curator = factory.CreateBrowser();
        using var user = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(curator, factory.AccountB);
        await IdentityHttpTests.LoginAsync(user, factory.AccountA);
        var curatorToken = await IdentityHttpTests.GetCsrfAsync(curator);
        var userToken = await IdentityHttpTests.GetCsrfAsync(user);

        var vat = string.Concat(Enumerable.Range(0, 11).Select(_ => RandomNumberGenerator.GetInt32(10)));
        var legal = await CreatedAsync(curator, curatorToken, "/api/v1/catalog/legal-entities",
            new { legalName = "Synthetic Retail S.p.A.", country = "IT", vatNumber = "IT " + vat });
        Assert.Equal(vat, legal.GetProperty("vatNumber").GetString());
        using var duplicateVat = await PostAsync(curator, "/api/v1/catalog/legal-entities",
            new { legalName = "Same company other spelling", country = "it", vatNumber = vat }, curatorToken);
        Assert.Equal(HttpStatusCode.Conflict, duplicateVat.StatusCode);
        var legalId = legal.GetProperty("id").GetGuid();

        var chainX = (await CreatedAsync(curator, curatorToken, "/api/v1/catalog/retail-chains",
            new { canonicalName = "Chain X " + Suffix(), country = "IT" })).GetProperty("id").GetGuid();
        var chainY = (await CreatedAsync(curator, curatorToken, "/api/v1/catalog/retail-chains",
            new { canonicalName = "Chain Y " + Suffix(), country = "IT" })).GetProperty("id").GetGuid();
        var storeX = await StoreAsync(curator, curatorToken, chainX, legalId, "042", "Via Fixture 1");
        var storeY = await StoreAsync(curator, curatorToken, chainY, legalId, "042", "Piazza Fixture 3");
        Assert.NotEqual(storeX, storeY);
        Assert.Equal("IT", (await ReadAsync(user, $"/api/v1/catalog/stores/{storeY}")).GetProperty("country").GetString());
        using var sameCodeSameChain = await PostAsync(curator, "/api/v1/catalog/stores",
            new { chainId = chainX, storeCode = " 042 ", address = "Elsewhere 9" }, curatorToken);
        Assert.Equal(HttpStatusCode.Conflict, sameCodeSameChain.StatusCode);
        // The same address key in the same chain and postal code is the same store; another postal code is another place.
        using var duplicateAddress = await PostAsync(curator, "/api/v1/catalog/stores",
            new { chainId = chainX, storeCode = (string?)null, address = "via fixture, 1", postalCode = "00100" }, curatorToken);
        Assert.Equal(HttpStatusCode.Conflict, duplicateAddress.StatusCode);
        var sameAddress = (await CreatedAsync(curator, curatorToken, "/api/v1/catalog/stores",
            new { chainId = chainX, legalEntityId = legalId, address = "V. Fixture, 1", city = "Fixture city", postalCode = "00200" })).GetProperty("id").GetGuid();

        var vatOnly = await CandidatesAsync(user, userToken, new { country = "IT", vatNumber = vat });
        Assert.Empty(vatOnly.GetProperty("candidates").EnumerateArray());
        Assert.Equal(legalId, vatOnly.GetProperty("legalEntity").GetProperty("id").GetGuid());
        var vatWithChain = await CandidatesAsync(user, userToken, new { chainId = chainX, vatNumber = vat });
        Assert.Empty(vatWithChain.GetProperty("candidates").EnumerateArray());

        var codeX = await CandidatesAsync(user, userToken, new { chainId = chainX, storeCode = "042" });
        var onlyX = Assert.Single(codeX.GetProperty("candidates").EnumerateArray());
        Assert.Equal(storeX, onlyX.GetProperty("store").GetProperty("id").GetGuid());
        Assert.Equal("StoreCode", Assert.Single(onlyX.GetProperty("matches").EnumerateArray()).GetString());
        var codeY = await CandidatesAsync(user, userToken, new { chainId = chainY, storeCode = "042" });
        Assert.Equal(storeY, Assert.Single(codeY.GetProperty("candidates").EnumerateArray())
            .GetProperty("store").GetProperty("id").GetGuid());
        var codeWithoutChain = await CandidatesAsync(user, userToken, new { country = "IT", storeCode = "042" });
        Assert.Empty(codeWithoutChain.GetProperty("candidates").EnumerateArray());

        var ambiguous = await CandidatesAsync(user, userToken, new { chainId = chainX, address = "VIA FIXTURE 1" });
        Assert.Equal(new[] { storeX, sameAddress }.Order(), ambiguous.GetProperty("candidates").EnumerateArray()
            .Select(row => row.GetProperty("store").GetProperty("id").GetGuid()).Order());

        // The receipt keeps its printed merchant snapshot and stays storeless: lookup never assigns a store.
        var header = new
        {
            merchantName = "SYNTHETIC RETAIL", merchantAddress = "Via Fixture 1", merchantVatNumber = "IT" + vat,
            purchaseDate = "2026-11-30", currency = "EUR", receiptNumber = Suffix(), declaredTotal = "1.00"
        };
        using var receipt = await PostAsync(user, "/api/v1/receipts", new
        {
            header, lines = new[] { new { description = "Fixture", kind = "Product", quantity = "1", saleUnit = "piece",
                unitPrice = "1.00", lineAmount = "1.00" } }
        }, userToken);
        Assert.Equal(HttpStatusCode.Created, receipt.StatusCode);
        var createdReceipt = await BodyAsync(receipt);
        var draftUrl = $"/api/v1/receipts/{createdReceipt.GetProperty("receiptId").GetGuid()}/drafts/{createdReceipt.GetProperty("draftId").GetGuid()}";
        await CandidatesAsync(user, userToken, new { chainId = chainX, storeCode = "042", address = header.merchantAddress });
        var draft = await ReadAsync(user, draftUrl);
        var snapshot = draft.GetProperty("header");
        Assert.Equal(JsonValueKind.Null, snapshot.GetProperty("storeId").ValueKind);
        Assert.Equal(header.merchantName, snapshot.GetProperty("merchantName").GetString());
        Assert.Equal(header.merchantAddress, snapshot.GetProperty("merchantAddress").GetString());
        Assert.Equal(header.merchantVatNumber, snapshot.GetProperty("merchantVatNumber").GetString());

        using var unknownStore = await PatchHeaderAsync(user, draftUrl, header, Guid.NewGuid(), userToken, "1");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknownStore.StatusCode);
        using var chosen = await PatchHeaderAsync(user, draftUrl, header, storeY, userToken, "1");
        Assert.Equal(HttpStatusCode.OK, chosen.StatusCode);
        var chosenHeader = (await BodyAsync(chosen)).GetProperty("header");
        Assert.Equal(storeY, chosenHeader.GetProperty("storeId").GetGuid());
        Assert.Equal(header.merchantAddress, chosenHeader.GetProperty("merchantAddress").GetString());
        using var cleared = await PatchHeaderAsync(user, draftUrl, header, null, userToken, "2");
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);

        using var confirm = await PostAsync(user, draftUrl + "/confirm", new { }, userToken, "3");
        Assert.Equal(HttpStatusCode.Created, confirm.StatusCode);
        var revision = await ReadAsync(user, confirm.Headers.Location!.OriginalString);
        Assert.Equal(JsonValueKind.Null, revision.GetProperty("header").GetProperty("storeId").ValueKind);
    }

    private static async Task<Guid> StoreAsync(HttpClient client, string token, Guid chainId, Guid legalId, string? code, string address)
        => (await CreatedAsync(client, token, "/api/v1/catalog/stores",
            new { chainId, legalEntityId = legalId, storeCode = code, address, city = "Fixture city", postalCode = "00100" }))
            .GetProperty("id").GetGuid();

    private static async Task<JsonElement> CreatedAsync(HttpClient client, string token, string url, object payload)
    {
        using var response = await PostAsync(client, url, payload, token);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await BodyAsync(response);
    }

    private static async Task<JsonElement> CandidatesAsync(HttpClient client, string token, object query)
    {
        using var response = await PostAsync(client, "/api/v1/catalog/stores/candidates", query, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await BodyAsync(response);
    }

    private static Task<HttpResponseMessage> PatchHeaderAsync(HttpClient client, string url, object header, Guid? storeId,
        string token, string version)
    {
        var json = JsonSerializer.SerializeToNode(header, JsonSerializerOptions.Web)!.AsObject();
        json["storeId"] = storeId;
        return PostAsync(client, url, new { header = json }, token, version, HttpMethod.Patch);
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, object payload, string token,
        string? version = null, HttpMethod? method = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, url) { Content = JsonContent.Create(payload) };
        request.Headers.Add("X-CSRF-TOKEN", token);
        request.Headers.Add("Idempotency-Key", Suffix());
        if (version is not null) request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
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
