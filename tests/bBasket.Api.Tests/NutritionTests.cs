using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using bBasket.Domain.Nutrition;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.NutritionExtraction;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SkiaSharp;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>T30 domain rules: units, qualifiers, bases, duplicates, plausibility warnings and conversion.</summary>
public sealed class NutritionValidationTests
{
    private static NutritionValueInput V(string nutrient, decimal? value, string unit, string? qualifier = null, decimal? bound = null)
        => new(nutrient, value, bound, unit, qualifier, null);

    private static NutritionBasisInput Per100g(params NutritionValueInput[] values) => new("Per100g", null, null, null, values);

    private static NutritionDraftInput Table(params NutritionBasisInput[] bases) => new(null, bases);

    private static string Reject(NutritionDraftInput input)
        => Assert.Throws<NutritionValidationException>(() => NutritionValidator.Validate(input, true)).Code;

    [Fact]
    public void Columns_per_100g_and_portions_with_and_without_a_declared_denominator_are_kept_apart()
    {
        var result = NutritionValidator.Validate(Table(
            new NutritionBasisInput("Portion", null, null, "1 fetta", [V("fat", 3m, "g")]),
            new NutritionBasisInput("Portion", 30m, "g", "30 g", [V("fat", 3m, "g")]),
            Per100g(V("fat", 10m, "g"), V("energy_kj", 1500m, "kJ"), V("energy_kcal", 360m, "kcal"))), true);

        Assert.Equal(["Per100g", "Portion", "Portion"], result.Profile.Bases.Select(basis => basis.Kind.ToString()).ToArray());
        Assert.Equal((100m, "g"), (result.Profile.Bases[0].BaseQuantity, result.Profile.Bases[0].BaseUnit));
        Assert.Equal((30m, "g"), (result.Profile.Bases[1].BaseQuantity, result.Profile.Bases[1].BaseUnit));
        Assert.Null(result.Profile.Bases[2].BaseQuantity);
        Assert.Null(result.Profile.Bases[2].BaseUnit);
        // Energy is two independent nutrients, never derived one from the other.
        Assert.Equal(["energy_kcal", "energy_kj", "fat"], result.Profile.Bases[0].Values.Select(value => value.Nutrient).ToArray());
        Assert.Equal("invalid_basis_quantity", Reject(Table(new NutritionBasisInput("Portion", 30m, null, null, [V("fat", 1m, "g")]))));
        Assert.Equal("invalid_basis_quantity", Reject(Table(new NutritionBasisInput("Per100g", 50m, "g", null, [V("fat", 1m, "g")]))));
        Assert.Equal("duplicate_basis", Reject(Table(Per100g(V("fat", 1m, "g")), Per100g(V("fat", 2m, "g")))));
    }

    [Fact]
    public void Trace_unknown_and_less_than_never_become_numbers_and_null_is_not_zero()
    {
        var result = NutritionValidator.Validate(Table(Per100g(
            V("vitamin_d", null, "ug", "Trace"), V("fibre", null, "g", "Unknown"), V("salt", null, "g", "LessThan", 0.01m),
            V("trans_fat", 0m, "g"), V("iron", 1.4m, "mg"))), true);
        var values = result.Profile.Bases[0].Values.ToDictionary(value => value.Nutrient);
        Assert.Null(values["vitamin_d"].Value);
        Assert.Equal(NutritionQualifier.Trace, values["vitamin_d"].Qualifier);
        Assert.Null(values["fibre"].Value);
        Assert.Equal((null, 0.01m, NutritionQualifier.LessThan), (values["salt"].Value, values["salt"].Bound, values["salt"].Qualifier));
        // An explicit printed zero is a value; the absence of one is not.
        Assert.Equal((0m, NutritionQualifier.Exact), (values["trans_fat"].Value, values["trans_fat"].Qualifier));

        Assert.Equal("value_not_allowed", Reject(Table(Per100g(V("fibre", 0m, "g", "Trace")))));
        Assert.Equal("value_not_allowed", Reject(Table(Per100g(V("fibre", 0m, "g", "Unknown")))));
        Assert.Equal("value_required", Reject(Table(Per100g(V("fibre", null, "g")))));
        Assert.Equal("bound_required", Reject(Table(Per100g(V("salt", null, "g", "LessThan")))));
        Assert.Equal("bound_required", Reject(Table(Per100g(V("salt", null, "g", "LessThan", 0m)))));
        Assert.Equal("value_not_allowed", Reject(Table(Per100g(V("salt", 0.1m, "g", "LessThan", 0.5m)))));
        Assert.Equal("bound_not_allowed", Reject(Table(Per100g(V("salt", 0.1m, "g", "Exact", 0.5m)))));
        Assert.Equal("negative_value", Reject(Table(Per100g(V("fat", -1m, "g")))));
        Assert.Equal("negative_value", Reject(Table(Per100g(V("salt", null, "g", "LessThan", -1m)))));
    }

    [Fact]
    public void Salt_and_sodium_are_different_nutrients_with_their_own_units()
    {
        var result = NutritionValidator.Validate(Table(Per100g(V("salt", 0.5m, "g"), V("sodium", 200m, "mg"))), true);
        Assert.Equal(["salt", "sodium"], result.Profile.Bases[0].Values.Select(value => value.Nutrient).ToArray());
        Assert.Equal("invalid_unit", Reject(Table(Per100g(V("salt", 500m, "mg")))));
        Assert.Equal("invalid_unit", Reject(Table(Per100g(V("energy_kj", 360m, "kcal")))));
        Assert.Equal("invalid_unit", Reject(Table(Per100g(V("energy_kcal", 1500m, "kJ")))));
        Assert.Equal("unknown_nutrient", Reject(Table(Per100g(V("fantasy", 1m, "g")))));
        Assert.Equal("unit_required", Reject(Table(Per100g(new NutritionValueInput("fat", 1m, null, null, null, null)))));
        // Micrograms are accepted in their usual spellings and stored uniformly.
        var micro = NutritionValidator.Validate(Table(Per100g(V("vitamin_d", 2.5m, "µg"), V("iodine", 30m, "mcg"))), true);
        Assert.All(micro.Profile.Bases[0].Values, value => Assert.Equal("ug", value.Unit));
    }

    [Fact]
    public void A_nutrient_appears_once_per_basis_whatever_its_unit()
    {
        Assert.Equal("duplicate_nutrient", Reject(Table(Per100g(V("fat", 1m, "g"), V("fat", 2m, "g")))));
        Assert.Equal("duplicate_nutrient", Reject(Table(Per100g(V("sodium", 1m, "g"), V("sodium", 200m, "mg")))));
        // The same nutrient on another basis is the whole point of several columns.
        _ = NutritionValidator.Validate(Table(Per100g(V("fat", 10m, "g")),
            new NutritionBasisInput("Portion", 30m, "g", null, [V("fat", 3m, "g")])), true);
    }

    [Fact]
    public void Plausibility_is_a_warning_on_the_same_basis_with_rounding_tolerance()
    {
        var bad = NutritionValidator.Validate(Table(Per100g(V("fat", 10m, "g"), V("saturated_fat", 12m, "g"),
            V("carbohydrate", 5m, "g"), V("sugars", 9m, "g"))), true);
        Assert.Equal(["saturated_fat", "sugars"], bad.Warnings.Select(warning => warning.Nutrient).Order().ToArray());
        Assert.All(bad.Warnings, warning => Assert.Equal("exceeds_parent", warning.Code));

        var rounded = NutritionValidator.Validate(Table(Per100g(V("fat", 10m, "g"), V("saturated_fat", 10.1m, "g"),
            V("carbohydrate", 5.1m, "g"), V("sugars", 5.2m, "g"))), true);
        Assert.Empty(rounded.Warnings);

        // Never compared across columns, and never when a bound or unknown stands in for the parent.
        var crossBasis = NutritionValidator.Validate(Table(Per100g(V("fat", 10m, "g")),
            new NutritionBasisInput("Portion", 30m, "g", null, [V("saturated_fat", 12m, "g")])), true);
        Assert.Empty(crossBasis.Warnings);
        var bounded = NutritionValidator.Validate(Table(Per100g(V("fat", null, "g", "LessThan", 0.5m), V("saturated_fat", 2m, "g"))), true);
        Assert.Empty(bounded.Warnings);

        var tooMuch = NutritionValidator.Validate(Table(Per100g(V("fat", 60m, "g"), V("carbohydrate", 60m, "g"))), true);
        Assert.Contains(tooMuch.Warnings, warning => warning.Code == "macros_exceed_basis");
    }

    [Fact]
    public void Columns_convert_only_with_a_declared_denominator_of_the_same_unit()
    {
        NutritionBasisData Basis(NutritionBasisKind kind, decimal? quantity, string? unit) => new(kind, quantity, unit, null, []);
        var hundred = Basis(NutritionBasisKind.Per100g, 100m, "g");
        Assert.Equal(0.3m, NutritionConversion.ScaleFactor(hundred, Basis(NutritionBasisKind.Portion, 30m, "g")));
        Assert.Null(NutritionConversion.ScaleFactor(hundred, Basis(NutritionBasisKind.Portion, null, null)));
        Assert.Null(NutritionConversion.ScaleFactor(Basis(NutritionBasisKind.Portion, null, null), hundred));
        Assert.Null(NutritionConversion.ScaleFactor(hundred, Basis(NutritionBasisKind.Portion, 250m, "ml")));
        var drained = Basis(NutritionBasisKind.Per100gDrained, 100m, "g");
        Assert.Null(NutritionConversion.ScaleFactor(hundred, drained));
        Assert.Null(NutritionConversion.ScaleFactor(drained, Basis(NutritionBasisKind.Portion, 30m, "g")));
    }

    [Fact]
    public void Printed_text_is_sanitized_and_bounded()
    {
        var text = NutritionValidator.SanitizeText("  Grassi\t\r\n di cui   saturi \u0007 ", 120);
        Assert.Equal("Grassi di cui saturi", text);
        Assert.Null(NutritionValidator.SanitizeText(" \t ", 120));
        Assert.Equal(120, NutritionValidator.SanitizeText(new string('x', 500), 120)!.Length);
    }
}

/// <summary>T30 manual path: private captures, authorized submission, curator approval, versions and revocation.</summary>
[Collection(nameof(IdentityDatabase))]
public sealed class NutritionTests(IdentityDatabase factory)
{
    private sealed record Client(HttpClient Http, string Token) : IDisposable
    {
        public void Dispose() => Http.Dispose();
    }

    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    [PostgresFact]
    public async Task Manual_capture_keeps_columns_qualifiers_and_warnings_and_stays_private_to_its_workspace()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        using var member = await LoginAsync(factory.CuratorMember);
        using var curator = await LoginAsync(factory.AccountB);
        var (product, format) = await NewProductAsync(curator);

        var key = Guid.NewGuid().ToString("N");
        using var created = await SendAsync(a, HttpMethod.Post, "/api/v1/nutrition/captures", new { productId = product, formatId = format, draft = Label(Today.AddDays(-60)) }, key);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var capture = await BodyAsync(created);
        var id = capture.GetProperty("id").GetGuid();
        Assert.Equal(("Draft", "Manual"), (capture.GetProperty("status").GetString(), capture.GetProperty("origin").GetString()));
        Assert.Equal(JsonValueKind.Null, capture.GetProperty("bundleId").ValueKind);

        // Idempotency-Key: the replay is the same capture, not a second one.
        using var replay = await SendAsync(a, HttpMethod.Post, "/api/v1/nutrition/captures", new { productId = product, formatId = format, draft = Label(Today.AddDays(-60)) }, key);
        Assert.Equal("true", replay.Headers.GetValues("Idempotent-Replayed").Single());
        Assert.Equal(id, (await BodyAsync(replay)).GetProperty("id").GetGuid());
        Assert.Single((await GetAsync(a, $"/api/v1/nutrition/captures?productId={product}")).EnumerateArray());
        using var otherPayload = await SendAsync(a, HttpMethod.Post, "/api/v1/nutrition/captures", new { productId = product }, key);
        Assert.Equal(HttpStatusCode.Conflict, otherPayload.StatusCode);

        // Per 100 g and per portion side by side, a portion without a declared denominator, qualifiers kept as printed.
        var read = await GetAsync(a, $"/api/v1/nutrition/captures/{id}");
        var bases = read.GetProperty("draft").GetProperty("bases").EnumerateArray().ToArray();
        Assert.Equal(["Per100g", "Portion", "Portion"], bases.Select(basis => basis.GetProperty("kind").GetString()!).ToArray());
        Assert.Equal(100m, bases[0].GetProperty("baseQuantity").GetDecimal());
        Assert.Equal(30m, bases[1].GetProperty("baseQuantity").GetDecimal());
        Assert.Equal(JsonValueKind.Null, bases[2].GetProperty("baseQuantity").ValueKind);
        Assert.Equal(JsonValueKind.Null, bases[2].GetProperty("baseUnit").ValueKind);
        var per100 = bases[0].GetProperty("values").EnumerateArray().ToDictionary(value => value.GetProperty("nutrient").GetString()!);
        Assert.Equal(0.5m, per100["salt"].GetProperty("value").GetDecimal());
        Assert.Equal((200m, "mg"), (per100["sodium"].GetProperty("value").GetDecimal(), per100["sodium"].GetProperty("unit").GetString()));
        Assert.Equal(("Exact", 0m), (per100["trans_fat"].GetProperty("qualifier").GetString(), per100["trans_fat"].GetProperty("value").GetDecimal()));
        Assert.Equal(("Unknown", JsonValueKind.Null), (per100["fibre"].GetProperty("qualifier").GetString(), per100["fibre"].GetProperty("value").ValueKind));
        Assert.Equal(("Trace", JsonValueKind.Null), (per100["vitamin_d"].GetProperty("qualifier").GetString(), per100["vitamin_d"].GetProperty("value").ValueKind));
        var portion = bases[1].GetProperty("values").EnumerateArray().Single(value => value.GetProperty("nutrient").GetString() == "salt");
        Assert.Equal(("LessThan", 0.15m, JsonValueKind.Null), (portion.GetProperty("qualifier").GetString(), portion.GetProperty("bound").GetDecimal(), portion.GetProperty("value").ValueKind));
        Assert.Empty(read.GetProperty("warnings").EnumerateArray());

        // Rules are enforced on every save.
        async Task<string> RejectedAsync(object draft)
        {
            using var response = await SendAsync(a, HttpMethod.Put, $"/api/v1/nutrition/captures/{id}", new { formatId = format, draft });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            return (await BodyAsync(response)).GetProperty("code").GetString()!;
        }
        Assert.Equal("duplicate_nutrient", await RejectedAsync(OneColumn(Value("fat", 1m, "g"), Value("fat", 2m, "g"))));
        Assert.Equal("duplicate_nutrient", await RejectedAsync(OneColumn(Value("sodium", 1m, "g"), Value("sodium", 200m, "mg"))));
        Assert.Equal("value_required", await RejectedAsync(OneColumn(Value("fat", null, "g"))));
        Assert.Equal("value_not_allowed", await RejectedAsync(OneColumn(Value("fat", 0m, "g", "Trace"))));
        Assert.Equal("negative_value", await RejectedAsync(OneColumn(Value("fat", -0.1m, "g"))));
        Assert.Equal("invalid_unit", await RejectedAsync(OneColumn(Value("salt", 500m, "mg"))));
        Assert.Equal("unknown_nutrient", await RejectedAsync(OneColumn(Value("magic", 1m, "g"))));
        // The stored draft is untouched by the rejected saves.
        Assert.Equal(read.GetProperty("version").GetInt64(), (await GetAsync(a, $"/api/v1/nutrition/captures/{id}")).GetProperty("version").GetInt64());

        // A plausibility concern is a warning, not an error, and only on the same basis.
        using var warned = await SendAsync(a, HttpMethod.Put, $"/api/v1/nutrition/captures/{id}", new
        {
            expectedVersion = read.GetProperty("version").GetInt64(), formatId = format,
            draft = OneColumn(Value("fat", 10m, "g"), Value("saturated_fat", 12m, "g"), Value("carbohydrate", 30m, "g"), Value("sugars", 5m, "g"))
        });
        Assert.Equal(HttpStatusCode.OK, warned.StatusCode);
        var warning = Assert.Single((await BodyAsync(warned)).GetProperty("warnings").EnumerateArray());
        Assert.Equal(("exceeds_parent", "saturated_fat", "Per100g"), (warning.GetProperty("code").GetString(), warning.GetProperty("nutrient").GetString(), warning.GetProperty("basis").GetString()));
        using var stale = await SendAsync(a, HttpMethod.Put, $"/api/v1/nutrition/captures/{id}", new { expectedVersion = 1, formatId = format, draft = Label(Today) });
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);

        // Private: no other workspace, no curator (with or without a workspace) can read, change, submit or list it.
        foreach (var other in new[] { peer, member })
        {
            using var get = await other.Http.GetAsync($"/api/v1/nutrition/captures/{id}");
            Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
            using var put = await SendAsync(other, HttpMethod.Put, $"/api/v1/nutrition/captures/{id}", new { draft = Label(Today) });
            Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
            using var submit = await SendAsync(other, HttpMethod.Post, $"/api/v1/nutrition/captures/{id}/submit", new { });
            Assert.Equal(HttpStatusCode.NotFound, submit.StatusCode);
            using var delete = await SendAsync(other, HttpMethod.Delete, $"/api/v1/nutrition/captures/{id}", new { });
            Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
            Assert.DoesNotContain((await GetAsync(other, "/api/v1/nutrition/captures")).EnumerateArray(), row => row.GetProperty("id").GetGuid() == id);
        }
        // The curator account of this fixture has no workspace of its own (403) or, if it kept one, no access to this capture (404).
        using var curatorOnly = await curator.Http.GetAsync($"/api/v1/nutrition/captures/{id}");
        Assert.True(curatorOnly.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, curatorOnly.StatusCode.ToString());
        // Nothing approved yet: nobody reads any profile of this product.
        Assert.Empty((await GetAsync(peer, $"/api/v1/catalog/products/{product}/nutrition")).EnumerateArray());

        using var discarded = await SendAsync(a, HttpMethod.Delete, $"/api/v1/nutrition/captures/{id}", new { });
        Assert.Equal(HttpStatusCode.NoContent, discarded.StatusCode);
        using var gone = await a.Http.GetAsync($"/api/v1/nutrition/captures/{id}");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [PostgresFact]
    public async Task Submission_needs_the_nutrition_authorization_and_approval_publishes_a_sanitized_global_profile()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        using var curator = await LoginAsync(factory.AccountB);
        var (product, format) = await NewProductAsync(curator);
        await DecideAsync(a, "Nutrition", false);
        var id = await CreateCaptureAsync(a, product, format, Label(Today.AddDays(-60)));

        using var early = await SendAsync(a, HttpMethod.Post, $"/api/v1/nutrition/captures/{id}/submit", new { });
        Assert.Equal(HttpStatusCode.Forbidden, early.StatusCode);
        Assert.Equal("authorization_required", (await BodyAsync(early)).GetProperty("code").GetString());
        var untouched = await GetAsync(a, $"/api/v1/nutrition/captures/{id}");
        Assert.Equal("Draft", untouched.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, untouched.GetProperty("bundleId").ValueKind);
        Assert.DoesNotContain((await GetAsync(a, "/api/v1/catalog/proposals")).EnumerateArray(),
            row => row.GetProperty("items").EnumerateArray().Any(item => item.GetProperty("evidenceId").ValueKind == JsonValueKind.String &&
                item.GetProperty("evidenceId").GetGuid() == id));
        // An incomplete table cannot be submitted either, whatever the authorization.
        await DecideAsync(a, "Nutrition", true);
        var empty = await CreateCaptureAsync(a, product, null, new { bases = Array.Empty<object>() });
        using var incomplete = await SendAsync(a, HttpMethod.Post, $"/api/v1/nutrition/captures/{empty}/submit", new { });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, incomplete.StatusCode);
        Assert.Equal("basis_required", (await BodyAsync(incomplete)).GetProperty("code").GetString());

        var submitKey = Guid.NewGuid().ToString("N");
        using var submitted = await SendAsync(a, HttpMethod.Post, $"/api/v1/nutrition/captures/{id}/submit", new { }, submitKey);
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        var view = await BodyAsync(submitted);
        Assert.Equal(("Submitted", "Submitted"), (view.GetProperty("status").GetString(), view.GetProperty("bundleStatus").GetString()));
        var bundle = view.GetProperty("bundleId").GetGuid();
        using var replay = await SendAsync(a, HttpMethod.Post, $"/api/v1/nutrition/captures/{id}/submit", new { }, submitKey);
        Assert.Equal("true", replay.Headers.GetValues("Idempotent-Replayed").Single());
        using var again = await SendAsync(a, HttpMethod.Post, $"/api/v1/nutrition/captures/{id}/submit", new { });
        Assert.Equal(bundle, (await BodyAsync(again)).GetProperty("bundleId").GetGuid());
        using var edit = await SendAsync(a, HttpMethod.Put, $"/api/v1/nutrition/captures/{id}", new { formatId = format, draft = Label(Today) });
        Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);

        // The curator sees the table and the product, never the workspace, the capture or any image.
        var queue = await GetAsync(curator, "/api/v1/catalog/review/proposal-bundles");
        var summary = Assert.Single(queue.EnumerateArray(), row => row.GetProperty("id").GetGuid() == bundle);
        Assert.Equal(["NutritionProfile"], summary.GetProperty("types").EnumerateArray().Select(type => type.GetString()!).ToArray());
        var review = await GetAsync(curator, $"/api/v1/catalog/review/proposal-bundles/{bundle}");
        var item = Assert.Single(review.GetProperty("items").EnumerateArray());
        Assert.Equal("NutritionProfile", item.GetProperty("type").GetString());
        Assert.Equal(3, item.GetProperty("fields").GetProperty("profile").GetProperty("bases").GetArrayLength());
        // Italian one-liner without the type word (the client shows «Valori nutrizionali» before it).
        Assert.Equal("per 100 g (12 valori), porzione 30 g (2 valori), porzione 1 biscotto (1 valore)", item.GetProperty("description").GetString());
        AssertPrivate(review.GetRawText(), id);
        using var ordinary = await a.Http.GetAsync($"/api/v1/catalog/review/proposal-bundles/{bundle}");
        Assert.Equal(HttpStatusCode.Forbidden, ordinary.StatusCode);
        // The generic proposal endpoint cannot be used to forge a nutrition proposal.
        using var forged = await SendAsync(a, HttpMethod.Post, "/api/v1/catalog/proposals", new { items = new[] { new { key = "n", type = "NutritionProfile" } } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, forged.StatusCode);

        var mapping = await ApproveAsync(curator, bundle, review.GetProperty("version").GetInt64());
        var profile = mapping.GetProperty("mappings").EnumerateArray().Single().GetProperty("canonicalId").GetGuid();
        Assert.Equal("NutritionProfile", mapping.GetProperty("mappings")[0].GetProperty("type").GetString());

        // Everybody with catalog access reads the same approved profile; the private source and image stay private.
        var viaPeer = await GetAsync(peer, $"/api/v1/catalog/products/{product}/nutrition");
        var viaA = await GetAsync(a, $"/api/v1/catalog/products/{product}/nutrition");
        Assert.Equal(viaA.GetRawText(), viaPeer.GetRawText());
        var approved = Assert.Single(viaPeer.EnumerateArray());
        Assert.Equal((profile, product, format, 1, "Verified"), (approved.GetProperty("id").GetGuid(), approved.GetProperty("productId").GetGuid(),
            approved.GetProperty("formatId").GetGuid(), approved.GetProperty("version").GetInt32(), approved.GetProperty("status").GetString()));
        Assert.Equal(JsonValueKind.Null, approved.GetProperty("validTo").ValueKind);
        var bases = approved.GetProperty("bases").EnumerateArray().ToArray();
        Assert.Equal(["Per100g", "Portion", "Portion"], bases.Select(basis => basis.GetProperty("kind").GetString()!).ToArray());
        Assert.Equal(JsonValueKind.Null, bases[2].GetProperty("baseQuantity").ValueKind);
        var salt = bases[0].GetProperty("values").EnumerateArray().Single(value => value.GetProperty("nutrient").GetString() == "salt");
        Assert.Equal(0.5m, salt.GetProperty("value").GetDecimal());
        AssertPrivate(viaPeer.GetRawText(), id);
        foreach (var forbidden in new[] { "image", "bundle", "proposal", "evidence", "capture" })
            Assert.DoesNotContain(forbidden, viaPeer.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // The owner follows the review and finds the global profile; the audit and the source are recorded.
        var own = await GetAsync(a, $"/api/v1/nutrition/captures/{id}");
        Assert.Equal(("Approved", profile), (own.GetProperty("bundleStatus").GetString(), own.GetProperty("profileId").GetGuid()));
        var source = Assert.Single((await GetAsync(a, "/api/v1/contributions/sources")).EnumerateArray(), row => row.GetProperty("canonicalId").GetGuid() == profile);
        Assert.Equal(("NutritionProfile", "Active"), (source.GetProperty("canonicalType").GetString(), source.GetProperty("status").GetString()));
        Assert.DoesNotContain((await GetAsync(peer, "/api/v1/contributions/sources")).EnumerateArray(), row => row.GetProperty("canonicalId").GetGuid() == profile);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var audit = await db.CatalogAuditEvents.Where(row => row.EntityId == profile).ToListAsync();
            Assert.Contains(audit, row => row is { Action: "Created", EntityType: "NutritionProfile" } && row.ActorId == factory.AccountB.Id);
            Assert.DoesNotContain(audit, row => row.DeltaJson.Contains(factory.AccountA.WorkspaceId.ToString()!, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(CatalogOrigin.Contribution, (await db.CatalogRecordMetas.SingleAsync(row => row.EntityId == profile)).Origin);
        }

        // Re-approving returns the same mapping and publishes nothing twice.
        using var reapprove = await SendAsync(curator, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle}/approve", new { expectedVersion = review.GetProperty("version").GetInt64() });
        Assert.Equal(HttpStatusCode.OK, reapprove.StatusCode);
        Assert.Single((await GetAsync(peer, $"/api/v1/catalog/products/{product}/nutrition")).EnumerateArray());
        await DecideAsync(a, "Nutrition", false);
    }

    [PostgresFact]
    public async Task A_new_version_supersedes_the_previous_one_without_altering_it()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        using var curator = await LoginAsync(factory.AccountB);
        var (product, format) = await NewProductAsync(curator);
        await DecideAsync(a, "Nutrition", true);

        var first = await PublishAsync(a, curator, product, format, Label(Today.AddDays(-60)));
        var changed = new
        {
            validFrom = Today.AddDays(-30),
            bases = new object[] { Basis("Per100g", [Value("fat", 11m, "g"), Value("energy_kj", 1550m, "kJ")]) }
        };
        var second = await PublishAsync(a, curator, product, format, changed);
        Assert.NotEqual(first, second);

        var history = (await GetAsync(peer, $"/api/v1/catalog/products/{product}/nutrition?includeHistory=true")).EnumerateArray().ToArray();
        Assert.Equal([2, 1], history.Select(row => row.GetProperty("version").GetInt32()).ToArray());
        var (newer, older) = (history[0], history[1]);
        Assert.Equal(JsonValueKind.Null, newer.GetProperty("validTo").ValueKind);
        Assert.Equal(Today.AddDays(-30).ToString("yyyy-MM-dd"), older.GetProperty("validTo").GetString());
        Assert.Equal(Today.AddDays(-60).ToString("yyyy-MM-dd"), older.GetProperty("validFrom").GetString());
        // The old version still reads exactly as approved: same columns, same values.
        Assert.Equal(3, older.GetProperty("bases").GetArrayLength());
        var fat = older.GetProperty("bases")[0].GetProperty("values").EnumerateArray().Single(value => value.GetProperty("nutrient").GetString() == "fat");
        Assert.Equal(10m, fat.GetProperty("value").GetDecimal());
        Assert.Equal(1, newer.GetProperty("bases").GetArrayLength());
        // Only the current version is served by default.
        var current = Assert.Single((await GetAsync(peer, $"/api/v1/catalog/products/{product}/nutrition")).EnumerateArray());
        Assert.Equal(2, current.GetProperty("version").GetInt32());

        // A profile of another format (or of no format) is its own series: nothing is extended to it automatically.
        var generic = await PublishAsync(a, curator, product, null, Label(Today.AddDays(-10)));
        var all = (await GetAsync(peer, $"/api/v1/catalog/products/{product}/nutrition")).EnumerateArray().ToArray();
        Assert.Equal(2, all.Length);
        Assert.Contains(all, row => row.GetProperty("id").GetGuid() == generic && row.GetProperty("version").GetInt32() == 1 &&
                                    row.GetProperty("formatId").ValueKind == JsonValueKind.Null);
        Assert.Contains(all, row => row.GetProperty("id").GetGuid() == second && row.GetProperty("formatId").GetGuid() == format);

        // A version dated before the current one cannot supersede it (the approval fails and publishes nothing).
        var stale = await CreateCaptureAsync(a, product, format, Label(Today.AddDays(-90)));
        using var submitted = await SendAsync(a, HttpMethod.Post, $"/api/v1/nutrition/captures/{stale}/submit", new { });
        var bundle = (await BodyAsync(submitted)).GetProperty("bundleId").GetGuid();
        var review = await GetAsync(curator, $"/api/v1/catalog/review/proposal-bundles/{bundle}");
        using var rejected = await SendAsync(curator, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle}/approve", new { expectedVersion = review.GetProperty("version").GetInt64() });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal("validity_before_current", (await BodyAsync(rejected)).GetProperty("code").GetString());
        Assert.Equal(2, (await GetAsync(peer, $"/api/v1/catalog/products/{product}/nutrition?includeHistory=true")).EnumerateArray().Count(row => row.GetProperty("formatId").ValueKind != JsonValueKind.Null));
        await DecideAsync(a, "Nutrition", false);
    }

    [PostgresFact]
    public async Task Revoking_the_nutrition_authorization_suspends_a_sole_source_profile_and_returns_pending_bundles_to_draft()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        using var curator = await LoginAsync(factory.AccountB);
        var (product, _) = await NewProductAsync(curator, withFormat: false);
        var (pending, _) = await NewProductAsync(curator, withFormat: false);
        await DecideAsync(a, "Nutrition", true);
        var profile = await PublishAsync(a, curator, product, null, Label(Today.AddDays(-20)));
        Assert.Single((await GetAsync(peer, $"/api/v1/catalog/products/{product}/nutrition")).EnumerateArray());

        // A second table is still waiting for review when the authorization is withdrawn.
        var waiting = await CreateCaptureAsync(a, pending, null, Label(Today.AddDays(-20)));
        using var submitted = await SendAsync(a, HttpMethod.Post, $"/api/v1/nutrition/captures/{waiting}/submit", new { });
        Assert.Equal("Submitted", (await BodyAsync(submitted)).GetProperty("bundleStatus").GetString());

        await DecideAsync(a, "Nutrition", false, "revoked in the test");
        Assert.Empty((await GetAsync(peer, $"/api/v1/catalog/products/{product}/nutrition?includeHistory=true")).EnumerateArray());
        var sources = (await GetAsync(a, "/api/v1/contributions/sources")).EnumerateArray().Where(row => row.GetProperty("canonicalId").GetGuid() == profile).ToArray();
        Assert.Equal("Revoked", Assert.Single(sources).GetProperty("status").GetString());
        var item = Assert.Single((await GetAsync(curator, "/api/v1/catalog/review/items")).EnumerateArray(), row => row.GetProperty("entityId").GetGuid() == profile);
        Assert.Equal(("NutritionProfile", "SourceRevoked", "Conflicting"), (item.GetProperty("entityType").GetString(), item.GetProperty("reason").GetString(), item.GetProperty("currentRecordStatus").GetString()));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            Assert.Contains(await db.CatalogAuditEvents.Where(row => row.EntityId == profile).ToListAsync(), row => row.Action == "SuspendedSourceRevoked");
        }

        // The waiting table went back to Draft: it is sent again once the workspace authorizes again.
        var back = await GetAsync(a, $"/api/v1/nutrition/captures/{waiting}");
        Assert.Equal("Draft", back.GetProperty("bundleStatus").GetString());
        using var blocked = await SendAsync(a, HttpMethod.Post, $"/api/v1/nutrition/captures/{waiting}/submit", new { });
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        await DecideAsync(a, "Nutrition", true);
        using var resubmitted = await SendAsync(a, HttpMethod.Post, $"/api/v1/nutrition/captures/{waiting}/submit", new { });
        Assert.Equal(HttpStatusCode.OK, resubmitted.StatusCode);
        Assert.Equal("Submitted", (await BodyAsync(resubmitted)).GetProperty("bundleStatus").GetString());

        // Only the curator can bring the suspended profile back; the authorization alone never does.
        Assert.Empty((await GetAsync(peer, $"/api/v1/catalog/products/{product}/nutrition")).EnumerateArray());
        using var reinstated = await SendAsync(curator, HttpMethod.Post, $"/api/v1/catalog/review/items/{item.GetProperty("id").GetGuid()}/resolve", new { resolution = "Reinstate" });
        Assert.Equal(HttpStatusCode.OK, reinstated.StatusCode);
        Assert.Equal(profile, Assert.Single((await GetAsync(peer, $"/api/v1/catalog/products/{product}/nutrition")).EnumerateArray()).GetProperty("id").GetGuid());
        await DecideAsync(a, "Nutrition", false);
    }

    [PostgresFact]
    public async Task Verified_versions_are_immutable_in_the_database_and_images_belong_to_their_workspace()
    {
        using var a = await LoginAsync(factory.AccountA);
        using var curator = await LoginAsync(factory.AccountB);
        var (product, format) = await NewProductAsync(curator);
        await DecideAsync(a, "Nutrition", true);
        var capture = await CreateCaptureAsync(a, product, format, Label(Today.AddDays(-5)));
        var profile = await PublishAsync(a, curator, product, format, Label(Today.AddDays(-5)));

        await using (var connection = new NpgsqlConnection(factory.Connection))
        {
            await connection.OpenAsync();
            async Task<PostgresException> RefusedAsync(string sql)
            {
                await using var command = new NpgsqlCommand(sql, connection);
                command.Parameters.AddWithValue("id", profile);
                return await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
            }
            Assert.Equal("23514", (await RefusedAsync("UPDATE catalog.nutrition_values SET value = value + 1 WHERE basis_id IN (SELECT id FROM catalog.nutrition_bases WHERE profile_id = @id)")).SqlState);
            Assert.Equal("23514", (await RefusedAsync("UPDATE catalog.nutrition_bases SET label = 'x' WHERE profile_id = @id")).SqlState);
            Assert.Equal("23514", (await RefusedAsync("DELETE FROM catalog.nutrition_values WHERE basis_id IN (SELECT id FROM catalog.nutrition_bases WHERE profile_id = @id)")).SqlState);
            Assert.Equal("23514", (await RefusedAsync("UPDATE catalog.nutrition_profiles SET version = 9 WHERE id = @id")).SqlState);
            Assert.Equal("23514", (await RefusedAsync("DELETE FROM catalog.nutrition_profiles WHERE id = @id")).SqlState);
            // New children are blocked even when their foreign keys and uniqueness keys would otherwise be valid.
            Assert.Equal("23514", (await RefusedAsync("""
                INSERT INTO catalog.nutrition_values (id, basis_id, nutrient, value, unit, qualifier)
                SELECT gen_random_uuid(), id, 'calcium', 1, 'mg', 'Exact' FROM catalog.nutrition_bases WHERE profile_id = @id LIMIT 1
                """)).SqlState);
            const string appendBasis = """
                INSERT INTO catalog.nutrition_bases (id, profile_id, position, kind, base_quantity, base_unit)
                VALUES (gen_random_uuid(), @id, 5, 'Per100gDrained', 100, 'g')
                """;
            Assert.Equal("23514", (await RefusedAsync(appendBasis)).SqlState);
            Assert.Equal("23514", (await RefusedAsync("""
                UPDATE catalog.nutrition_profiles SET status = 'Proposed' WHERE id = @id
                """)).SqlState);
            Assert.Equal("23505", (await RefusedAsync("""
                INSERT INTO catalog.nutrition_profiles (id, product_id, format_id, version, status, valid_from, source_kind)
                SELECT gen_random_uuid(), product_id, format_id, 99, 'Verified', valid_from, 'Manual' FROM catalog.nutrition_profiles WHERE id = @id
                """)).SqlState);
            // The closing of validity (a newer version) and a status change are the only allowed updates.
            await using var close = new NpgsqlCommand("UPDATE catalog.nutrition_profiles SET status = 'Conflicting' WHERE id = @id", connection);
            close.Parameters.AddWithValue("id", profile);
            Assert.Equal(1, await close.ExecuteNonQueryAsync());
            Assert.Equal("23514", (await RefusedAsync(appendBasis)).SqlState);
        }
        await DecideAsync(a, "Nutrition", false);

        // A capture's image is private metadata of its workspace: another workspace's context does not even see the row.
        var workspace = factory.AccountA.WorkspaceId!.Value;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(workspace);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            db.NutritionImages.Add(new NutritionImage
            {
                Id = Guid.NewGuid(), WorkspaceId = workspace, CaptureId = capture, PageIndex = 0, CreatedAt = DateTimeOffset.UtcNow,
                Data = new ReceiptImageData(Guid.NewGuid(), Guid.NewGuid(), new string('a', 64), new string('b', 64), "image/jpeg", 10, 1, 1, 1, 1, 1)
            });
            await db.SaveChangesAsync();
            Assert.Equal(1, await db.NutritionImages.CountAsync());
        }
        Assert.Equal(1, (await GetAsync(a, $"/api/v1/nutrition/captures/{capture}")).GetProperty("imageCount").GetInt32());
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(factory.PeerWorkspace.WorkspaceId!.Value);
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            Assert.Equal(0, await db.NutritionImages.CountAsync());
            Assert.Equal(0, await db.NutritionCaptures.CountAsync(row => row.Id == capture));
        }
    }

    [PostgresFact]
    public async Task Photo_extraction_deduplicates_replays_and_keeps_label_evidence_private_through_publication()
    {
        using var owner = await LoginAsync(factory.AccountA);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        using var curator = await LoginAsync(factory.CuratorMember);
        var (product, format) = await NewProductAsync(curator);
        var provider = factory.Services.GetRequiredService<FakeAiProvider>();
        var firstPhoto = ReceiptStorageTests.MakeReceipt(includeExif: true);
        var secondPhoto = ReceiptStorageTests.MakeReceipt(includeExif: false);
        var key = Guid.NewGuid().ToString("N");
        int calls = 0;
        provider.Script(AiSpecialist.NutritionExtractor, (request, _) =>
        {
            Assert.Equal("nutrition-extract-v2", request.Pin.Version);
            Assert.Equal(2, request.Input.Images.Count);
            Assert.All(request.Input.Images, image => Assert.Equal("image/jpeg", image.MimeType));
            Interlocked.Increment(ref calls);
            var output = JsonSerializer.SerializeToNode(PhotoLabel(), JsonSerializerOptions.Web)!;
            output["bases"]![0]!["baseQuantity"] = 100;
            output["bases"]![0]!["nutrients"]![0]!["value"] = 4.5m;
            output["bases"]![3]!["nutrients"]![0]!["bound"] = "0,05";
            output["weights"]![1]!["value"] = 240;
            return Task.FromResult(new AiProviderResult(output.ToJsonString(), null));
        });
        try
        {
            using var created = await PostPhotoAsync(owner, key, firstPhoto, secondPhoto, firstPhoto);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var initial = await BodyAsync(created);
            var capture = initial.GetProperty("id").GetGuid();
            var url = $"/api/v1/nutrition/captures/{capture}";
            Assert.Equal(JsonValueKind.Null, initial.GetProperty("productId").ValueKind);
            Assert.Equal(2, initial.GetProperty("imageCount").GetInt32());

            using var replay = await PostPhotoAsync(owner, key, firstPhoto, secondPhoto);
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.Equal(capture, (await BodyAsync(replay)).GetProperty("id").GetGuid());
            Assert.Equal("true", replay.Headers.GetValues("Idempotent-Replayed").Single());
            using var conflict = await PostPhotoAsync(owner, key, secondPhoto, firstPhoto);
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

            var view = await WaitForExtractionAsync(owner, url);
            var extraction = view.GetProperty("extraction");
            Assert.Equal(("NeedsReview", 1, 1), (extraction.GetProperty("status").GetString(), extraction.GetProperty("callsUsed").GetInt32(), calls));
            Assert.Equal(view.GetProperty("version").GetInt64(), extraction.GetProperty("draftVersion").GetInt64());
            var report = extraction.GetProperty("report");
            Assert.Equal(2, report.GetProperty("coverage").GetProperty("pages").GetArrayLength());
            Assert.Equal(2, report.GetProperty("weights").GetArrayLength());
            Assert.Equal(2, report.GetProperty("evidence").EnumerateArray().Count(item => item.GetProperty("nutrient").GetString() == "fat"));
            var draft = view.GetProperty("draft");
            Assert.Contains("SYNTHETIC PRIVATE STRING", draft.GetRawText(), StringComparison.Ordinal);
            Assert.Equal(["Per100g", "Per100gDrained", "Portion"], draft.GetProperty("bases").EnumerateArray()
                .Select(basis => basis.GetProperty("kind").GetString()!).ToArray());

            var image = view.GetProperty("images")[0].GetProperty("id").GetGuid();
            var imageUrl = $"{url}/images/{image}";
            using var ownerImage = await owner.Http.GetAsync(imageUrl);
            Assert.Equal(HttpStatusCode.OK, ownerImage.StatusCode);
            Assert.Equal("image/jpeg", ownerImage.Content.Headers.ContentType?.MediaType);
            Assert.True(ownerImage.Headers.CacheControl?.NoStore);
            Assert.False((await ownerImage.Content.ReadAsByteArrayAsync()).AsSpan().SequenceEqual(firstPhoto));
            foreach (var other in new[] { peer, curator })
            {
                using var deniedImage = await other.Http.GetAsync(imageUrl);
                Assert.Equal(HttpStatusCode.NotFound, deniedImage.StatusCode);
                using var deniedCapture = await other.Http.GetAsync(url);
                Assert.Equal(HttpStatusCode.NotFound, deniedCapture.StatusCode);
            }
            using var unresolved = await SendAsync(owner, HttpMethod.Post, $"{url}/submit", new { });
            Assert.Equal(HttpStatusCode.Conflict, unresolved.StatusCode);
            Assert.Equal("product_unresolved", (await BodyAsync(unresolved)).GetProperty("code").GetString());
            Assert.Empty((await GetAsync(peer, $"/api/v1/catalog/products/{product}/nutrition")).EnumerateArray());

            var version = view.GetProperty("version").GetInt64();
            using var linked = await SendAsync(owner, HttpMethod.Put, url, new { productId = product, formatId = format, expectedVersion = version, draft });
            Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
            Assert.Equal(product, (await BodyAsync(linked)).GetProperty("productId").GetGuid());
            await DecideAsync(owner, "Nutrition", true);
            using var submitted = await SendAsync(owner, HttpMethod.Post, $"{url}/submit", new { expectedVersion = version + 1 });
            Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
            var bundle = (await BodyAsync(submitted)).GetProperty("bundleId").GetGuid();
            var review = await GetAsync(curator, $"/api/v1/catalog/review/proposal-bundles/{bundle}");
            AssertPrivate(review.GetRawText(), capture);
            Assert.DoesNotContain("SYNTHETIC PRIVATE STRING", review.GetRawText(), StringComparison.Ordinal);
            _ = await ApproveAsync(curator, bundle, review.GetProperty("version").GetInt64());
            var global = Assert.Single((await GetAsync(peer, $"/api/v1/catalog/products/{product}/nutrition")).EnumerateArray());
            Assert.Equal("Photo", global.GetProperty("sourceKind").GetString());
            Assert.Contains(global.GetProperty("bases").EnumerateArray(), basis => basis.GetProperty("kind").GetString() == "Per100gDrained");
            Assert.DoesNotContain("SYNTHETIC PRIVATE STRING", global.GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain("weights", global.GetRawText(), StringComparison.Ordinal);
        }
        finally
        {
            provider.Script(AiSpecialist.NutritionExtractor, null);
            await DecideAsync(owner, "Nutrition", false);
        }
    }

    [PostgresFact]
    public async Task Invalid_photo_output_uses_only_two_calls_and_allows_manual_fallback()
    {
        using var owner = await LoginAsync(factory.AccountA);
        var provider = factory.Services.GetRequiredService<FakeAiProvider>();
        var invalid = JsonSerializer.SerializeToNode(PhotoLabel(), JsonSerializerOptions.Web)!;
        invalid["bases"]![0]!["nutrients"]![0]!["value"] = true;
        provider.Script(AiSpecialist.NutritionExtractor, (_, _) => Task.FromResult(new AiProviderResult(invalid.ToJsonString(), null)));
        try
        {
            using var created = await PostPhotoAsync(owner, null, ReceiptStorageTests.MakeReceipt(includeExif: false));
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var url = created.Headers.Location!.ToString();
            var view = await WaitForExtractionAsync(owner, url);
            var extraction = view.GetProperty("extraction");
            Assert.Equal(("Failed", "InvalidOutput", 2), (extraction.GetProperty("status").GetString(),
                extraction.GetProperty("error").GetString(), extraction.GetProperty("callsUsed").GetInt32()));
            Assert.Empty(view.GetProperty("draft").GetProperty("bases").EnumerateArray());
            using var manual = await SendAsync(owner, HttpMethod.Put, url, new
            {
                expectedVersion = view.GetProperty("version").GetInt64(), draft = OneColumn(Value("fat", 1.2m, "g"))
            });
            Assert.Equal(HttpStatusCode.OK, manual.StatusCode);
            Assert.Single((await BodyAsync(manual)).GetProperty("draft").GetProperty("bases").EnumerateArray());
        }
        finally { provider.Script(AiSpecialist.NutritionExtractor, null); }
    }

    [PostgresFact]
    public async Task Late_photo_result_cannot_overwrite_an_owner_edit()
    {
        using var owner = await LoginAsync(factory.AccountA);
        var provider = factory.Services.GetRequiredService<FakeAiProvider>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.Script(AiSpecialist.NutritionExtractor, async (_, ct) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(ct);
            return new AiProviderResult(JsonSerializer.Serialize(PhotoLabel(), JsonSerializerOptions.Web), null);
        });
        try
        {
            using var created = await PostPhotoAsync(owner, null, ReceiptStorageTests.MakeReceipt(includeExif: false));
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var url = created.Headers.Location!.ToString();
            var initial = await BodyAsync(created);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(20));
            using var edited = await SendAsync(owner, HttpMethod.Put, url, new
            {
                expectedVersion = initial.GetProperty("version").GetInt64(), draft = OneColumn(Value("fat", 27m, "g"))
            });
            Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
            release.TrySetResult();
            var view = await WaitForExtractionAsync(owner, url);
            Assert.Equal("Cancelled", view.GetProperty("extraction").GetProperty("status").GetString());
            Assert.Equal(27m, view.GetProperty("draft").GetProperty("bases")[0].GetProperty("values")[0].GetProperty("value").GetDecimal());
        }
        finally
        {
            release.TrySetResult();
            provider.Script(AiSpecialist.NutritionExtractor, null);
        }
    }

    [PostgresFact]
    public async Task A_three_photo_label_is_one_acquisition_read_in_one_call_and_stays_private_to_its_owner()
    {
        using var owner = await LoginAsync(factory.AccountA);
        using var peer = await LoginAsync(factory.PeerWorkspace);
        var provider = factory.Services.GetRequiredService<FakeAiProvider>();
        var photos = new[] { Photo(40), Photo(120), Photo(200) };
        var calls = 0;
        // The tuna label: the table starts on photo 0, continues (overlapping) on photo 1; the weights are on photo 2.
        var label = new AiNutritionExtraction(
            [new("Per100g", "100", "g", "Valori medi per 100 g", [
                new("fat", "0.9", null, "g", "Exact", "Grassi 0,9 g", [new("fat", 0, "Grassi 0,9 g", null, "Exact"), new("fat", 1, "Grassi 0,9 g", null, "Exact")]),
                Read("energy_kj", "424", "kJ", "Energia 424 kJ", 1),
                Read("protein", "23", "g", "Proteine 23 g", 1), Read("salt", "1.5", "g", "Sale 1,5 g", 1)])],
            new AiNutritionCoverage([0, 1, 2], false), [],
            [new("Net", "160", "g", "Peso netto 160 g", 2), new("Drained", "112", "g", "Peso sgocciolato 112 g", 2)]);
        provider.Script(AiSpecialist.NutritionExtractor, (request, _) =>
        {
            Assert.Equal(3, request.Input.Images.Count);
            Interlocked.Increment(ref calls);
            return Task.FromResult(new AiProviderResult(JsonSerializer.Serialize(label, JsonSerializerOptions.Web), null));
        });
        try
        {
            var before = (await GetAsync(owner, "/api/v1/nutrition/captures")).GetArrayLength();
            using var tooMany = await PostPhotoAsync(owner, null, photos[0], photos[1], photos[2], Photo(250));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, tooMany.StatusCode);
            Assert.Equal("nutrition_image_count", (await BodyAsync(tooMany)).GetProperty("code").GetString());
            Assert.Equal(before, (await GetAsync(owner, "/api/v1/nutrition/captures")).GetArrayLength());

            using var created = await PostPhotoAsync(owner, null, photos);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var initial = await BodyAsync(created);
            var url = created.Headers.Location!.ToString();
            Assert.Equal(3, initial.GetProperty("imageCount").GetInt32());

            var view = await WaitForExtractionAsync(owner, url);
            var extraction = view.GetProperty("extraction");
            Assert.Equal(("NeedsReview", 1, 1), (extraction.GetProperty("status").GetString(), extraction.GetProperty("callsUsed").GetInt32(), calls));
            Assert.Equal([0, 1, 2], view.GetProperty("images").EnumerateArray().Select(image => image.GetProperty("pageIndex").GetInt32()).ToArray());
            var report = extraction.GetProperty("report");
            Assert.Equal(3, report.GetProperty("images").GetInt32());
            Assert.Equal([0, 1, 2], report.GetProperty("coverage").GetProperty("pages").EnumerateArray().Select(page => page.GetInt32()).ToArray());
            Assert.False(report.GetProperty("coverage").GetProperty("incomplete").GetBoolean());
            Assert.Equal([0, 1, 1, 1, 1], report.GetProperty("evidence").EnumerateArray().Select(item => item.GetProperty("image").GetInt32()).Order().ToArray());
            // One column: a separate drained weight does not turn the 100 g column into a drained one, and weights are not bases.
            var basis = Assert.Single(view.GetProperty("draft").GetProperty("bases").EnumerateArray());
            Assert.Equal("Per100g", basis.GetProperty("kind").GetString());
            Assert.Equal(4, basis.GetProperty("values").GetArrayLength());
            var weights = report.GetProperty("weights").EnumerateArray().Select(weight =>
                (weight.GetProperty("kind").GetString(), weight.GetProperty("value").GetDecimal(), weight.GetProperty("image").GetInt32())).ToArray();
            Assert.Equal([("Net", 160m, 2), ("Drained", 112m, 2)], weights);

            foreach (var image in view.GetProperty("images").EnumerateArray())
            {
                var imageUrl = $"{url}/images/{image.GetProperty("id").GetGuid()}";
                using var mine = await owner.Http.GetAsync(imageUrl);
                Assert.Equal(HttpStatusCode.OK, mine.StatusCode);
                using var theirs = await peer.Http.GetAsync(imageUrl);
                Assert.Equal(HttpStatusCode.NotFound, theirs.StatusCode);
            }

            // Discarding the capture withdraws its photos from every route, the owner's included.
            var firstImage = $"{url}/images/{view.GetProperty("images")[0].GetProperty("id").GetGuid()}";
            using var discarded = await SendAsync(owner, HttpMethod.Delete, url, new { });
            Assert.Equal(HttpStatusCode.NoContent, discarded.StatusCode);
            using var gone = await owner.Http.GetAsync(firstImage);
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        }
        finally { provider.Script(AiSpecialist.NutritionExtractor, null); }
    }

    [PostgresFact]
    public async Task A_transient_provider_failure_retries_the_pinned_model_and_writes_the_draft_once()
    {
        using var owner = await LoginAsync(factory.AccountA);
        var provider = factory.Services.GetRequiredService<FakeAiProvider>();
        var models = new List<string>();
        provider.Script(AiSpecialist.NutritionExtractor, (request, _) =>
        {
            int attempt;
            lock (models)
            {
                models.Add(request.Pin.Model);
                attempt = models.Count;
            }
            return Task.FromResult(attempt == 1
                ? AiProviderResult.Failed(new AiFailure(AiFailureCode.Unavailable, Transient: true))
                : new AiProviderResult(JsonSerializer.Serialize(PhotoLabel(), JsonSerializerOptions.Web), null));
        });
        try
        {
            using var created = await PostPhotoAsync(owner, null, Photo(10), Photo(90));
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var url = created.Headers.Location!.ToString();
            var initial = await BodyAsync(created);
            var view = await WaitForExtractionAsync(owner, url);
            var extraction = view.GetProperty("extraction");
            Assert.Equal(("NeedsReview", 2), (extraction.GetProperty("status").GetString(), extraction.GetProperty("callsUsed").GetInt32()));
            lock (models) Assert.Equal(2, models.Count);
            lock (models) Assert.Single(models.Distinct());
            // The retry did not duplicate or re-apply the result: the capture moved exactly one version.
            Assert.Equal(initial.GetProperty("version").GetInt64() + 1, view.GetProperty("version").GetInt64());

            await using var scope = factory.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(factory.AccountA.WorkspaceId!.Value);
            var job = await scope.ServiceProvider.GetRequiredService<BasketDbContext>().NutritionJobs.AsNoTracking()
                .SingleAsync(row => row.CaptureId == initial.GetProperty("id").GetGuid());
            Assert.Equal((2, 2), (job.Attempt, job.CallsUsed));
            var pin = await scope.ServiceProvider.GetRequiredService<AiConfigurationStore>()
                .ResolvePinAsync(job.ConfigurationVersion, AiSpecialist.NutritionExtractor, default);
            lock (models) Assert.Equal(models[0], pin?.Model);
        }
        finally { provider.Script(AiSpecialist.NutritionExtractor, null); }
    }

    [Fact]
    public void Mapper_keeps_drained_and_net_apart_and_never_turns_a_package_weight_into_a_basis()
    {
        AiNutritionExtraction Table(AiNutritionBasis[] bases, params AiNutritionWeight[] weights)
            => new(bases, new AiNutritionCoverage([0, 1, 2], false), [], weights);

        // A column called drained by the model but not printed as drained is not guessed into a drained column.
        var claimed = NutritionExtractionMapper.Map(Table(
            [new("Per100gDrained", "100", "g", "Per 100 g", [Read("fat", "1", "g", "Grassi 1 g", 0)])]), 3);
        Assert.Empty(claimed.Profile.Bases);
        Assert.Contains(claimed.Report.Notes, note => note is { Code: "DroppedBasis", Reason: "inconsistent_basis" });

        var mapped = NutritionExtractionMapper.Map(Table(
            [new("Per100g", "100", "g", "Per 100 g", [Read("fat", "1", "g", "Grassi 1 g", 0)]),
             new("Serving", "160", "g", "Per porzione", [Read("fat", "1.6", "g", "Grassi 1,6 g", 1)])],
            new AiNutritionWeight("Net", "160", "g", "Peso netto 160 g", 2),
            new AiNutritionWeight("Drained", "112", "g", "Peso sgocciolato 112 g", 2),
            new AiNutritionWeight("Net", "112", "g", "Peso sgocciolato 112 g", 2),
            new AiNutritionWeight("Drained", "160", "g", "Peso netto 160 g", 2)), 3);
        Assert.Equal([NutritionBasisKind.Per100g, NutritionBasisKind.Portion], mapped.Profile.Bases.Select(basis => basis.Kind).ToArray());
        // The net weight of the pack is a pack observation: it never becomes the denominator of a portion that does not print it.
        Assert.Null(mapped.Profile.Bases[1].BaseQuantity);
        Assert.Contains(mapped.Report.Notes, note => note.Code == "BasisUncertain");
        Assert.Equal([("Net", 160m), ("Drained", 112m)], mapped.Report.Weights.Select(weight => (weight.Kind, weight.Value)).ToArray());
        Assert.Equal(2, mapped.Report.Notes.Count(note => note is { Code: "DroppedWeight", Reason: "weight_not_in_printed_text" }));

        // The EU estimated mark (℮, often read as a bare "e" after the unit) declares the nominal net quantity;
        // "netto" inside a drained wording never makes it a net weight.
        var estimated = NutritionExtractionMapper.Map(Table(
            [new("Per100g", "100", "g", "Per 100 g", [Read("fat", "1", "g", "Grassi 1 g", 0)])],
            new AiNutritionWeight("Net", "160", "g", "160g e", 1),
            new AiNutritionWeight("Net", "160", "g", "160g e", 2),
            new AiNutritionWeight("Net", "250", "g", "250 g ℮", 2),
            new AiNutritionWeight("Net", "112", "g", "Peso netto sgocciolato: 112g", 2),
            new AiNutritionWeight("Drained", "112", "g", "Peso netto sgocciolato: 112g", 2),
            new AiNutritionWeight("Net", "300", "g", "300 grammi e olio", 2)), 3);
        Assert.Equal([("Net", 160m), ("Net", 250m), ("Drained", 112m)],
            estimated.Report.Weights.Select(weight => (weight.Kind, weight.Value)).ToArray());

        // A column printed as drained keeps its own kind next to the generic 100 g column.
        var both = NutritionExtractionMapper.Map(Table(
            [new("Per100g", "100", "g", "Per 100 g", [Read("protein", "20", "g", "Proteine 20 g", 0)]),
             new("Per100g", "100", "g", "Per 100 g di prodotto sgocciolato", [Read("protein", "25", "g", "Proteine 25 g", 1)])]), 3);
        Assert.Equal([NutritionBasisKind.Per100g, NutritionBasisKind.Per100gDrained], both.Profile.Bases.Select(basis => basis.Kind).ToArray());
        Assert.Equal(20m, both.Profile.Bases[0].Values.Single().Value);
        Assert.Equal(25m, both.Profile.Bases[1].Values.Single().Value);
    }

    [Fact]
    public void Mapper_never_converts_salt_into_sodium_and_checks_evidence_against_the_photos_sent()
    {
        var table = new AiNutritionBasis("Per100g", "100", "g", "Per 100 g", [
            Read("salt", "0.18", "g", "Sodio 0,18 g", 0),
            Read("sodium", "0.45", "g", "Sale 0,45 g", 0),
            Read("fat", "2", "g", "Grassi 2 g", 3),
            Read("protein", "7", "g", "Proteine 7 g", 2),
            Read("fibre", "3", "g", "Fibre 3 g", 2)]);
        var mapped = NutritionExtractionMapper.Map(new AiNutritionExtraction([table], new AiNutritionCoverage([0, 2, 7], false), [], []), 3);
        var values = Assert.Single(mapped.Profile.Bases).Values.Select(value => value.Nutrient).Order().ToArray();
        Assert.Equal(["fibre", "protein"], values);
        Assert.Equal(2, mapped.Report.Notes.Count(note => note is { Code: "DroppedValue", Reason: "salt_sodium_mismatch" }));
        // Evidence outside the photos sent is not evidence; page 2 of three photos is.
        Assert.Contains(mapped.Report.Notes, note => note is { Code: "DroppedValue", Nutrient: "fat", Reason: "missing_readable_evidence" });
        Assert.Equal([2], mapped.Report.Evidence.Select(item => item.Image).Distinct().ToArray());
        Assert.Equal([0, 2], mapped.Report.Coverage.Pages.Order().ToArray());

        // Both words in one printed row (a label that prints the sodium equivalent of the salt) stay readable for each row.
        var equivalent = NutritionExtractionMapper.Map(new AiNutritionExtraction([table with { Nutrients = [
            Read("salt", "0.45", "g", "Sale 0,45 g (sodio 0,18 g)", 0), Read("sodium", "180", "mg", "Sodio 180 mg", 0)] }],
            new AiNutritionCoverage([0], false), [], []), 1);
        Assert.Equal(["salt", "sodium"], Assert.Single(equivalent.Profile.Bases).Values.Select(value => value.Nutrient).Order().ToArray());
    }

    private static byte[] Photo(byte shade)
    {
        using var bitmap = new SKBitmap(48, 24);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(new SKColor(shade, shade, 255));
        using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, 95);
        return jpeg.ToArray();
    }

    [Fact]
    public void Mapper_preserves_printed_qualifiers_and_drops_conflicts_and_unproven_amounts()
    {
        var label = PhotoLabel();
        var original = label.Bases[0];
        var conflicting = original with { Nutrients = [Read("fat", "9", "g", "Grassi 9 g", 1)] };
        var unsupported = original with { Nutrients = [Read("iron", "9", "mg", "Ferro 1 mg", 1)] };
        var guessedPortionMass = label.Bases[3] with { BaseQuantity = "400", BaseUnit = "g" };
        var mapped = NutritionExtractionMapper.Map(label with
        {
            Bases = [.. label.Bases.Take(3), conflicting, unsupported, guessedPortionMass]
        }, 2);
        var generic = Assert.Single(mapped.Profile.Bases, basis => basis.Kind == NutritionBasisKind.Per100g);
        Assert.DoesNotContain(generic.Values, value => value.Nutrient is "fat" or "iron");
        Assert.Contains(mapped.Report.Notes, note => note is { Code: "DroppedValue", Reason: "duplicate_nutrient" });
        Assert.Contains(mapped.Report.Notes, note => note is { Code: "DroppedValue", Reason: "value_not_in_printed_text" });
        Assert.Contains(generic.Values, value => value is { Nutrient: "sugars", Value: 0m, Qualifier: NutritionQualifier.Exact });
        Assert.Contains(generic.Values, value => value is { Nutrient: "vitamin_d", Value: null, Bound: null, Qualifier: NutritionQualifier.Trace });
        Assert.Contains(generic.Values, value => value is { Nutrient: "fibre", Value: null, Bound: null, Qualifier: NutritionQualifier.Unknown });
        var portion = Assert.Single(mapped.Profile.Bases, basis => basis.Kind == NutritionBasisKind.Portion);
        Assert.Null(portion.BaseQuantity);
        Assert.Contains(portion.Values, value => value is { Nutrient: "salt", Value: null, Bound: 0.05m, Qualifier: NutritionQualifier.LessThan });
        Assert.Equal(2, mapped.Report.Weights.Length);
        Assert.True(mapped.Report.Coverage.Incomplete);
    }

    private static AiNutritionExtraction PhotoLabel() => new(
        [
            new("Per100g", "100", "g", "Per 100 g", [
                Read("fat", "4.5", "g", "Grassi 4,5 g SYNTHETIC PRIVATE STRING", 0), Read("sugars", "0", "g", "Zuccheri 0 g", 0),
                Read("vitamin_d", null, null, "Vitamina D tracce", 0, qualifier: "Trace"),
                Read("fibre", null, null, "Fibre", 0, qualifier: "Unknown", status: "Unreadable")]),
            new("Per100g", "100", "g", "Per 100 g", [Read("fat", "4.5", "g", "Grassi 4,5 g", 1),
                Read("energy_kj", "1523", "kJ", "Energia 1.523 kJ", 1)]),
            new("Per100g", "100", "g", "Per 100 g di prodotto sgocciolato", [Read("protein", "8", "g", "Proteine 8 g", 1)]),
            new("Serving", null, null, "Per porzione", [Read("salt", null, "g", "Sale <0,05 g", 1, "LessThan", "0.05")])
        ], new AiNutritionCoverage([0, 1], false), [], [new("Net", "400", "g", "Peso netto 400 g", 0),
            new("Drained", "240", "g", "Peso sgocciolato 240 g", 1)]);

    private static AiNutritionValue Read(string code, string? value, string? unit, string text, int image, string qualifier = "Exact",
        string? bound = null, string status = "Exact") => new(code, value, bound, unit, qualifier, text, [new(code, image, text, null, status)]);

    private static async Task<HttpResponseMessage> PostPhotoAsync(Client client, string? key, params byte[][] photos)
    {
        using var form = new MultipartFormDataContent();
        foreach (var photo in photos)
        {
            var part = new ByteArrayContent(photo);
            part.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            form.Add(part, "file", "synthetic.jpg");
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/nutrition/captures/photo") { Content = form };
        request.Headers.Add("X-CSRF-TOKEN", client.Token);
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        return await client.Http.SendAsync(request);
    }

    private static async Task<JsonElement> WaitForExtractionAsync(Client owner, string url)
    {
        var deadline = DateTime.UtcNow.AddSeconds(25);
        while (true)
        {
            var view = await GetAsync(owner, url);
            if (view.GetProperty("extraction").GetProperty("status").GetString() != "Processing") return view;
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("The synthetic nutrition job did not finish.");
            await Task.Delay(100);
        }
    }

    // ---- Flows ---------------------------------------------------------------------------------------------------

    /// <summary>Creates, submits and approves a capture; returns the global profile id.</summary>
    private async Task<Guid> PublishAsync(Client owner, Client curator, Guid product, Guid? format, object draft)
    {
        var id = await CreateCaptureAsync(owner, product, format, draft);
        using var submitted = await SendAsync(owner, HttpMethod.Post, $"/api/v1/nutrition/captures/{id}/submit", new { });
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        var bundle = (await BodyAsync(submitted)).GetProperty("bundleId").GetGuid();
        var review = await GetAsync(curator, $"/api/v1/catalog/review/proposal-bundles/{bundle}");
        var mapping = await ApproveAsync(curator, bundle, review.GetProperty("version").GetInt64());
        return mapping.GetProperty("mappings").EnumerateArray().Single().GetProperty("canonicalId").GetGuid();
    }

    private static async Task<JsonElement> ApproveAsync(Client curator, Guid bundle, long version)
    {
        using var approved = await SendAsync(curator, HttpMethod.Post, $"/api/v1/catalog/review/proposal-bundles/{bundle}/approve", new { expectedVersion = version }, Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        return await BodyAsync(approved);
    }

    private static async Task<Guid> CreateCaptureAsync(Client owner, Guid product, Guid? format, object draft)
    {
        using var response = await SendAsync(owner, HttpMethod.Post, "/api/v1/nutrition/captures", new { productId = product, formatId = format, draft });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await BodyAsync(response)).GetProperty("id").GetGuid();
    }

    private async Task<(Guid Product, Guid? Format)> NewProductAsync(Client curator, bool withFormat = true)
    {
        var product = (await CreatedAsync(curator, "/api/v1/catalog/products", new { canonicalName = $"Biscotti {Suffix()}" })).GetProperty("id").GetGuid();
        if (!withFormat) return (product, null);
        var format = (await CreatedAsync(curator, $"/api/v1/catalog/products/{product}/formats", new { netQuantity = 400m, netUnit = "g", saleUnit = "pz" })).GetProperty("id").GetGuid();
        return (product, format);
    }

    // ---- Drafts --------------------------------------------------------------------------------------------------

    private static object Value(string nutrient, decimal? value, string unit, string? qualifier = null, decimal? bound = null, string? text = null)
        => new { nutrient, value, unit, qualifier, bound, originalText = text };

    private static object Basis(string kind, object[] values, decimal? quantity = null, string? unit = null, string? label = null)
        => new { kind, baseQuantity = quantity, baseUnit = unit, label, values };

    private static object OneColumn(params object[] values) => new { bases = new[] { Basis("Per100g", values) } };

    /// <summary>A label with a 100 g column, a 30 g portion and a portion whose weight is not printed.</summary>
    private static object Label(DateOnly validFrom) => new
    {
        validFrom,
        bases = new[]
        {
            Basis("Per100g",
            [
                Value("energy_kj", 1500m, "kJ", text: "Energia 1500 kJ"), Value("energy_kcal", 360m, "kcal"), Value("fat", 10m, "g"),
                Value("saturated_fat", 3m, "g"), Value("carbohydrate", 60m, "g"), Value("sugars", 20m, "g"), Value("protein", 6m, "g"),
                Value("fibre", null, "g", "Unknown"), Value("salt", 0.5m, "g"), Value("sodium", 200m, "mg"), Value("trans_fat", 0m, "g"),
                Value("vitamin_d", null, "ug", "Trace")
            ]),
            Basis("Portion", [Value("fat", 3m, "g"), Value("salt", null, "g", "LessThan", 0.15m)], 30m, "g", "1 porzione (30 g)"),
            Basis("Portion", [Value("fat", 1m, "g")], null, null, "1 biscotto")
        }
    };

    // ---- HTTP ----------------------------------------------------------------------------------------------------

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

    private static async Task DecideAsync(Client client, string type, bool authorized, string? reason = null)
    {
        using var response = await SendAsync(client, HttpMethod.Put, $"/api/v1/contributions/{type}", new { authorized, reason });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private void AssertPrivate(string text, Guid capture)
    {
        foreach (var secret in new[] { factory.AccountA.WorkspaceId.ToString()!, factory.AccountA.Id.ToString(), factory.AccountA.Email, capture.ToString() })
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        foreach (var word in new[] { "workspace", "image", "email" })
            Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
    }

    private static string Suffix() => Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
}
