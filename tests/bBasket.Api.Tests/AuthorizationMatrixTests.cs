using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using bBasket.Api.Security;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Storage;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>
/// T34 authorization matrix. The routes are enumerated from the live endpoint data source, so a new endpoint cannot be
/// added without being classified here: every private route must answer 401 to an anonymous caller, 403 to a principal
/// that lacks the route's policy, and 404 (never the resource) to a member of another workspace.
/// Uses accounts created by this class only, so the order of other tests in the collection does not matter.
/// </summary>
[Collection(nameof(IdentityDatabase))]
public sealed class AuthorizationMatrixTests(IdentityDatabase factory)
{
    /// <summary>The only routes that may answer without a session.</summary>
    private static readonly string[] PublicRoutes =
    [
        "GET /api/v1/health", "GET /api/v1/ready", "GET /api/v1/auth/csrf", "POST /api/v1/auth/session"
    ];

    /// <summary>Policies the matrix knows how to exercise. A new policy must be added here deliberately.</summary>
    private static readonly string[] KnownPolicies =
    [
        BasketPolicies.Session, BasketPolicies.Workspace, BasketPolicies.CatalogRead, BasketPolicies.CatalogCurator,
        BasketPolicies.AiConfigurationAdmin
    ];

    [PostgresFact]
    public void Every_mapped_route_is_either_deliberately_public_or_protected_by_a_known_policy()
    {
        var routes = Routes();
        Assert.True(routes.Count >= 90, $"Only {routes.Count} API routes were enumerated; the endpoint data source is incomplete.");

        var anonymous = routes.Where(route => route.AllowAnonymous).Select(route => route.Key).Order().ToArray();
        Assert.Equal(PublicRoutes.Order().ToArray(), anonymous);

        foreach (var route in routes.Where(route => !route.AllowAnonymous))
        {
            Assert.True(route.Authorized, $"{route.Key} has no authorization metadata.");
            Assert.All(route.Policies, policy => Assert.Contains(policy, KnownPolicies));
        }

        // Session end is the only route that accepts any authenticated session (it must work for a revoked workspace too).
        Assert.Equal(["DELETE /api/v1/auth/session"],
            routes.Where(route => !route.AllowAnonymous && route.Policies.Length == 0).Select(route => route.Key).ToArray());

        // Everything outside /api/v1 is the Development-only OpenAPI document; nothing else may be mapped.
        var others = EndpointRoutes().Where(route => !route.Pattern.StartsWith("api/v1", StringComparison.OrdinalIgnoreCase))
            .Select(route => route.Pattern).Distinct().ToArray();
        Assert.All(others, pattern => Assert.StartsWith("openapi/", pattern, StringComparison.OrdinalIgnoreCase));
    }

    [PostgresFact]
    public async Task Anonymous_callers_get_401_with_no_store_on_every_private_route()
    {
        using var anonymous = factory.CreateBrowser();
        var failures = new List<string>();
        var count = 0;
        foreach (var route in Routes().Where(route => !route.AllowAnonymous))
        {
            using var response = await SendAsync(anonymous, route);
            count++;
            if (response.StatusCode != HttpStatusCode.Unauthorized) failures.Add($"{route.Key} -> {(int)response.StatusCode}");
            else if (response.Headers.CacheControl is not { NoStore: true, Private: true })
                failures.Add($"{route.Key} -> 401 without private,no-store");
            if (response.Headers.Location is not null) failures.Add($"{route.Key} -> redirect");
        }

        Assert.True(count >= 86, $"Only {count} private routes were probed.");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));

        // The public set really is public, and still minimal.
        foreach (var path in new[] { "/api/v1/health", "/api/v1/ready", "/api/v1/auth/csrf" })
        {
            using var response = await anonymous.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("version", body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("connection", body, StringComparison.OrdinalIgnoreCase);
        }
    }

    [PostgresFact]
    public async Task Principals_without_the_route_policy_get_403_and_unsafe_methods_need_csrf()
    {
        var member = await NewClientAsync(workspace: true);
        var curator = await NewClientAsync(workspace: true, AccountCapability.CatalogCurator);
        var adminOnly = await NewClientAsync(workspace: false, AccountCapability.AiConfigurationAdmin);
        var nobody = await NewClientAsync(workspace: false);
        try
        {
            var failures = new List<string>();
            foreach (var route in Routes().Where(route => !route.AllowAnonymous && route.Policies.Length > 0))
            {
                // Principal -> does the policy allow it? Anything not allowed must be 403 before the handler runs.
                foreach (var (name, principal, capabilities, hasWorkspace) in new[]
                         {
                             ("member", member, Array.Empty<string>(), true),
                             ("curator", curator, [BasketPolicies.CatalogCurator], true),
                             ("adminOnly", adminOnly, [BasketPolicies.AiConfigurationAdmin], false),
                             ("nobody", nobody, Array.Empty<string>(), false)
                         })
                {
                    var allowed = route.Policies.All(policy => policy switch
                    {
                        BasketPolicies.Session => hasWorkspace || capabilities.Length > 0,
                        BasketPolicies.Workspace => hasWorkspace,
                        BasketPolicies.CatalogRead => hasWorkspace || capabilities.Contains(BasketPolicies.CatalogCurator),
                        BasketPolicies.CatalogCurator => capabilities.Contains(BasketPolicies.CatalogCurator),
                        BasketPolicies.AiConfigurationAdmin => capabilities.Contains(BasketPolicies.AiConfigurationAdmin),
                        _ => false
                    });
                    if (allowed) continue;
                    using var response = await SendAsync(principal.Http, route, principal.Token);
                    if (response.StatusCode != HttpStatusCode.Forbidden)
                        failures.Add($"{name} {route.Key} [{string.Join('+', route.Policies)}] -> {(int)response.StatusCode}");
                }
            }

            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));

            // Policy-restricted routes are reachable by the right principal (not blanket denial) and unsafe methods need a CSRF token.
            using var curatorList = await curator.Http.GetAsync("/api/v1/catalog/review/proposal-bundles");
            Assert.Equal(HttpStatusCode.OK, curatorList.StatusCode);
            using var adminList = await adminOnly.Http.GetAsync("/api/v1/admin/ai/models");
            Assert.Equal(HttpStatusCode.OK, adminList.StatusCode);
            using var noCsrf = new HttpRequestMessage(HttpMethod.Post, "/api/v1/receipt-uploads") { Content = JsonContent.Create(new { }) };
            noCsrf.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
            using var rejected = await member.Http.SendAsync(noCsrf);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            using var wrongCsrf = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/receipt-uploads/{Guid.NewGuid()}");
            wrongCsrf.Headers.Add("X-CSRF-TOKEN", "not-a-valid-token");
            using var wrongResponse = await member.Http.SendAsync(wrongCsrf);
            Assert.Equal(HttpStatusCode.BadRequest, wrongResponse.StatusCode);
        }
        finally
        {
            foreach (var client in new[] { member, curator, adminOnly, nobody }) client.Http.Dispose();
        }
    }

    [PostgresFact]
    public async Task Peer_workspace_never_reads_or_changes_resources_it_does_not_own_and_images_are_no_store()
    {
        var owner = await NewClientAsync(workspace: true);
        var peer = await NewClientAsync(workspace: true);
        try
        {
            // Owner data: a confirmed receipt with a stored original, an open draft, an open upload stage, a nutrition capture.
            var stage = await StageAsync(owner);
            using var completed = await SendJsonAsync(owner, HttpMethod.Post, stage.Location + "/complete",
                new { mode = "Manual", pageHashes = new[] { stage.Hash }, receipt = Manual() }, version: "\"2\"");
            Assert.Equal(HttpStatusCode.Created, completed.StatusCode);
            var confirmedBody = await completed.Content.ReadFromJsonAsync<JsonElement>();
            var receiptId = confirmedBody.GetProperty("receiptId").GetGuid();
            var draftId = confirmedBody.GetProperty("draftId").GetGuid();
            var draftUrl = $"/api/v1/receipts/{receiptId}/drafts/{draftId}";
            var draft = await GetJsonAsync(owner, draftUrl);
            var imageHref = draft.GetProperty("images")[0].GetProperty("href").GetString()!;
            using var confirmed = await SendJsonAsync(owner, HttpMethod.Post, draftUrl + "/confirm", new { },
                version: $"\"{draft.GetProperty("draftVersion").GetInt64()}\"");
            Assert.Equal(HttpStatusCode.Created, confirmed.StatusCode);
            var revisionId = (await confirmed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revisionId").GetGuid();

            using var open = await SendJsonAsync(owner, HttpMethod.Post, "/api/v1/receipts", Manual());
            Assert.Equal(HttpStatusCode.Created, open.StatusCode);
            var openBody = await open.Content.ReadFromJsonAsync<JsonElement>();
            var openReceipt = openBody.GetProperty("receiptId").GetGuid();
            var openDraft = openBody.GetProperty("draftId").GetGuid();
            var openUrl = $"/api/v1/receipts/{openReceipt}/drafts/{openDraft}";

            var openStage = await StageAsync(owner);
            using var capture = await SendJsonAsync(owner, HttpMethod.Post, "/api/v1/nutrition/captures",
                new { productId = factory.SharedProductId });
            Assert.Equal(HttpStatusCode.Created, capture.StatusCode);
            var captureId = (await capture.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            // A verified store (global): the peer can name it, but never the owner's receipt (X4 prefill, relink preview, relink).
            var storeId = Guid.NewGuid();
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
                var chainId = Guid.NewGuid();
                db.RetailChains.Add(new RetailChain { Id = chainId, CanonicalName = $"Matrix chain {chainId:N}", NormalizedName = $"MATRIX CHAIN {chainId:N}".ToUpperInvariant(), Country = "IT" });
                db.Stores.Add(new Store { Id = storeId, ChainId = chainId, Country = "IT", IsVerified = true });
                await db.SaveChangesAsync();
            }

            // Control: the owner reads the original; private, no-store, hardened, byte-identical.
            using var ownImage = await owner.Http.GetAsync(imageHref);
            Assert.Equal(HttpStatusCode.OK, ownImage.StatusCode);
            Assert.True(ownImage.Headers.CacheControl is { NoStore: true, Private: true });
            Assert.Equal("nosniff", ownImage.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal(stage.Bytes, await ownImage.Content.ReadAsByteArrayAsync());
            using var ownStagePage = await owner.Http.GetAsync(openStage.Location + "/pages/0");
            Assert.True(ownStagePage.Headers.CacheControl is { NoStore: true, Private: true });

            var reads = new[]
            {
                $"/api/v1/receipts/{receiptId}", draftUrl, draftUrl + "/extraction", draftUrl + "/review",
                $"/api/v1/receipts/{receiptId}/revisions", $"/api/v1/receipts/{receiptId}/revisions/{revisionId}",
                imageHref, openStage.Location, openStage.Location + "/pages/0", $"/api/v1/nutrition/captures/{captureId}",
                $"/api/v1/catalog/retailer-proposals/prefill?receiptId={receiptId}",
                $"/api/v1/catalog/retailer-proposals/prefill?receiptId={receiptId}&draftId={draftId}",
                $"/api/v1/catalog/retailer-proposals/prefill?receiptId={openReceipt}&draftId={openDraft}",
                $"/api/v1/catalog/store-relink-preview?storeId={storeId}&receiptId={receiptId}"
            };
            var writes = new (HttpMethod Method, string Url, object? Body)[]
            {
                (HttpMethod.Patch, openUrl, new { lines = Array.Empty<object>() }),
                (HttpMethod.Post, openUrl + "/confirm", new { }),
                (HttpMethod.Post, openUrl + "/cancel", new { reason = "synthetic reason" }),
                (HttpMethod.Post, openUrl + "/duplicate-decision", new { decision = "KeepBoth", candidateReceiptId = receiptId, reason = "x" }),
                (HttpMethod.Post, $"/api/v1/receipts/{receiptId}/revise", new { reason = "synthetic reason" }),
                (HttpMethod.Post, $"/api/v1/receipts/{receiptId}/reprocess", new { reason = "synthetic reason" }),
                (HttpMethod.Post, $"/api/v1/receipts/{receiptId}/void", new { reason = "synthetic reason" }),
                (HttpMethod.Post, openStage.Location + "/complete", new { mode = "Manual", pageHashes = new[] { openStage.Hash }, receipt = Manual() }),
                (HttpMethod.Delete, openStage.Location, null),
                (HttpMethod.Put, $"/api/v1/nutrition/captures/{captureId}", new { expectedVersion = 1 }),
                (HttpMethod.Post, $"/api/v1/nutrition/captures/{captureId}/submit", new { }),
                (HttpMethod.Delete, $"/api/v1/nutrition/captures/{captureId}", null),
                (HttpMethod.Post, "/api/v1/catalog/store-relink",
                    new { storeId, selections = new[] { new { receiptId, expectedRevisionId = revisionId } } }),
                (HttpMethod.Post, "/api/v1/contributions/price-sources/reevaluate", new { receiptIds = new[] { receiptId } })
            };

            var failures = new List<string>();
            foreach (var url in reads)
            {
                using var foreign = await peer.Http.GetAsync(url);
                if (foreign.StatusCode != HttpStatusCode.NotFound) failures.Add($"peer GET {url} -> {(int)foreign.StatusCode}");
                else if (foreign.Headers.CacheControl is not { NoStore: true }) failures.Add($"peer GET {url} -> 404 cacheable");
            }

            foreach (var (method, url, body) in writes)
            {
                using var foreign = await SendJsonAsync(peer, method, url, body, version: "\"1\"");
                if (foreign.StatusCode != HttpStatusCode.NotFound) failures.Add($"peer {method} {url} -> {(int)foreign.StatusCode}");
            }

            // The peer's own page upload against the owner's stage is refused too (no byte can be injected).
            using var injected = await ReceiptStorageTests.PutAsync(peer.Http, openStage.Location, ReceiptStorageTests.MakeReceipt(false), peer.Token);
            if (injected.StatusCode != HttpStatusCode.NotFound) failures.Add($"peer PUT page -> {(int)injected.StatusCode}");
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));

            // Lists and summaries of the peer never include the owner's identifiers, even with the owner's printed merchant handle
            // (an opaque value scoped to the owner's workspace: it selects nothing in another one).
            var printedKey = (await GetJsonAsync(owner, $"/api/v1/receipts/{receiptId}/revisions/{revisionId}")).GetProperty("printedKey").GetString();
            Assert.NotNull(printedKey);
            Assert.Matches("^[A-Za-z0-9_-]{22}$", printedKey);
            var group = Uri.EscapeDataString(printedKey);
            using (var peerGroup = await peer.Http.GetAsync($"/api/v1/spending/receipts?printedGroup={group}&linked=any"))
            {
                Assert.Equal(HttpStatusCode.OK, peerGroup.StatusCode);
                Assert.Empty((await peerGroup.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray());
            }
            foreach (var list in new[] { "/api/v1/receipts", "/api/v1/prices/personal", "/api/v1/spending/summary?from=2026-01-01&to=2026-12-31",
                         "/api/v1/spending/receipts", $"/api/v1/spending/receipts?printedGroup={group}", $"/api/v1/spending/receipts?printedGroup={group}&linked=any",
                         "/api/v1/contributions/price-sources", "/api/v1/contributions/sources", "/api/v1/nutrition/captures" })
            {
                using var response = await peer.Http.GetAsync(list);
                var text = await response.Content.ReadAsStringAsync();
                Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.UnprocessableEntity, $"{list} -> {(int)response.StatusCode}");
                foreach (var secret in new[] { receiptId, openReceipt, captureId })
                    Assert.DoesNotContain(secret.ToString(), text, StringComparison.OrdinalIgnoreCase);
            }

            // None of the attempts changed the owner's state.
            var after = await GetJsonAsync(owner, openUrl);
            Assert.Equal(1, after.GetProperty("draftVersion").GetInt64());
            var receipt = await GetJsonAsync(owner, $"/api/v1/receipts/{receiptId}");
            Assert.NotEqual("Voided", receipt.GetProperty("status").GetString());
            using var stillOpen = await owner.Http.GetAsync(openStage.Location);
            Assert.Equal(HttpStatusCode.OK, stillOpen.StatusCode);
            using var stillThere = await owner.Http.GetAsync($"/api/v1/nutrition/captures/{captureId}");
            Assert.Equal(HttpStatusCode.OK, stillThere.StatusCode);
        }
        finally
        {
            owner.Http.Dispose();
            peer.Http.Dispose();
        }
    }

    [PostgresFact]
    public async Task Originals_have_no_ttl_survive_void_and_sweep_and_purged_bytes_answer_404()
    {
        var owner = await NewClientAsync(workspace: true);
        var account = owner.Account;
        try
        {
            var stage = await StageAsync(owner);
            using var completed = await SendJsonAsync(owner, HttpMethod.Post, stage.Location + "/complete",
                new { mode = "Manual", pageHashes = new[] { stage.Hash }, receipt = Manual() }, version: "\"2\"");
            Assert.Equal(HttpStatusCode.Created, completed.StatusCode);
            var created = await completed.Content.ReadFromJsonAsync<JsonElement>();
            var receiptId = created.GetProperty("receiptId").GetGuid();
            var draftUrl = $"/api/v1/receipts/{receiptId}/drafts/{created.GetProperty("draftId").GetGuid()}";
            var draft = await GetJsonAsync(owner, draftUrl);
            var imageHref = draft.GetProperty("images")[0].GetProperty("href").GetString()!;
            using var confirmed = await SendJsonAsync(owner, HttpMethod.Post, draftUrl + "/confirm", new { },
                version: $"\"{draft.GetProperty("draftVersion").GetInt64()}\"");
            Assert.Equal(HttpStatusCode.Created, confirmed.StatusCode);

            // Voiding a receipt withdraws it from the books but never deletes the original.
            using var voided = await SendJsonAsync(owner, HttpMethod.Post, $"/api/v1/receipts/{receiptId}/void",
                new { reason = "synthetic void" }, version: $"\"{(await confirmed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("receiptVersion").GetInt64()}\"");
            Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
            using var afterVoid = await owner.Http.GetAsync(imageHref);
            Assert.Equal(HttpStatusCode.OK, afterVoid.StatusCode);
            Assert.Equal(stage.Bytes, await afterVoid.Content.ReadAsByteArrayAsync());

            // A cancelled stage leaves unreferenced blobs: the only objects the sweep may remove.
            var workspaceDirectory = Path.Combine(factory.StorageRoot, account.WorkspaceId!.Value.ToString("N"));
            var attached = Directory.EnumerateFiles(workspaceDirectory).ToArray();
            Assert.NotEmpty(attached);
            var orphanStage = await StageAsync(owner);
            using var cancelled = await SendJsonAsync(owner, HttpMethod.Delete, orphanStage.Location, null, version: "\"2\"");
            Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
            var all = Directory.EnumerateFiles(workspaceDirectory).ToArray();
            Assert.True(all.Length > attached.Length);

            // No TTL: a year later the referenced originals are untouched and the orphans are gone.
            foreach (var file in all) File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-400));
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var result = await scope.ServiceProvider.GetRequiredService<StorageMaintenance>().SweepAsync();
                Assert.Equal(all.Length - attached.Length, result.RemovedObjects);
            }
            Assert.Equal(attached.Order().ToArray(), Directory.EnumerateFiles(workspaceDirectory).Order().ToArray());
            using var afterSweep = await owner.Http.GetAsync(imageHref);
            Assert.Equal(HttpStatusCode.OK, afterSweep.StatusCode);
            Assert.Equal(stage.Bytes, await afterSweep.Content.ReadAsByteArrayAsync());

            // Operator purge of the bytes (runbook): the original is gone, answered as not found and still private.
            Directory.Delete(workspaceDirectory, recursive: true);
            using var purged = await owner.Http.GetAsync(imageHref);
            Assert.Equal(HttpStatusCode.NotFound, purged.StatusCode);
            Assert.True(purged.Headers.CacheControl is { NoStore: true, Private: true });
        }
        finally
        {
            owner.Http.Dispose();
        }
    }

    // ---- Route enumeration ------------------------------------------------------------------------------------------

    private sealed record EndpointRoute(string Pattern, string Method, bool AllowAnonymous, bool Authorized, string[] Policies)
    {
        public string Key => $"{Method} /{Pattern}";
        public string Template => "/" + Pattern;
    }

    private IEnumerable<EndpointRoute> EndpointRoutes()
    {
        var source = factory.Services.GetRequiredService<EndpointDataSource>();
        foreach (var endpoint in source.Endpoints.OfType<RouteEndpoint>())
        {
            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"];
            var data = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
            var policies = data.Select(item => item.Policy).Where(policy => policy is not null).Select(policy => policy!).Distinct().ToArray();
            foreach (var method in methods)
                yield return new EndpointRoute((endpoint.RoutePattern.RawText ?? "").TrimStart('/').TrimEnd('/'), method.ToUpperInvariant(),
                    endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null, data.Count > 0, policies);
        }
    }

    private List<EndpointRoute> Routes() => EndpointRoutes()
        .Where(route => route.Pattern.StartsWith("api/v1", StringComparison.OrdinalIgnoreCase))
        .Where(route => route.Method is not ("HEAD" or "OPTIONS"))
        .DistinctBy(route => route.Key).OrderBy(route => route.Key, StringComparer.Ordinal).ToList();

    private static string Expand(string template) => System.Text.RegularExpressions.Regex.Replace(template, @"\{(\w+)(?::(\w+))?\??\}",
        match => match.Groups[2].Value switch
        {
            "guid" => Guid.NewGuid().ToString(),
            "int" => "0",
            _ => "Catalog"
        });

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, EndpointRoute route, string? token = null)
    {
        var request = new HttpRequestMessage(new HttpMethod(route.Method), Expand(route.Template).TrimEnd('/') is { Length: > 0 } path ? path : "/");
        if (token is not null) request.Headers.Add("X-CSRF-TOKEN", token);
        if (route.Template.Contains("/pages/", StringComparison.Ordinal) && route.Method == "PUT") request.Content = new MultipartFormDataContent();
        else if (route.Method is not ("GET" or "DELETE")) request.Content = JsonContent.Create(new { });
        return client.SendAsync(request);
    }

    // ---- Fixtures ---------------------------------------------------------------------------------------------------

    private sealed record Session(HttpClient Http, string Token, IdentityDatabase.TestAccount Account);

    private async Task<Session> NewClientAsync(bool workspace, AccountCapability? capability = null)
    {
        var account = IdentityDatabase.TestAccount.Create(workspace);
        await factory.SeedAsync(account, capability);
        var http = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(http, account);
        return new Session(http, await IdentityHttpTests.GetCsrfAsync(http), account);
    }

    private sealed record Stage(string Location, string Hash, byte[] Bytes);

    private static async Task<Stage> StageAsync(Session client)
    {
        using var created = await ReceiptStorageTests.CreateAsync(client.Http, client.Token, Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var location = created.Headers.Location!.OriginalString;
        var bytes = ReceiptStorageTests.MakeReceipt(includeExif: false);
        using var page = await ReceiptStorageTests.PutAsync(client.Http, location, bytes, client.Token);
        Assert.Equal(HttpStatusCode.NoContent, page.StatusCode);
        return new Stage(location, Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes);
    }

    private static object Manual() => new
    {
        header = new
        {
            merchantName = "Synthetic merchant", merchantAddress = "Synthetic street", purchaseDate = "2026-11-30", currency = "EUR",
            receiptNumber = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)), declaredTotal = "2.50"
        },
        lines = new[] { new { description = "Fixture", kind = "Product", quantity = "1", unitPrice = "2.50", lineAmount = "2.50" } }
    };

    private static async Task<HttpResponseMessage> SendJsonAsync(Session client, HttpMethod method, string url, object? body, string? version = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = JsonContent.Create(body);
        request.Headers.Add("X-CSRF-TOKEN", client.Token);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        if (version is not null) request.Headers.TryAddWithoutValidation("If-Match", version);
        return await client.Http.SendAsync(request);
    }

    private static async Task<JsonElement> GetJsonAsync(Session client, string url)
    {
        using var response = await client.Http.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
