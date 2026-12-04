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

/// <summary>T24 phase A: contribution authorization, private proposal bundles, curator review and approval, revocation.</summary>
[Collection(nameof(IdentityDatabase))]
public sealed class CatalogProposalTests(IdentityDatabase factory)
{
    private static readonly Guid Pelati = Guid.Parse("d0000000-0000-4000-8000-000000000001");

    private sealed record Client(HttpClient Http, string Token) : IDisposable
    {
        public void Dispose() => Http.Dispose();
    }

    [PostgresFact]
    public async Task Authorization_defaults_off_is_versioned_and_gates_submission_and_review()
    {
        using var peer = await LoginAsync(factory.PeerWorkspace);
        using var curator = await LoginAsync(factory.AccountB);
        // Types nobody decided for this workspace are not authorized, at version 0.
        var untouched = (await GetAsync(peer, "/api/v1/contributions")).EnumerateArray().ToDictionary(row => row.GetProperty("type").GetString()!);
        Assert.Equal(4, untouched.Count);
        foreach (var type in new[] { "Price", "Alias", "Nutrition" })
        {
            Assert.False(untouched[type].GetProperty("isAuthorized").GetBoolean());
            Assert.Equal(0, untouched[type].GetProperty("version").GetInt64());
        }
        await DecideAsync(peer, "Catalog", false);
        var baseline = (await GetAsync(peer, "/api/v1/contributions")).EnumerateArray()
            .Single(row => row.GetProperty("type").GetString() == "Catalog").GetProperty("version").GetInt64();

        var suffix = Suffix();
        var bundle = await CreateBundleAsync(peer, [Brand("b", suffix)]);
        using var early = await SendAsync(peer, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundle}/submit", new { });
        Assert.Equal(HttpStatusCode.Forbidden, early.StatusCode);
        Assert.Equal("authorization_required", (await BodyAsync(early)).GetProperty("code").GetString());

        var first = await DecideAsync(peer, "Catalog", true);
        Assert.Equal(baseline + 1, first.GetProperty("version").GetInt64());
        Assert.True(first.GetProperty("isAuthorized").GetBoolean());
        Assert.Equal(baseline + 1, (await DecideAsync(peer, "Catalog", true)).GetProperty("version").GetInt64());
        Assert.Equal(baseline + 2, (await DecideAsync(peer, "Catalog", false, "changed my mind")).GetProperty("version").GetInt64());
        Assert.Equal(baseline + 3, (await DecideAsync(peer, "Catalog", true)).GetProperty("version").GetInt64());
        using var stale = await SendAsync(peer, HttpMethod.Put, "/api/v1/contributions/Catalog", new { authorized = false, expectedVersion = baseline + 1 });
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var unknownType = await SendAsync(peer, HttpMethod.Put, "/api/v1/contributions/Nothing", new { authorized = true });
        Assert.Equal(HttpStatusCode.NotFound, unknownType.StatusCode);

        // Authorization rows are versioned: exactly one is current and the previous ones are kept.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var rows = await db.ContributionAuthorizations.IgnoreQueryFilters().Where(row => row.WorkspaceId == factory.PeerWorkspace.WorkspaceId &&
                row.Type == ContributionType.Catalog).OrderBy(row => row.Version).ToListAsync();
            Assert.Equal(Enumerable.Range(1, (int)baseline + 3).Select(version => (long)version).ToArray(), rows.Select(row => row.Version).ToArray());
            Assert.Single(rows, row => row.IsCurrent);
            Assert.Equal("changed my mind", rows[(int)baseline + 1].Reason);
            Assert.All(rows, row => Assert.Equal(factory.PeerWorkspace.Id, row.DecidedByUserId));
        }

        using var submitted = await SendAsync(peer, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundle}/submit", new { });
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        // An ordinary workspace member only proposes: no review queue, no decisions.
        using var queue = await peer.Http.GetAsync("/api/v1/catalog/review/proposal-bundles");
        Assert.Equal(HttpStatusCode.Forbidden, queue.StatusCode);
        using var approve = await SendAsync(peer, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle}/approve", new { expectedVersion = 2 });
        Assert.Equal(HttpStatusCode.Forbidden, approve.StatusCode);
        await DecideAsync(peer, "Catalog", false);
    }

    [PostgresFact]
    public async Task Unknown_line_bundle_is_approved_into_shared_global_ids_without_leaking_the_private_source()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var chain = await ChainAsync(b);
        var suffix = Suffix();
        await DecideAsync(a, "Catalog", false);
        await DecideAsync(a, "Alias", false);

        var bundle = await CreateBundleAsync(a, Full(suffix, chain, withEvidence: factory.AccountA.ReceiptId));
        // Same normalized content in the same workspace is the same open bundle.
        var again = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/proposals", new { items = Full(suffix.ToUpperInvariant(), chain, null).Select(item => item).ToArray() });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(bundle, (await BodyAsync(again)).GetProperty("id").GetGuid());

        string submit() => $"/api/v1/catalog/proposal-bundles/{bundle}/submit";
        using var none = await SendAsync(a, HttpMethod.Post, submit(), new { });
        Assert.Equal(HttpStatusCode.Forbidden, none.StatusCode);
        await DecideAsync(a, "Catalog", true);
        using var aliasMissing = await SendAsync(a, HttpMethod.Post, submit(), new { });
        Assert.Equal(HttpStatusCode.Forbidden, aliasMissing.StatusCode);
        await DecideAsync(a, "Alias", true);
        var key = Guid.NewGuid().ToString("N");
        using var submitted = await SendAsync(a, HttpMethod.Post, submit(), new { }, key);
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        var submittedBody = await BodyAsync(submitted);
        using var replay = await SendAsync(a, HttpMethod.Post, submit(), new { }, key);
        Assert.Equal("true", replay.Headers.GetValues("Idempotent-Replayed").Single());
        Assert.Equal(submittedBody.GetRawText(), (await BodyAsync(replay)).GetRawText());
        var version = submittedBody.GetProperty("version").GetInt64();

        // Curator queue: sanitized projection only.
        using var aQueue = await a.Http.GetAsync("/api/v1/catalog/review/proposal-bundles");
        Assert.Equal(HttpStatusCode.Forbidden, aQueue.StatusCode);
        var queue = await GetAsync(b, "/api/v1/catalog/review/proposal-bundles");
        var summary = Assert.Single(queue.EnumerateArray(), row => row.GetProperty("id").GetGuid() == bundle);
        Assert.Equal(4, summary.GetProperty("itemCount").GetInt32());
        var review = await GetAsync(b, $"/api/v1/catalog/review/proposal-bundles/{bundle}");
        AssertSanitized(queue.GetRawText());
        AssertSanitized(review.GetRawText());
        Assert.Equal(4, review.GetProperty("items").GetArrayLength());
        var allowed = new[] { "key", "type", "description", "dependsOn", "fields", "targetCanonicalId", "expectedGlobalVersion" };
        foreach (var item in review.GetProperty("items").EnumerateArray())
            Assert.All(item.EnumerateObject(), property => Assert.Contains(property.Name, allowed));
        // Italian descriptions without the type word: the client shows the type label («Marca», «Prodotto»…) before them.
        var descriptions = review.GetProperty("items").EnumerateArray()
            .ToDictionary(item => item.GetProperty("key").GetString()!, item => item.GetProperty("description").GetString());
        Assert.Equal(new Dictionary<string, string?>
        {
            ["b"] = $"Marca {suffix} (IT)", ["p"] = $"Pelati {suffix}", ["f"] = "netto 400 g, sgocciolato 240,5 g, unità di vendita pz", ["a"] = $"«PEL MARCA {suffix} 400G»"
        }, descriptions);
        using var aReview = await a.Http.GetAsync($"/api/v1/catalog/review/proposal-bundles/{bundle}");
        Assert.Equal(HttpStatusCode.Forbidden, aReview.StatusCode);

        // Decisions need the expected version.
        using var noVersion = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle}/approve", new { });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noVersion.StatusCode);
        using var wrongVersion = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle}/approve", new { expectedVersion = version + 7 });
        Assert.Equal(HttpStatusCode.PreconditionFailed, wrongVersion.StatusCode);

        var approvalKey = Guid.NewGuid().ToString("N");
        using var approved = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle}/approve", new { expectedVersion = version }, approvalKey);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var mapping = await BodyAsync(approved);
        Assert.Equal("Approved", mapping.GetProperty("status").GetString());
        var ids = mapping.GetProperty("mappings").EnumerateArray().ToDictionary(row => row.GetProperty("key").GetString()!, row => row.GetProperty("canonicalId").GetGuid());
        Assert.Equal(4, ids.Count);
        Assert.All(mapping.GetProperty("mappings").EnumerateArray(), row => Assert.False(row.GetProperty("reused").GetBoolean()));

        // Retry with the same key, and a plain re-approve, return the same mapping and create nothing new.
        using var retry = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle}/approve", new { expectedVersion = version }, approvalKey);
        Assert.Equal("true", retry.Headers.GetValues("Idempotent-Replayed").Single());
        Assert.Equal(mapping.GetRawText(), (await BodyAsync(retry)).GetRawText());
        using var reapprove = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle}/approve", new { expectedVersion = version });
        Assert.Equal(HttpStatusCode.OK, reapprove.StatusCode);
        Assert.Equal(mapping.GetProperty("mappings").GetRawText(), (await BodyAsync(reapprove)).GetProperty("mappings").GetRawText());
        Assert.Single((await GetAsync(b, $"/api/v1/catalog/brands?q=Marca {suffix}")).EnumerateArray());

        // Everyone reads the same global records; the private source stays private.
        var viaPeer = await GetAsync(peer, $"/api/v1/catalog/products/{ids["p"]}");
        var viaA = await GetAsync(a, $"/api/v1/catalog/products/{ids["p"]}");
        var viaB = await GetAsync(b, $"/api/v1/catalog/products/{ids["p"]}");
        Assert.Equal(viaA.GetRawText(), viaPeer.GetRawText());
        Assert.Equal(viaA.GetRawText(), viaB.GetRawText());
        Assert.Equal(ids["b"], viaA.GetProperty("brandId").GetGuid());
        Assert.Equal(ids["f"], Assert.Single(viaA.GetProperty("formats").EnumerateArray()).GetProperty("id").GetGuid());
        var aliases = await GetAsync(peer, $"/api/v1/catalog/aliases?chainId={chain}");
        var alias = Assert.Single(aliases.EnumerateArray(), row => row.GetProperty("id").GetGuid() == ids["a"]);
        Assert.Equal(ids["f"], alias.GetProperty("formatId").GetGuid());
        foreach (var global in new[] { viaPeer.GetRawText(), aliases.GetRawText(), (await GetAsync(peer, $"/api/v1/catalog/brands?q=Marca {suffix}")).GetRawText() })
        {
            Assert.DoesNotContain(factory.AccountA.WorkspaceId.ToString()!, global, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(factory.AccountA.Id.ToString(), global, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("source", global, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("proposal", global, StringComparison.OrdinalIgnoreCase);
        }
        using var peerBundle = await peer.Http.GetAsync($"/api/v1/catalog/proposal-bundles/{bundle}");
        Assert.Equal(HttpStatusCode.NotFound, peerBundle.StatusCode);
        using var member = await LoginAsync(factory.CuratorMember);
        using var curatorBundle = await member.Http.GetAsync($"/api/v1/catalog/proposal-bundles/{bundle}");
        Assert.Equal(HttpStatusCode.NotFound, curatorBundle.StatusCode);

        // The owner sees the decision, the canonical mapping and the private source; nobody else does.
        var own = await GetAsync(a, $"/api/v1/catalog/proposal-bundles/{bundle}");
        Assert.Equal("Approved", own.GetProperty("status").GetString());
        Assert.Contains(own.GetProperty("items").EnumerateArray(), item => item.GetProperty("evidenceKind").GetString() == "Receipt");
        var sources = (await GetAsync(a, "/api/v1/contributions/sources")).EnumerateArray().Where(row => row.GetProperty("bundleId").GetGuid() == bundle).ToArray();
        Assert.Equal(4, sources.Length);
        Assert.All(sources, row => Assert.Equal("Active", row.GetProperty("status").GetString()));
        Assert.DoesNotContain((await GetAsync(peer, "/api/v1/contributions/sources")).EnumerateArray(), row => row.GetProperty("bundleId").GetGuid() == bundle);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var audit = await db.CatalogAuditEvents.Where(row => ids.Values.Contains(row.EntityId) || row.EntityId == bundle).ToListAsync();
        Assert.Equal(4, audit.Count(row => row.Action == "Created" && row.ActorId == factory.AccountB.Id && Compact(row.DeltaJson).Contains("\"source\":\"approval\"")));
        Assert.Single(audit, row => row.Action == "BundleApproved");
        Assert.DoesNotContain(audit, row => row.DeltaJson.Contains(factory.AccountA.WorkspaceId.ToString()!, StringComparison.OrdinalIgnoreCase));
        var meta = await db.CatalogRecordMetas.Where(row => ids.Values.Contains(row.EntityId)).ToListAsync();
        Assert.All(meta, row => Assert.Equal(CatalogOrigin.Contribution, row.Origin));
    }

    [PostgresFact]
    public async Task Reject_conflict_stale_and_reuse_paths_never_overwrite_the_catalog()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        await DecideAsync(a, "Catalog", true);

        var reject = await SubmittedAsync(a, [Brand("b", Suffix())]);
        using var noReason = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{reject.Id}/reject", new { expectedVersion = reject.Version });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noReason.StatusCode);
        using var rejected = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{reject.Id}/reject",
            new { expectedVersion = reject.Version, reason = "Not a real brand" });
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        var own = await GetAsync(a, $"/api/v1/catalog/proposal-bundles/{reject.Id}");
        Assert.Equal("Rejected", own.GetProperty("status").GetString());
        Assert.Equal("Not a real brand", own.GetProperty("decisionReason").GetString());
        Assert.Equal("Rejected", own.GetProperty("items")[0].GetProperty("status").GetString());
        using var approveRejected = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{reject.Id}/approve", new { expectedVersion = reject.Version + 1 });
        Assert.Equal(HttpStatusCode.Conflict, approveRejected.StatusCode);
        Assert.DoesNotContain((await GetAsync(b, "/api/v1/catalog/review/proposal-bundles")).EnumerateArray(), row => row.GetProperty("id").GetGuid() == reject.Id);

        var name = Suffix();
        var conflict = await SubmittedAsync(a, [Brand("b", name)]);
        using var conflicted = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{conflict.Id}/conflict",
            new { expectedVersion = conflict.Version, reason = "Collides with an existing brand" });
        Assert.Equal(HttpStatusCode.OK, conflicted.StatusCode);
        Assert.Equal("Conflicting", (await BodyAsync(conflicted)).GetProperty("status").GetString());
        Assert.Empty((await GetAsync(b, $"/api/v1/catalog/brands?q=Marca {name}&includeProposed=true")).EnumerateArray());
        using var withdraw = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{conflict.Id}/withdraw", new { });
        Assert.Equal("Withdrawn", (await BodyAsync(withdraw)).GetProperty("status").GetString());

        // An approval that would duplicate a Verified brand is a 409 and publishes nothing; reuse maps to the canonical one.
        var existing = await CreatedAsync(b, "/api/v1/catalog/brands", new { name = $"Marca {Suffix()}", country = "IT" });
        var existingName = existing.GetProperty("name").GetString()!;
        var existingId = existing.GetProperty("id").GetGuid();
        var duplicate = await SubmittedAsync(a, [new { key = "dup", type = "Brand", name = existingName.ToUpperInvariant(), country = "IT" },
            new { key = "prod", type = "CommercialProduct", name = $"Prodotto {Suffix()}", brandKey = "dup" }]);
        using var conflictOnApprove = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{duplicate.Id}/approve", new { expectedVersion = duplicate.Version });
        Assert.Equal(HttpStatusCode.Conflict, conflictOnApprove.StatusCode);
        Assert.Equal("Submitted", (await GetAsync(a, $"/api/v1/catalog/proposal-bundles/{duplicate.Id}")).GetProperty("status").GetString());
        Assert.Empty((await GetAsync(b, $"/api/v1/catalog/products?q={duplicate.Items[1].GetProperty("payload").GetProperty("canonicalName").GetString()}")).EnumerateArray());
        using var badMapping = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{duplicate.Id}/approve",
            new { expectedVersion = duplicate.Version, mappings = new[] { new { key = "nope", reuseCanonicalId = existingId } } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badMapping.StatusCode);
        using var staleGlobal = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{duplicate.Id}/approve",
            new { expectedVersion = duplicate.Version, mappings = new[] { new { key = "dup", reuseCanonicalId = existingId, expectedGlobalVersion = 9 } } });
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleGlobal.StatusCode);
        using var reused = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{duplicate.Id}/approve",
            new { expectedVersion = duplicate.Version, mappings = new[] { new { key = "dup", reuseCanonicalId = existingId, expectedGlobalVersion = 1 } } });
        Assert.Equal(HttpStatusCode.OK, reused.StatusCode);
        var reuseMap = (await BodyAsync(reused)).GetProperty("mappings").EnumerateArray().ToDictionary(row => row.GetProperty("key").GetString()!);
        Assert.True(reuseMap["dup"].GetProperty("reused").GetBoolean());
        Assert.Equal(existingId, reuseMap["dup"].GetProperty("canonicalId").GetGuid());
        var product = await GetAsync(a, $"/api/v1/catalog/products/{reuseMap["prod"].GetProperty("canonicalId").GetGuid()}");
        Assert.Equal(existingId, product.GetProperty("brandId").GetGuid());
    }

    [PostgresFact]
    public async Task Revoking_authorization_suspends_sole_source_records_for_review_and_keeps_independent_ones()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var chain = await ChainAsync(b);
        await DecideAsync(a, "Catalog", true);
        await DecideAsync(a, "Alias", true);
        await DecideAsync(peer, "Catalog", true);

        var suffix = Suffix();
        // A curator-made brand that A merely confirms (reuse) is curator-originated: it never leaves Verified.
        var curated = await CreatedAsync(b, "/api/v1/catalog/brands", new { name = $"Curata {suffix}" });
        var curatedId = curated.GetProperty("id").GetGuid();
        var bundle = await SubmittedAsync(a, [
            new { key = "c", type = "Brand", name = $"Curata {suffix}", targetCanonicalId = curatedId, expectedGlobalVersion = 1 },
            new { key = "b", type = "Brand", name = $"Marca {suffix}" },
            new { key = "p", type = "CommercialProduct", name = $"Pelati {suffix}", brandKey = "b", merchandiseProductId = Pelati },
            new { key = "f", type = "ProductFormat", productKey = "p", netQuantity = 400m, netUnit = "g", saleUnit = "pz" },
            new { key = "a", type = "GlobalReceiptAlias", chainId = chain, rawExample = $"PEL MARCA {suffix} 400G", productKey = "p", formatKey = "f" }]);
        using var approved = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle.Id}/approve", new { expectedVersion = bundle.Version });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var ids = (await BodyAsync(approved)).GetProperty("mappings").EnumerateArray().ToDictionary(row => row.GetProperty("key").GetString()!, row => row.GetProperty("canonicalId").GetGuid());
        Assert.Equal(curatedId, ids["c"]);

        // Peer independently vouches for the same brand: the curator maps its proposal to the canonical record.
        var peerBundle = await SubmittedAsync(peer, [new { key = "x", type = "Brand", name = $"Marca {suffix}".ToLowerInvariant() }]);
        using var peerApproved = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{peerBundle.Id}/approve",
            new { expectedVersion = peerBundle.Version, mappings = new[] { new { key = "x", reuseCanonicalId = ids["b"] } } });
        Assert.Equal(HttpStatusCode.OK, peerApproved.StatusCode);

        // A second pending submission is parked back to Draft by the revocation.
        var pending = await SubmittedAsync(a, [Brand("q", Suffix())]);
        Assert.Contains((await GetAsync(b, "/api/v1/catalog/review/proposal-bundles")).EnumerateArray(), row => row.GetProperty("id").GetGuid() == pending.Id);

        await DecideAsync(a, "Catalog", false, "no more sharing");
        Assert.Equal("Draft", (await GetAsync(a, $"/api/v1/catalog/proposal-bundles/{pending.Id}")).GetProperty("status").GetString());
        Assert.DoesNotContain((await GetAsync(b, "/api/v1/catalog/review/proposal-bundles")).EnumerateArray(), row => row.GetProperty("id").GetGuid() == pending.Id);
        using var resubmit = await SendAsync(a, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{pending.Id}/submit", new { });
        Assert.Equal(HttpStatusCode.Forbidden, resubmit.StatusCode);

        // Sole source revoked: product and format leave Verified. The brand has Peer's source, the curated one is curator-made.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            Assert.Equal(CatalogStatus.Conflicting, (await db.CommercialProducts.SingleAsync(row => row.Id == ids["p"])).Status);
            Assert.Equal(CatalogStatus.Conflicting, (await db.ProductFormats.SingleAsync(row => row.Id == ids["f"])).Status);
            Assert.Equal(CatalogStatus.Verified, (await db.Brands.SingleAsync(row => row.Id == ids["b"])).Status);
            Assert.Equal(CatalogStatus.Verified, (await db.Brands.SingleAsync(row => row.Id == curatedId)).Status);
            // The alias rests on the Alias authorization, which is still granted; it points at a suspended product.
            Assert.Equal(CatalogStatus.Verified, (await db.GlobalReceiptAliases.SingleAsync(row => row.Id == ids["a"])).Status);
            var audit = await db.CatalogAuditEvents.Where(row => row.EntityId == ids["p"] && row.Action == "SuspendedSourceRevoked").ToListAsync();
            Assert.Equal(factory.AccountA.Id, Assert.Single(audit).ActorId);
            Assert.Contains("SourceRevoked", audit[0].DeltaJson);
            // Identities and history are not deleted.
            Assert.True(await db.CommercialProducts.AnyAsync(row => row.Id == ids["p"]));
            Assert.Equal(2, await db.CatalogContributionSources.IgnoreQueryFilters().CountAsync(row => row.WorkspaceId == factory.AccountA.WorkspaceId && row.Status == ContributionSourceStatus.Revoked && row.BundleId == bundle.Id &&
                (row.CanonicalId == ids["b"] || row.CanonicalId == ids["p"])));
        }

        // Ordinary readers stop seeing and matching it; the alias no longer resolves to a verified product.
        using var hidden = await a.Http.GetAsync($"/api/v1/catalog/products/{ids["p"]}");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using var resolve = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/aliases/resolve",
            new { lines = new[] { new { chainId = chain, rawText = $"PEL MARCA {suffix} 400G" } } });
        var line = (await BodyAsync(resolve)).GetProperty("lines")[0];
        Assert.NotEqual("VerifiedAlias", line.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, line.GetProperty("productId").ValueKind);
        Assert.Contains("ProductNotVerified", line.GetProperty("reasons").EnumerateArray().Select(row => row.GetString()));
        Assert.Equal(JsonValueKind.Null, line.GetProperty("formatId").ValueKind);
        var sources = (await GetAsync(a, "/api/v1/contributions/sources")).EnumerateArray().Where(row => row.GetProperty("bundleId").GetGuid() == bundle.Id).ToArray();
        // Catalog sources are revoked; the alias source rests on the Alias authorization, which is still granted.
        Assert.All(sources, row => Assert.Equal(row.GetProperty("canonicalType").GetString() == "GlobalReceiptAlias" ? "Active" : "Revoked",
            row.GetProperty("status").GetString()));

        // Curator review: the suspended records are queued; reinstating is explicit and idempotent.
        var items = (await GetAsync(b, "/api/v1/catalog/review/items?limit=100")).EnumerateArray().ToArray();
        var productItem = Assert.Single(items, row => row.GetProperty("entityId").GetGuid() == ids["p"]);
        Assert.Equal("SourceRevoked", productItem.GetProperty("reason").GetString());
        Assert.Equal("Conflicting", productItem.GetProperty("currentRecordStatus").GetString());
        Assert.DoesNotContain(items, row => row.GetProperty("entityId").GetGuid() == curatedId || row.GetProperty("entityId").GetGuid() == ids["b"]);
        using var ordinary = await a.Http.GetAsync("/api/v1/catalog/review/items?limit=100");
        Assert.Equal(HttpStatusCode.Forbidden, ordinary.StatusCode);
        var itemId = productItem.GetProperty("id").GetGuid();
        using var reinstated = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/items/{itemId}/resolve", new { resolution = "Reinstate" });
        Assert.Equal(HttpStatusCode.OK, reinstated.StatusCode);
        Assert.Equal("Verified", (await BodyAsync(reinstated)).GetProperty("currentRecordStatus").GetString());
        using var again = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/items/{itemId}/resolve", new { resolution = "Reinstate" });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await a.Http.GetAsync($"/api/v1/catalog/products/{ids["p"]}")).StatusCode);
        var formatItem = Assert.Single((await GetAsync(b, "/api/v1/catalog/review/items?limit=100")).EnumerateArray(), row => row.GetProperty("entityId").GetGuid() == ids["f"]);
        using var deprecated = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/items/{formatItem.GetProperty("id").GetGuid()}/resolve", new { resolution = "Deprecate" });
        Assert.Equal("Deprecated", (await BodyAsync(deprecated)).GetProperty("currentRecordStatus").GetString());
        await DecideAsync(a, "Catalog", true);
        await DecideAsync(peer, "Catalog", false);
    }

    [PostgresFact]
    public async Task Approval_racing_a_revocation_never_publishes_unauthorized_data()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.AccountB);
        await DecideAsync(a, "Catalog", true);
        await DecideAsync(a, "Alias", true);

        // Deterministic interleaving: a revocation transaction is open (row locked, not committed) when the approval starts.
        var suffix = Suffix();
        var bundle = await SubmittedAsync(a, [Brand("b", suffix)]);
        await using var revoker = new NpgsqlConnection(factory.Connection);
        await revoker.OpenAsync();
        await using var transaction = await revoker.BeginTransactionAsync();
        var current = await ScalarAsync<long>(revoker, transaction, """
            SELECT version FROM personal.contribution_authorizations
            WHERE workspace_id = @w AND type = 'Catalog' AND scope_id IS NULL AND is_current FOR UPDATE
            """, ("w", factory.AccountA.WorkspaceId!.Value));
        await ExecuteAsync(revoker, transaction, """
            UPDATE personal.contribution_authorizations SET is_current = false
            WHERE workspace_id = @w AND type = 'Catalog' AND scope_id IS NULL AND is_current
            """, ("w", factory.AccountA.WorkspaceId!.Value));
        await ExecuteAsync(revoker, transaction, """
            INSERT INTO personal.contribution_authorizations (id, workspace_id, type, scope_id, version, is_current, is_authorized, decided_by_user_id, decided_at, reason)
            VALUES (@id, @w, 'Catalog', NULL, @v, true, false, @u, now(), 'race')
            """, ("id", Guid.NewGuid()), ("w", factory.AccountA.WorkspaceId!.Value), ("v", current + 1), ("u", factory.AccountA.Id));

        var approving = SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle.Id}/approve", new { expectedVersion = bundle.Version });
        await WaitForBlockedStatementAsync();
        Assert.False(approving.IsCompleted);
        await transaction.CommitAsync();
        using var response = await approving;
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("authorization_revoked", (await BodyAsync(response)).GetProperty("code").GetString());
        Assert.Empty((await GetAsync(b, $"/api/v1/catalog/brands?q=Marca {suffix}&includeProposed=true")).EnumerateArray());
        Assert.Equal("Submitted", (await GetAsync(a, $"/api/v1/catalog/proposal-bundles/{bundle.Id}")).GetProperty("status").GetString());

        // Real concurrency: whatever the order, no Verified contribution record is left without an active authorized source.
        for (var round = 0; round < 6; round++)
        {
            await DecideAsync(a, "Catalog", true);
            var raced = await SubmittedAsync(a, [Brand("b", Suffix()), new { key = "p", type = "CommercialProduct", name = $"Racer {Suffix()}", brandKey = "b" }]);
            var approve = SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{raced.Id}/approve", new { expectedVersion = raced.Version });
            var revoke = SendAsync(a, HttpMethod.Put, "/api/v1/contributions/Catalog", new { authorized = false });
            var results = await Task.WhenAll(approve, revoke);
            try
            {
                Assert.Equal(HttpStatusCode.OK, results[1].StatusCode);
                Assert.Contains(results[0].StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict });
            }
            finally { foreach (var item in results) item.Dispose(); }
            await using var verify = new NpgsqlConnection(factory.Connection);
            await verify.OpenAsync();
            Assert.Equal(0L, await ScalarAsync<long>(verify, null, """
                SELECT count(*) FROM catalog.commercial_products p
                JOIN catalog.record_meta m ON m.entity_type = 'CommercialProduct' AND m.entity_id = p.id AND m.origin = 'Contribution'
                WHERE p.status = 'Verified' AND NOT EXISTS (SELECT 1 FROM personal.catalog_contribution_sources s
                    WHERE s.canonical_type = 'CommercialProduct' AND s.canonical_id = p.id AND s.status = 'Active')
                """));
            Assert.Equal(0L, await ScalarAsync<long>(verify, null, """
                SELECT count(*) FROM catalog.brands p
                JOIN catalog.record_meta m ON m.entity_type = 'Brand' AND m.entity_id = p.id AND m.origin = 'Contribution'
                WHERE p.status = 'Verified' AND NOT EXISTS (SELECT 1 FROM personal.catalog_contribution_sources s
                    WHERE s.canonical_type = 'Brand' AND s.canonical_id = p.id AND s.status = 'Active')
                """));
        }
        await DecideAsync(a, "Catalog", true);
    }

    [PostgresFact]
    public async Task Curators_have_no_access_to_other_workspaces_receipts_images_or_private_proposals()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var b = await LoginAsync(factory.CuratorMember);
        await DecideAsync(a, "Catalog", true);
        var bundle = await SubmittedAsync(a, [Brand("b", Suffix())]);

        Guid imageId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var workspace = factory.AccountA.WorkspaceId!.Value;
            scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(workspace);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var receiptId = Guid.NewGuid();
            db.Receipts.Add(new Receipt { Id = receiptId, WorkspaceId = workspace, CreatedAt = DateTimeOffset.UtcNow });
            var draft = new ReceiptDraft
            {
                Id = Guid.NewGuid(), WorkspaceId = workspace, ReceiptId = receiptId,
                CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
            };
            db.ReceiptDrafts.Add(draft);
            imageId = Guid.NewGuid();
            db.ReceiptImages.Add(new ReceiptImage
            {
                Id = imageId, WorkspaceId = workspace, ReceiptId = receiptId, DraftId = draft.Id, PageIndex = 0,
                Data = new ReceiptImageData(Guid.NewGuid(), Guid.NewGuid(), new string('a', 64), new string('b', 64), "image/jpeg", 10, 4, 4, 1, 4, 4)
            });
            await db.SaveChangesAsync();
        }

        // Even with the curator grant, receipts, images and private proposals of another workspace do not exist for the curator.
        using var receipt = await b.Http.GetAsync($"/api/v1/receipts/{factory.AccountA.ReceiptId}");
        Assert.Equal(HttpStatusCode.NotFound, receipt.StatusCode);
        using var image = await b.Http.GetAsync($"/api/v1/receipt-images/{imageId}");
        Assert.Equal(HttpStatusCode.NotFound, image.StatusCode);
        using var unknown = await b.Http.GetAsync($"/api/v1/receipt-images/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        using var proposal = await b.Http.GetAsync($"/api/v1/catalog/proposal-bundles/{bundle.Id}");
        Assert.Equal(HttpStatusCode.NotFound, proposal.StatusCode);
        Assert.DoesNotContain((await GetAsync(b, "/api/v1/catalog/proposals")).EnumerateArray(), row => row.GetProperty("id").GetGuid() == bundle.Id);
        using var withdraw = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundle.Id}/withdraw", new { });
        Assert.Equal(HttpStatusCode.NotFound, withdraw.StatusCode);
        using var submit = await SendAsync(b, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{bundle.Id}/submit", new { });
        Assert.Equal(HttpStatusCode.NotFound, submit.StatusCode);
        // The review projection of the same bundle carries nothing that identifies the receipt, image or workspace.
        var review = await GetAsync(b, $"/api/v1/catalog/review/proposal-bundles/{bundle.Id}");
        Assert.DoesNotContain(imageId.ToString(), review.GetRawText(), StringComparison.OrdinalIgnoreCase);
        AssertSanitized(review.GetRawText());
    }

    [PostgresFact]
    public async Task Curator_proposes_and_approves_in_one_audited_request_and_authorization_is_still_checked()
    {
        using var b = await LoginAsync(factory.CuratorMember);
        using var a = await LoginAsync(factory.AccountA);
        await DecideAsync(b, "Catalog", false);
        var suffix = Suffix();
        object[] items = [Brand("b", suffix), new { key = "p", type = "CommercialProduct", name = $"Contestuale {suffix}", brandKey = "b" }];

        using var ordinary = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/proposals/contextual-approve", new { items });
        Assert.Equal(HttpStatusCode.Forbidden, ordinary.StatusCode);
        using var unauthorized = await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/proposals/contextual-approve", new { items });
        Assert.Equal(HttpStatusCode.Forbidden, unauthorized.StatusCode);
        Assert.Equal("authorization_required", (await BodyAsync(unauthorized)).GetProperty("code").GetString());
        Assert.Empty((await GetAsync(b, $"/api/v1/catalog/brands?q=Marca {suffix}&includeProposed=true")).EnumerateArray());
        Assert.DoesNotContain((await GetAsync(b, "/api/v1/catalog/proposals")).EnumerateArray(), row => row.GetProperty("items").EnumerateArray()
            .Any(item => item.GetProperty("payload").GetProperty("name").GetString() == $"Marca {suffix}"));

        await DecideAsync(b, "Catalog", true);
        var key = Guid.NewGuid().ToString("N");
        using var done = await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/proposals/contextual-approve", new { items }, key);
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        var approved = await BodyAsync(done);
        Assert.Equal("Approved", approved.GetProperty("status").GetString());
        var ids = approved.GetProperty("mappings").EnumerateArray().ToDictionary(row => row.GetProperty("key").GetString()!, row => row.GetProperty("canonicalId").GetGuid());
        Assert.Equal(HttpStatusCode.OK, (await a.Http.GetAsync($"/api/v1/catalog/products/{ids["p"]}")).StatusCode);
        using var replay = await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/proposals/contextual-approve", new { items }, key);
        Assert.Equal(approved.GetRawText(), (await BodyAsync(replay)).GetRawText());
        using var different = await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/proposals/contextual-approve", new { items = new[] { Brand("b", Suffix()) } }, key);
        Assert.Equal(HttpStatusCode.Conflict, different.StatusCode);
        Assert.Equal("idempotency_conflict", (await BodyAsync(different)).GetProperty("code").GetString());

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var bundleId = approved.GetProperty("bundleId").GetGuid();
        var actions = await db.CatalogAuditEvents.Where(row => row.EntityId == bundleId).OrderBy(row => row.OccurredAt).ToListAsync();
        Assert.Equal(["BundleSubmittedByCurator", "BundleApproved"], actions.Select(row => row.Action).ToArray());
        Assert.All(actions, row => Assert.Equal(factory.CuratorMember.Id, row.ActorId));
        Assert.Single(actions.Select(row => row.CorrelationId).Distinct());
        await DecideAsync(b, "Catalog", false);
    }

    [PostgresFact]
    public async Task Idempotency_key_replays_rejects_other_payloads_and_duplicate_verified_names_are_409()
    {
        using var b = await LoginAsync(factory.AccountB);
        using var a = await LoginAsync(factory.AccountA);
        var name = $"Idem {Suffix()}";
        var key = Guid.NewGuid().ToString("N");

        using var first = await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/brands", new { name, country = "IT" }, key);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var created = await BodyAsync(first);
        using var replay = await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/brands", new { name, country = "IT" }, key);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal("true", replay.Headers.GetValues("Idempotent-Replayed").Single());
        Assert.Equal(created.GetRawText(), (await BodyAsync(replay)).GetRawText());
        Assert.Equal(first.Headers.Location, replay.Headers.Location);
        Assert.Single((await GetAsync(b, $"/api/v1/catalog/brands?q={name}")).EnumerateArray());

        using var mismatch = await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/brands", new { name = name + " altro", country = "IT" }, key);
        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
        Assert.Equal("idempotency_conflict", (await BodyAsync(mismatch)).GetProperty("code").GetString());
        using var otherRoute = await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/merchandise-categories", new { name }, key);
        Assert.Equal(HttpStatusCode.Conflict, otherRoute.StatusCode);
        using var badKey = await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/brands", new { name = name + " x" }, "short");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badKey.StatusCode);
        using var ordinary = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/brands", new { name = name + " y" }, Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.Forbidden, ordinary.StatusCode);
        // A failed attempt is not stored and can be retried with the same key.
        var failKey = Guid.NewGuid().ToString("N");
        using var failed = await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/brands", new { name = $"  " }, failKey);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, failed.StatusCode);
        using var retried = await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/brands", new { name = name + " ok" }, failKey);
        Assert.Equal(HttpStatusCode.Created, retried.StatusCode);

        // Every other global write path takes the same header (retailers here, aliases and products share the filter).
        var chainKey = Guid.NewGuid().ToString("N");
        var chainName = $"Catena idem {Suffix()}";
        using var chainFirst = await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/retail-chains", new { canonicalName = chainName, country = "IT" }, chainKey);
        using var chainReplay = await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/retail-chains", new { canonicalName = chainName, country = "IT" }, chainKey);
        Assert.Equal(HttpStatusCode.Created, chainReplay.StatusCode);
        Assert.Equal((await BodyAsync(chainFirst)).GetProperty("id").GetGuid(), (await BodyAsync(chainReplay)).GetProperty("id").GetGuid());
        Assert.Single((await GetAsync(b, $"/api/v1/catalog/retail-chains?q={chainName}")).EnumerateArray());

        // Unique normalized identity of Verified records (a new key does not bypass it).
        using var duplicate = await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/brands", new { name = name.ToUpperInvariant(), country = "IT" }, Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using var otherCountry = await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/brands", new { name, country = "FR" });
        Assert.Equal(HttpStatusCode.Created, otherCountry.StatusCode);
        using var proposedTwin = await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/brands", new { name, country = "IT", status = "Proposed" });
        Assert.Equal(HttpStatusCode.Created, proposedTwin.StatusCode);

        var brand = created.GetProperty("id").GetGuid();
        var product = await CreatedAsync(b, "/api/v1/catalog/products", new { canonicalName = $"Prod {name}", brandId = brand, variant = "Bio" });
        using var duplicateProduct = await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/products", new { canonicalName = $"PROD {name}", brandId = brand, variant = "bio" });
        Assert.Equal(HttpStatusCode.Conflict, duplicateProduct.StatusCode);
        using var otherVariant = await SendAsync(b, HttpMethod.Post, "/api/v1/catalog/products", new { canonicalName = $"Prod {name}", brandId = brand, variant = "Light" });
        Assert.Equal(HttpStatusCode.Created, otherVariant.StatusCode);
        Assert.NotEqual(Guid.Empty, product.GetProperty("id").GetGuid());

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var audit = await db.CatalogAuditEvents.Where(row => row.EntityId == brand).ToListAsync();
        var creation = Assert.Single(audit);
        Assert.Equal(("Brand", "Created", factory.AccountB.Id), (creation.EntityType, creation.Action, creation.ActorId));
        Assert.Contains("\"source\":\"curator\"", Compact(creation.DeltaJson));
    }

    [PostgresFact]
    public async Task Private_alias_override_may_only_point_to_a_proposal_of_its_own_workspace()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        using var b = await LoginAsync(factory.AccountB);
        var chain = await ChainAsync(b);
        async Task<Guid> ProposalAsync(Client client)
            => (await GetAsync(client, $"/api/v1/catalog/proposal-bundles/{await CreateBundleAsync(client, [Brand("b", Suffix())])}"))
                .GetProperty("items")[0].GetProperty("id").GetGuid();
        var own = await ProposalAsync(a);
        var foreign = await ProposalAsync(peer);

        async Task AddOverrideAsync(Guid proposal)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(factory.AccountA.WorkspaceId!.Value);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            db.PrivateAliasOverrides.Add(new PrivateAliasOverride
            {
                Id = Guid.NewGuid(), WorkspaceId = factory.AccountA.WorkspaceId!.Value, ChainId = chain, NormalizedText = $"pelati {Suffix()}",
                NormalizerVersion = "alias-norm-v1", ProposalId = proposal, Status = PrivateAliasStatus.Active,
                ValidFrom = DateOnly.FromDateTime(DateTime.UtcNow), CreatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        await AddOverrideAsync(own);
        var rejected = await Assert.ThrowsAsync<DbUpdateException>(() => AddOverrideAsync(foreign));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<PostgresException>(rejected.InnerException).SqlState);
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------

    private static object Brand(string key, string suffix) => new { key, type = "Brand", name = $"Marca {suffix}", country = "IT" };

    private static object[] Full(string suffix, Guid chain, Guid? withEvidence) =>
    [
        withEvidence is { } receipt
            ? new { key = "b", type = "Brand", name = $"Marca {suffix}", country = "IT", evidence = new { kind = "Receipt", id = receipt } }
            : new { key = "b", type = "Brand", name = $"Marca {suffix}", country = "IT", evidence = (object?)null },
        new { key = "p", type = "CommercialProduct", name = $"Pelati {suffix}", brandKey = "b", merchandiseProductId = Pelati, evidence = (object?)null },
        new { key = "f", type = "ProductFormat", productKey = "p", netQuantity = 400m, netUnit = "g", drainedQuantity = 240.50m, drainedUnit = "g", saleUnit = "pz" },
        new { key = "a", type = "GlobalReceiptAlias", chainId = chain, rawExample = $"PEL MARCA {suffix} 400G", productKey = "p", formatKey = "f" }
    ];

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
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await BodyAsync(response);
    }

    private static Task<JsonElement> BodyAsync(HttpResponseMessage response) => response.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<JsonElement> DecideAsync(Client client, string type, bool authorized, string? reason = null)
    {
        using var response = await SendAsync(client, HttpMethod.Put, $"/api/v1/contributions/{type}", new { authorized, reason });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await BodyAsync(response);
    }

    private static async Task<Guid> CreateBundleAsync(Client client, object[] items)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/v1/catalog/proposals", new { items });
        Assert.True(response.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await BodyAsync(response)).GetProperty("id").GetGuid();
    }

    private sealed record Submitted(Guid Id, long Version, JsonElement[] Items);

    private static async Task<Submitted> SubmittedAsync(Client client, object[] items)
    {
        var id = await CreateBundleAsync(client, items);
        using var response = await SendAsync(client, HttpMethod.Post, $"/api/v1/catalog/proposal-bundles/{id}/submit", new { });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await BodyAsync(response);
        return new Submitted(id, body.GetProperty("version").GetInt64(), body.GetProperty("items").EnumerateArray().ToArray());
    }

    private async Task<Guid> ChainAsync(Client curator)
        => (await CreatedAsync(curator, "/api/v1/catalog/retail-chains", new { canonicalName = $"Catena T24 {Suffix()}", country = "IT" })).GetProperty("id").GetGuid();

    private void AssertSanitized(string text)
    {
        foreach (var secret in new[] { factory.AccountA.WorkspaceId.ToString()!, factory.AccountA.Id.ToString(), factory.AccountA.Email,
                     factory.AccountA.ReceiptId.ToString(), "workspace", "evidence", "actor", "email" })
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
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
        Assert.Fail("The approval never reached the authorization lock.");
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

    private static string Compact(string json) => json.Replace(" ", "", StringComparison.Ordinal);

    private static string Suffix() => Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
}
