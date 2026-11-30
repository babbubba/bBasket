using System.Globalization;
using System.Text.Json.Serialization;
using bBasket.Api.Security;
using bBasket.Infrastructure.Ai;

namespace bBasket.Api.Ai;

internal static class AiConfigurationEndpoints
{
    public static void MapAiConfiguration(this RouteGroupBuilder api)
    {
        var admin = api.MapGroup("/admin/ai").RequireAuthorization(BasketPolicies.AiConfigurationAdmin)
            .WithTags("AI configuration").AddEndpointFilter(HandleConfigurationErrorAsync);
        admin.MapGet("/models", async (AiConfigurationStore store, CancellationToken token) =>
        {
            var options = await store.DiscoverAsync(token);
            return TypedResults.Ok(options.Select(option => new ModelDto(option.Model, option.Provider.ToString(),
                option.Specialists.Select(specialist => specialist.ToString()).ToArray(), option.VisionVerified, option.StructuredOutput)));
        }).WithSummary("List only available server-allowlisted models with verified capabilities.");
        admin.MapGet("/specialists", async (AiConfigurationStore store, HttpContext http, CancellationToken token) =>
            Configuration(await store.GetAsync(token), http)).WithSummary("Get current specialist selections.");
        admin.MapPut("/specialists/{specialist}", SaveAsync).Produces<ConfigurationDto>()
            .WithSummary("Replace a specialist's model selection with an expected configuration version.");
    }

    private static async Task<IResult> SaveAsync(string specialist, SaveSelection request, HttpContext http,
        RequestActor actor, AiConfigurationStore store, CancellationToken token)
    {
        if (!Enum.GetNames<AiSpecialist>().Contains(specialist, StringComparer.Ordinal) ||
            request.Model is not { Length: > 0 and <= 64 })
            throw new AiConfigurationException(400, "invalid_model_selection");

        var values = http.Request.Headers.IfMatch;
        if (values.Count == 0) throw new AiConfigurationException(428, "if_match_required");
        if (values.Count != 1 || values[0] is not { Length: >= 3 } value || value[0] != '"' || value[^1] != '"' ||
            !long.TryParse(value.AsSpan(1, value.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var version))
            throw new AiConfigurationException(400, "invalid_if_match");

        var updated = await store.SaveAsync(Enum.Parse<AiSpecialist>(specialist), request.Model, version,
            actor.UserId, actor.SecurityStamp, token);
        return Configuration(updated, http);
    }

    private static Microsoft.AspNetCore.Http.HttpResults.Ok<ConfigurationDto> Configuration(AiConfigurationView value, HttpContext http)
    {
        http.Response.Headers.ETag = $"\"{value.Version.ToString(CultureInfo.InvariantCulture)}\"";
        return TypedResults.Ok(new ConfigurationDto(value.Version,
            value.Selections.Select(row => new SelectionDto(row.Specialist.ToString(), row.Model, row.Provider?.ToString(),
                row.ContractVersion)).ToArray()));
    }

    private static async ValueTask<object?> HandleConfigurationErrorAsync(EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        try { return await next(context); }
        catch (AiConfigurationException exception)
        {
            return TypedResults.Problem(statusCode: exception.Status,
                extensions: new Dictionary<string, object?> { ["code"] = exception.Code });
        }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record SaveSelection(string? Model);
    private sealed record ModelDto(string Model, string Provider, string[] Specialists, bool VisionVerified, bool StructuredOutput);
    private sealed record SelectionDto(string Specialist, string? Model, string? Provider, string? ContractVersion);
    private sealed record ConfigurationDto(long Version, SelectionDto[] Selections);
}
