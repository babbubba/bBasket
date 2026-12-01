using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>
/// Alias resolver and candidate retrieval over HTTP. "Curator" only publishes global catalog data (it needs no workspace,
/// so the tests do not depend on other tests that deactivate its access); "user" and "peer" are two distinct ordinary
/// workspaces (A and B). Every record uses synthetic names.
/// </summary>
[Collection(nameof(IdentityDatabase))]
public sealed class AliasResolverTests(IdentityDatabase factory)
{
    private const string Classified = "d0000000-0000-4000-8000-000000000001";

    [PostgresFact]
    public async Task A_known_verified_alias_skips_the_resolver_and_only_an_unclassified_product_needs_the_classifier()
    {
        using var world = await World.CreateAsync(factory);
        var classified = await world.ProductAsync("Pelati sintetici", merchandise: true);
        var unclassified = await world.ProductAsync("Fusilli sintetici", merchandise: false);
        await world.AliasAsync("PELATI SINT " + world.Tag, classified);
        await world.AliasAsync("FUSILLI SINT " + world.Tag, unclassified);

        var known = await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = $"pelati  sint. {world.Tag}" });
        Assert.Equal("VerifiedAlias", known.Kind());
        Assert.Equal(classified, known.ProductId());
        Assert.False(known.Bool("needsResolver"));
        Assert.False(known.Bool("needsClassifier"));
        Assert.True(known.Bool("isClassified"));
        Assert.Equal("alias-norm-v1", known.Text("normalizerVersion"));
        Assert.Empty(known.Reasons());

        var needsClassifier = await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = "FUSILLI SINT " + world.Tag });
        Assert.Equal("VerifiedAlias", needsClassifier.Kind());
        Assert.Equal(unclassified, needsClassifier.ProductId());
        Assert.False(needsClassifier.Bool("needsResolver"));
        Assert.True(needsClassifier.Bool("needsClassifier"));
        Assert.False(needsClassifier.Bool("isClassified"));
    }

    [PostgresFact]
    public async Task A_to_B_reuses_the_verified_format_even_when_not_printed_and_flags_a_contradicting_printed_weight()
    {
        using var world = await World.CreateAsync(factory);
        var product = await world.ProductAsync("Pelati sintetici", merchandise: true);
        var format = await world.FormatAsync(product, 400m, "g");
        await world.AliasAsync("PELATI SINT " + world.Tag, product, format);

        // Workspace B prints no weight: the verified format still comes back, sourced from the alias.
        var plain = await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = "PELATI SINT " + world.Tag });
        Assert.Equal(product, plain.ProductId());
        Assert.Equal(format, plain.FormatId());
        Assert.Equal("VerifiedAlias", plain.Text("formatSource"));
        Assert.False(plain.Bool("needsResolver"));
        Assert.False(plain.Bool("needsClassifier"));
        Assert.False(plain.Bool("needsReview"));

        var same = await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = $"PELATI SINT {world.Tag} 400G" });
        Assert.Equal(format, same.FormatId());

        // A printed 380 g contradicts the alias: the product is kept, the format is withheld and a review is raised.
        var changed = await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = $"PELATI SINT {world.Tag} 380G" });
        Assert.Equal("VerifiedAlias", changed.Kind());
        Assert.Equal(product, changed.ProductId());
        Assert.Null(changed.FormatId());
        Assert.Null(changed.NullableText("formatSource"));
        Assert.Contains("FormatEvidenceConflict", changed.Reasons());
        Assert.True(changed.Bool("needsReview"));

        // The curator workspace sees exactly the same global enrichment.
        var other = await world.ResolveAsync(world.Peer, new { chainId = world.ChainX, rawText = "PELATI SINT " + world.Tag });
        Assert.Equal(format, other.FormatId());
    }

    [PostgresFact]
    public async Task Collisions_and_conflicting_levels_never_auto_match_and_overlapping_targets_are_rejected_at_write_time()
    {
        using var world = await World.CreateAsync(factory);
        var first = await world.ProductAsync("Primo sintetico", merchandise: true);
        var second = await world.ProductAsync("Secondo sintetico", merchandise: true);
        var text = "OLIO SINT " + world.Tag;
        var created = await world.AliasAsync(text, first);

        // Same scope/text/validity with another target is a 409; the same target is idempotent enough to repeat.
        using var collision = await world.PostAsync(world.Curator, "/api/v1/catalog/aliases",
            new { chainId = world.ChainX, rawExample = text.ToLowerInvariant(), productId = second });
        Assert.Equal(HttpStatusCode.Conflict, collision.StatusCode);
        Assert.Equal("alias_collision", (await World.BodyAsync(collision)).GetProperty("code").GetString());
        using var repeat = await world.PostAsync(world.Curator, "/api/v1/catalog/aliases",
            new { chainId = world.ChainX, rawExample = text, productId = first });
        Assert.Equal(HttpStatusCode.Created, repeat.StatusCode);
        Assert.Equal(created, (await World.BodyAsync(repeat)).GetProperty("productId").GetGuid());
        // After the first alias is closed the same text may mean something else.
        var closed = await world.AliasAsync("ACETO SINT " + world.Tag, first, validFrom: "2026-01-01", validTo: "2026-02-01");
        Assert.NotEqual(Guid.Empty, closed);
        await world.AliasAsync("ACETO SINT " + world.Tag, second, validFrom: "2026-02-01");

        // Two verified aliases that both match one line (a code-keyed one and a code-less one) are ambiguous.
        await world.AliasAsync("RISO SINT " + world.Tag, first);
        await world.AliasAsync("RISO SINT " + world.Tag, second, printedCode: "k-1");
        var ambiguous = await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = "RISO SINT " + world.Tag, printedCode = "K-1" });
        Assert.Equal("Ambiguous", ambiguous.Kind());
        Assert.Null(ambiguous.ProductId());
        Assert.Contains("AliasCollision", ambiguous.Reasons());
        Assert.True(ambiguous.Bool("needsReview"));
        Assert.Equal(2, ambiguous.Element.GetProperty("candidates").GetArrayLength());
        // Without the printed code only the code-less alias applies.
        var unambiguous = await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = "RISO SINT " + world.Tag });
        Assert.Equal(first, unambiguous.ProductId());

        // A store-specific alias that points elsewhere than the chain-wide one is a conflict, not a silent override.
        await world.AliasAsync("SALE SINT " + world.Tag, first);
        await world.AliasAsync("SALE SINT " + world.Tag, second, storeId: world.StoreX);
        var conflict = await world.ResolveAsync(world.User, new { chainId = world.ChainX, storeId = world.StoreX, rawText = "SALE SINT " + world.Tag });
        Assert.Equal("Conflict", conflict.Kind());
        Assert.Null(conflict.ProductId());
        Assert.Contains("ScopeConflict", conflict.Reasons());
        var chainWide = await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = "SALE SINT " + world.Tag });
        Assert.Equal(first, chainWide.ProductId());
        // A store-specific alias on its own wins for its store and is invisible elsewhere in the chain.
        await world.AliasAsync("MIELE SINT " + world.Tag, second, storeId: world.StoreX);
        var inStore = await world.ResolveAsync(world.User, new { chainId = world.ChainX, storeId = world.StoreX, rawText = "MIELE SINT " + world.Tag });
        Assert.Equal(second, inStore.ProductId());
        var inChain = await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = "MIELE SINT " + world.Tag });
        Assert.Null(inChain.ProductId());

        // A GTIN that disagrees with the alias stops the match.
        var gtin = Gtin(13);
        await world.GtinAsync(second, gtin);
        var disagreement = await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = text, gtin });
        Assert.Equal("Conflict", disagreement.Kind());
        Assert.Null(disagreement.ProductId());
        Assert.Contains("IdentifierConflict", disagreement.Reasons());
        Assert.True(disagreement.Bool("needsReview"));
    }

    [PostgresFact]
    public async Task The_same_raw_text_in_another_chain_or_without_a_chain_is_never_matched()
    {
        using var world = await World.CreateAsync(factory);
        var product = await world.ProductAsync("Pasta sintetica", merchandise: true);
        await world.AliasAsync("PASTA SINT " + world.Tag, product);

        var otherChain = await world.ResolveAsync(world.User, new { chainId = world.ChainY, rawText = "PASTA SINT " + world.Tag });
        Assert.NotEqual("VerifiedAlias", otherChain.Kind());
        Assert.Null(otherChain.ProductId());
        Assert.True(otherChain.Bool("needsResolver"));
        var noChain = await world.ResolveAsync(world.User, new { rawText = "PASTA SINT " + world.Tag });
        Assert.Null(noChain.ProductId());
        Assert.Contains("NoChain", noChain.Reasons());
        Assert.True(noChain.Bool("needsResolver"));
    }

    [PostgresFact]
    public async Task Retailer_codes_are_chain_scoped_and_a_gtin_is_an_identity_across_chains()
    {
        using var world = await World.CreateAsync(factory);
        var product = await world.ProductAsync("Codice sintetico", merchandise: true);
        var other = await world.ProductAsync("Altro sintetico", merchandise: false);
        var format = await world.FormatAsync(product, 500m, "g");
        var code = "CD" + world.Tag;
        using var mapped = await world.PostAsync(world.Curator, "/api/v1/catalog/retailer-product-codes",
            new { chainId = world.ChainX, printedCode = code, productId = product, formatId = format });
        Assert.Equal(HttpStatusCode.Created, mapped.StatusCode);

        var inX = await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = "XX", printedCode = code.ToLowerInvariant() });
        Assert.Equal("RetailerCode", inX.Kind());
        Assert.Equal(product, inX.ProductId());
        Assert.Equal(format, inX.FormatId());
        Assert.Equal("VerifiedIdentifier", inX.Text("formatSource"));
        Assert.False(inX.Bool("needsResolver"));
        var inY = await world.ResolveAsync(world.User, new { chainId = world.ChainY, rawText = "XX", printedCode = code });
        Assert.Null(inY.ProductId());
        var withoutChain = await world.ResolveAsync(world.User, new { rawText = "XX", printedCode = code });
        Assert.Null(withoutChain.ProductId());

        var gtin = Gtin(13);
        await world.GtinAsync(other, gtin);
        foreach (var chain in new Guid?[] { world.ChainX, world.ChainY, null })
        {
            var viaGtin = await world.ResolveAsync(world.User, new { chainId = chain, rawText = "?", gtin = "0" + gtin });
            Assert.Equal("Gtin", viaGtin.Kind());
            Assert.Equal(other, viaGtin.ProductId());
            Assert.True(viaGtin.Bool("needsClassifier"));
        }

        var broken = gtin[..12] + (gtin[12] == '0' ? '1' : '0');
        var invalid = await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = "ZZ", gtin = broken });
        Assert.Contains("InvalidGtin", invalid.Reasons());
        Assert.Null(invalid.ProductId());

        // The code and the GTIN name different products: no auto-match.
        var disagree = await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = "XX", printedCode = code, gtin });
        Assert.Equal("Conflict", disagree.Kind());
        Assert.Null(disagree.ProductId());
        Assert.Contains("IdentifierConflict", disagree.Reasons());
        Assert.False(disagree.Bool("needsResolver"));
    }

    [PostgresFact]
    public async Task A_private_override_is_reused_by_its_workspace_and_never_seen_or_used_by_another()
    {
        using var world = await World.CreateAsync(factory);
        var global = await world.ProductAsync("Globale sintetico", merchandise: true);
        var corrected = await world.ProductAsync("Corretto sintetico", merchandise: false);
        var text = "BISCOTTI SINT " + world.Tag;

        var unresolved = await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = text });
        Assert.Null(unresolved.ProductId());
        using var created = await world.PostAsync(world.User, "/api/v1/catalog/aliases/overrides",
            new { chainId = world.ChainX, rawText = text.ToLowerInvariant(), productId = corrected });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await World.BodyAsync(created);
        var overrideId = body.GetProperty("id").GetGuid();
        Assert.False(body.TryGetProperty("workspaceId", out _));

        var mine = await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = text });
        Assert.Equal("PrivateOverride", mine.Kind());
        Assert.Equal(corrected, mine.ProductId());
        Assert.False(mine.Bool("needsResolver"));
        Assert.True(mine.Bool("needsClassifier"));
        Assert.Equal("PrivateOverride", mine.Kind());
        var theirs = await world.ResolveAsync(world.Peer, new { chainId = world.ChainX, rawText = text });
        Assert.Null(theirs.ProductId());
        Assert.True(theirs.Bool("needsResolver"));
        var otherChain = await world.ResolveAsync(world.User, new { chainId = world.ChainY, rawText = text });
        Assert.Null(otherChain.ProductId());

        Assert.Equal(overrideId, Assert.Single((await world.ReadAsync(world.User, "/api/v1/catalog/aliases/overrides")).EnumerateArray(),
            row => row.GetProperty("normalizedText").GetString() == AliasText(text)).GetProperty("id").GetGuid());
        Assert.DoesNotContain((await world.ReadAsync(world.Peer, "/api/v1/catalog/aliases/overrides")).EnumerateArray(),
            row => row.GetProperty("id").GetGuid() == overrideId);
        using var duplicate = await world.PostAsync(world.User, "/api/v1/catalog/aliases/overrides",
            new { chainId = world.ChainX, rawText = text, productId = global });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using var foreign = await world.PostAsync(world.Peer, $"/api/v1/catalog/aliases/overrides/{overrideId}/retire", new { });
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using var generic = await world.PostAsync(world.User, "/api/v1/catalog/aliases/overrides",
            new { chainId = world.ChainX, rawText = "400G", productId = global });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, generic.StatusCode);

        // A global alias for the same text is overridden privately; the other workspace still gets the global product.
        await world.AliasAsync(text, global);
        Assert.Equal(corrected, (await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = text })).ProductId());
        var curatorView = await world.ResolveAsync(world.Peer, new { chainId = world.ChainX, rawText = text });
        Assert.Equal("VerifiedAlias", curatorView.Kind());
        Assert.Equal(global, curatorView.ProductId());

        using var retired = await world.PostAsync(world.User, $"/api/v1/catalog/aliases/overrides/{overrideId}/retire", new { });
        Assert.Equal(HttpStatusCode.OK, retired.StatusCode);
        Assert.Equal("Retired", (await World.BodyAsync(retired)).GetProperty("status").GetString());
        using var again = await world.PostAsync(world.User, $"/api/v1/catalog/aliases/overrides/{overrideId}/retire", new { });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var afterRetire = await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = text });
        Assert.Equal("VerifiedAlias", afterRetire.Kind());
        Assert.Equal(global, afterRetire.ProductId());
    }

    [PostgresFact]
    public async Task Fuzzy_matches_are_candidates_only_and_generic_text_is_never_auto_matched()
    {
        using var world = await World.CreateAsync(factory);
        var word = "Zibibbo" + world.Tag[..6];
        var product = await world.ProductAsync($"{word} Quasar", merchandise: true);
        var aliasProduct = await world.ProductAsync("Prodotto per alias vicino", merchandise: true);
        await world.AliasAsync($"MARMELLATA {word.ToUpperInvariant()} ALBICOCCA", aliasProduct);

        var byName = await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = $"{word.ToUpperInvariant()} QUASAR 250G" });
        Assert.Equal("Candidates", byName.Kind());
        Assert.Null(byName.ProductId());
        Assert.Null(byName.FormatId());
        Assert.True(byName.Bool("needsResolver"));
        Assert.False(byName.Bool("needsClassifier"));
        var named = Assert.Single(byName.Element.GetProperty("candidates").EnumerateArray(), row => row.GetProperty("productId").GetGuid() == product);
        Assert.Equal("ProductName", named.GetProperty("source").GetString());
        Assert.InRange(named.GetProperty("score").GetDouble(), 0.35, 1.0);

        var byAlias = await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = $"MARMELATA {word.ToUpperInvariant()} ALBICOCA" });
        Assert.Equal("Candidates", byAlias.Kind());
        Assert.Null(byAlias.ProductId());
        Assert.Contains(byAlias.Element.GetProperty("candidates").EnumerateArray(),
            row => row.GetProperty("productId").GetGuid() == aliasProduct && row.GetProperty("source").GetString() == "Alias");
        // The alias is chain-scoped: no alias candidate in another chain.
        var otherChain = await world.ResolveAsync(world.User, new { chainId = world.ChainY, rawText = $"MARMELATA {word.ToUpperInvariant()} ALBICOCA" });
        Assert.DoesNotContain(otherChain.Element.GetProperty("candidates").EnumerateArray(), row => row.GetProperty("source").GetString() == "Alias");

        // A curator cannot publish a generic text, and even a stored one is never used to auto-match.
        using var rejected = await world.PostAsync(world.Curator, "/api/v1/catalog/aliases",
            new { chainId = world.ChainX, rawExample = "POM", productId = product });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal("generic_alias_text", (await World.BodyAsync(rejected)).GetProperty("code").GetString());
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            db.GlobalReceiptAliases.Add(new GlobalReceiptAlias
            {
                Id = Guid.NewGuid(), ChainId = world.ChainX, NormalizedText = "pom", NormalizerVersion = "alias-norm-v1",
                ProductId = product, Status = CatalogStatus.Verified, ValidFrom = new DateOnly(2026, 1, 1)
            });
            await db.SaveChangesAsync();
        }

        var generic = await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = "POM" });
        Assert.Null(generic.ProductId());
        Assert.NotEqual("VerifiedAlias", generic.Kind());
        Assert.Contains("GenericText", generic.Reasons());
        Assert.True(generic.Bool("needsResolver"));
        var weightOnly = await world.ResolveAsync(world.User, new { chainId = world.ChainX, rawText = "400G" });
        Assert.Null(weightOnly.ProductId());
        Assert.Contains("GenericText", weightOnly.Reasons());
    }

    [PostgresFact]
    public async Task Alias_endpoints_enforce_roles_and_validate_input()
    {
        using var world = await World.CreateAsync(factory);
        var product = await world.ProductAsync("Validazione sintetica", merchandise: true);
        var format = await world.FormatAsync(product, 400m, "g");
        var otherProduct = await world.ProductAsync("Altro per validazione", merchandise: true);
        var otherFormat = await world.FormatAsync(otherProduct, 1m, "kg");
        using var forbidden = await world.PostAsync(world.User, "/api/v1/catalog/aliases",
            new { chainId = world.ChainX, rawExample = "VALIDAZIONE " + world.Tag, productId = product });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var wrongFormat = await world.PostAsync(world.Curator, "/api/v1/catalog/aliases",
            new { chainId = world.ChainX, rawExample = "VALIDAZIONE " + world.Tag, productId = product, formatId = otherFormat });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongFormat.StatusCode);
        using var wrongWeight = await world.PostAsync(world.Curator, "/api/v1/catalog/aliases",
            new { chainId = world.ChainX, rawExample = "VALIDAZIONE " + world.Tag + " 380G", productId = product, formatId = format });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongWeight.StatusCode);
        Assert.Equal("format_evidence_conflict", (await World.BodyAsync(wrongWeight)).GetProperty("code").GetString());
        using var storeOfAnotherChain = await world.PostAsync(world.Curator, "/api/v1/catalog/aliases",
            new { chainId = world.ChainY, storeId = world.StoreX, rawExample = "VALIDAZIONE " + world.Tag, productId = product });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, storeOfAnotherChain.StatusCode);
        await world.AliasAsync("VALIDAZIONE " + world.Tag, product, format, printedCode: "v-9");
        await world.AliasAsync("PROPOSTO " + world.Tag, product, status: "Proposed");

        var listed = await world.ReadAsync(world.User, $"/api/v1/catalog/aliases?chainId={world.ChainX}&q=validazione");
        var row = Assert.Single(listed.EnumerateArray());
        Assert.Equal("V-9", row.GetProperty("printedCode").GetString());
        Assert.Equal("alias-norm-v1", row.GetProperty("normalizerVersion").GetString());
        Assert.Empty((await world.ReadAsync(world.User, $"/api/v1/catalog/aliases?chainId={world.ChainX}&q=proposto")).EnumerateArray());
        Assert.Single((await world.ReadAsync(world.Curator, $"/api/v1/catalog/aliases?chainId={world.ChainX}&q=proposto&includeProposed=true")).EnumerateArray());
        using var userOptIn = await world.User.GetAsync($"/api/v1/catalog/aliases?chainId={world.ChainX}&includeProposed=true");
        Assert.Equal(HttpStatusCode.Forbidden, userOptIn.StatusCode);
        using var noChain = await world.User.GetAsync("/api/v1/catalog/aliases");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noChain.StatusCode);

        using var noLines = await world.PostAsync(world.User, "/api/v1/catalog/aliases/resolve", new { lines = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noLines.StatusCode);
        using var storeWithoutChain = await world.PostAsync(world.User, "/api/v1/catalog/aliases/resolve",
            new { lines = new[] { new { storeId = world.StoreX, rawText = "VALIDAZIONE" } } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, storeWithoutChain.StatusCode);

        using var outsider = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(outsider, factory.NoAccess);
        var outsiderToken = await IdentityHttpTests.GetCsrfAsync(outsider);
        using var denied = await World.SendAsync(outsider, "/api/v1/catalog/aliases/resolve",
            new { lines = new[] { new { chainId = world.ChainX, rawText = "VALIDAZIONE" } } }, outsiderToken);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var deniedOverrides = await outsider.GetAsync("/api/v1/catalog/aliases/overrides");
        Assert.Equal(HttpStatusCode.Forbidden, deniedOverrides.StatusCode);
    }

    private static string AliasText(string raw) => bBasket.Domain.Catalog.AliasNormalizer.Normalize(raw);

    /// <summary>A random GTIN of the given length with a valid check digit.</summary>
    private static string Gtin(int length)
    {
        var body = string.Concat(Enumerable.Range(0, length - 1).Select(_ => RandomNumberGenerator.GetInt32(10)));
        var sum = body.Select((digit, index) => (digit - '0') * ((length - 1 - index) % 2 == 1 ? 3 : 1)).Sum();
        return body + (10 - sum % 10) % 10;
    }

    private sealed class World : IDisposable
    {
        private readonly string curatorToken, userToken, peerToken;
        public HttpClient Curator { get; }
        public HttpClient User { get; }
        public HttpClient Peer { get; }
        public Guid ChainX { get; private set; }
        public Guid ChainY { get; private set; }
        public Guid StoreX { get; private set; }
        public string Tag { get; } = Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();

        private World(HttpClient curator, string curatorToken, HttpClient user, string userToken, HttpClient peer, string peerToken)
            => (Curator, this.curatorToken, User, this.userToken, Peer, this.peerToken) = (curator, curatorToken, user, userToken, peer, peerToken);

        public static async Task<World> CreateAsync(IdentityDatabase factory)
        {
            var curator = factory.CreateBrowser();
            var user = factory.CreateBrowser();
            await IdentityHttpTests.LoginAsync(curator, factory.AccountB);
            var peer = factory.CreateBrowser();
            await IdentityHttpTests.LoginAsync(user, factory.AccountA);
            await IdentityHttpTests.LoginAsync(peer, factory.PeerWorkspace);
            var world = new World(curator, await IdentityHttpTests.GetCsrfAsync(curator), user, await IdentityHttpTests.GetCsrfAsync(user),
                peer, await IdentityHttpTests.GetCsrfAsync(peer));
            world.ChainX = (await world.CreatedAsync("/api/v1/catalog/retail-chains", new { canonicalName = "Alias X " + world.Tag, country = "IT" }))
                .GetProperty("id").GetGuid();
            world.ChainY = (await world.CreatedAsync("/api/v1/catalog/retail-chains", new { canonicalName = "Alias Y " + world.Tag, country = "IT" }))
                .GetProperty("id").GetGuid();
            world.StoreX = (await world.CreatedAsync("/api/v1/catalog/stores",
                new { chainId = world.ChainX, storeCode = "S" + world.Tag, address = "Via Alias 1" })).GetProperty("id").GetGuid();
            return world;
        }

        public async Task<Guid> ProductAsync(string name, bool merchandise)
            => (await CreatedAsync("/api/v1/catalog/products", new
            {
                canonicalName = $"{name} {Tag}", merchandiseProductId = merchandise ? Guid.Parse(Classified) : (Guid?)null
            })).GetProperty("id").GetGuid();

        public async Task<Guid> FormatAsync(Guid product, decimal quantity, string unit)
            => (await CreatedAsync($"/api/v1/catalog/products/{product}/formats", new { netQuantity = quantity, netUnit = unit, saleUnit = "pz" }))
                .GetProperty("id").GetGuid();

        public async Task GtinAsync(Guid product, string gtin)
            => await CreatedAsync($"/api/v1/catalog/products/{product}/identifiers", new { gtin });

        public async Task<Guid> AliasAsync(string rawExample, Guid product, Guid? format = null, Guid? storeId = null,
            string? printedCode = null, string? validFrom = null, string? validTo = null, string? status = null)
            => (await CreatedAsync("/api/v1/catalog/aliases", new
            {
                chainId = ChainX, storeId, printedCode, rawExample, productId = product, formatId = format, validFrom, validTo, status
            })).GetProperty("productId").GetGuid();

        public async Task<Resolution> ResolveAsync(HttpClient client, object line)
        {
            using var response = await SendAsync(client, "/api/v1/catalog/aliases/resolve", new { lines = new[] { line } },
                TokenOf(client));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return new Resolution((await BodyAsync(response)).GetProperty("lines")[0].Clone());
        }

        public Task<HttpResponseMessage> PostAsync(HttpClient client, string url, object payload)
            => SendAsync(client, url, payload, TokenOf(client));

        public async Task<JsonElement> ReadAsync(HttpClient client, string url)
        {
            using var response = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await BodyAsync(response);
        }

        private async Task<JsonElement> CreatedAsync(string url, object payload)
        {
            using var response = await SendAsync(Curator, url, payload, curatorToken);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return await BodyAsync(response);
        }

        public static async Task<HttpResponseMessage> SendAsync(HttpClient client, string url, object payload, string token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(payload) };
            request.Headers.Add("X-CSRF-TOKEN", token);
            return await client.SendAsync(request);
        }

        public static Task<JsonElement> BodyAsync(HttpResponseMessage response) => response.Content.ReadFromJsonAsync<JsonElement>();

        private string TokenOf(HttpClient client)
            => ReferenceEquals(client, Curator) ? curatorToken : ReferenceEquals(client, Peer) ? peerToken : userToken;

        public void Dispose() { Curator.Dispose(); User.Dispose(); Peer.Dispose(); }
    }

    private readonly record struct Resolution(JsonElement Element)
    {
        public string Kind() => Element.GetProperty("kind").GetString()!;
        public Guid? ProductId() => Element.GetProperty("productId").ValueKind == JsonValueKind.Null ? null : Element.GetProperty("productId").GetGuid();
        public Guid? FormatId() => Element.GetProperty("formatId").ValueKind == JsonValueKind.Null ? null : Element.GetProperty("formatId").GetGuid();
        public bool Bool(string name) => Element.GetProperty(name).GetBoolean();
        public string Text(string name) => Element.GetProperty(name).GetString()!;
        public string? NullableText(string name) => Element.GetProperty(name).GetString();
        public string[] Reasons() => Element.GetProperty("reasons").EnumerateArray().Select(row => row.GetString()!).ToArray();
    }
}
