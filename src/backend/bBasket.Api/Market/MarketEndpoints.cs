using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using bBasket.Api.Catalog;
using bBasket.Api.Security;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace bBasket.Api.Market;

internal static class MarketEndpoints
{
    /// <summary>Per-user limit of the owner re-evaluation (each run locks and re-reads the workspace's price sources).</summary>
    public const string ReevaluateRateLimit = "basket-price-reevaluate";
    public const int ReevaluatePermitsPerMinute = 20;

    public static void AddMarket(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<PriceProjection>();
        services.AddScoped<MarketQuery>();
        services.AddScoped<PriceSourceDiagnostics>();
        services.AddRateLimiter(options => options.AddPolicy(ReevaluateRateLimit, context => RateLimitPartition.GetFixedWindowLimiter(
            context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? context.Connection.RemoteIpAddress?.ToString() ?? "no-address",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = ReevaluatePermitsPerMinute, QueueLimit = 0, Window = TimeSpan.FromMinutes(1) })));
    }

    public static void MapMarket(this RouteGroupBuilder api)
    {
        var workspace = api.MapGroup("").RequireAuthorization(BasketPolicies.Workspace).AddEndpointFilter(RetailerEndpoints.HandleErrorsAsync);

        workspace.MapGet("/market/prices", (Guid? productId, Guid? merchandiseProductId, Guid? formatId, Guid? storeId, Guid? chainId,
                DateOnly? from, DateOnly? to, string? currency, string? basis, string? promo, string? quality, string? order, int? limit,
                string? cursor, MarketQuery query, CancellationToken ct)
                => query.PricesAsync(new MarketPriceFilter(productId, merchandiseProductId, formatId, storeId, chainId, from, to, currency,
                    basis, promo, quality, order, limit, cursor), ct))
            .WithTags("Market")
            .WithName("ListMarketPrices")
            .WithSummary("Shared observed prices of one product or merchandise, with store, sale unit and saved format. " +
                "A basis filter may select pack or documented drained mass from the same observation. Quality describes the source's physical coverage. " +
                "Counts are observations, never users; ordering by price requires compatible merchandise, currency, basis and promotion policy. " +
                "Each price has the opaque seriesKey of its trend series (same rule as the personal prices) and its seriesBasis.")
            .Produces<MarketPricesView>().ProducesProblem(422);

        workspace.MapGet("/contributions/price-sources", (string? status, string? reason, Guid? receiptId, Guid? lineIdentityId, bool? current,
                int? limit, string? cursor, PriceSourceDiagnostics diagnostics, CancellationToken ct)
                => diagnostics.ListAsync(status, reason, receiptId, lineIdentityId, current, limit, cursor, ct))
            .WithTags("Contributions")
            .WithName("ListPriceSources")
            .WithSummary("Owner-only diagnostics of the workspace's price sources (Published, Pending*, Ineligible, Withdrawn): filter by status, reason, receipt or line, " +
                "with the printed line description, the receipt day, the missing identity part, a machine-readable suggestedAction computed from the reason and the " +
                "current facts (identity now verified or consent now active: Reevaluate), newest receipt day first, and on the first page a summary of the live " +
                "sources by status and reason.")
            .Produces<PriceSourcesView>().ProducesProblem(422);

        workspace.MapPost("/contributions/price-sources/reevaluate", (PriceSourcesReevaluateRequestInput request, PriceSourceDiagnostics diagnostics, CancellationToken ct)
                => diagnostics.ReevaluateAsync(request.Body(), ct))
            .RequireRateLimiting(ReevaluateRateLimit)
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .Accepts<PriceSourcesReevaluateInput>("application/json")
            .WithTags("Contributions")
            .WithName("ReevaluatePriceSources")
            .WithSummary("Owner-only: re-evaluates the live price sources of the workspace (optionally of the listed receipts, at most 100) with the current catalog and receipt facts, " +
                "under the same locks as a publication. Idempotent, never grants consent and never duplicates an observation. Body at most 16 KiB; rate limited per user.")
            .Produces<PriceSourcesReevaluateView>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(404).ProducesProblem(413)
            .ProducesProblem(415).ProducesProblem(422).ProducesProblem(429);
    }
}

/// <summary>
/// The re-evaluation body read with a size bound before it is parsed: a body over <see cref="MaxBodyBytes"/> is refused (413) without
/// buffering it, a malformed one is a 400. The outcome is kept here and raised by the handler, inside the error filter (binding runs
/// before filters). The public members take part in the Idempotency-Key payload hash.
/// </summary>
internal sealed class PriceSourcesReevaluateRequestInput
{
    /// <summary>100 receipt ids are about 4 KiB of JSON.</summary>
    public const int MaxBodyBytes = 16 * 1024;

    public Guid[]? ReceiptIds { get; private init; }
    public string? ErrorCode { get; private init; }
    public int ErrorStatus { get; private init; }

    public PriceSourcesReevaluateInput Body() => ErrorCode is null
        ? new PriceSourcesReevaluateInput(ReceiptIds)
        : throw new CatalogApiException(ErrorStatus, ErrorCode);

    public static async ValueTask<PriceSourcesReevaluateRequestInput> BindAsync(HttpContext http)
    {
        if (http.Request.ContentLength > MaxBodyBytes) return Fail(StatusCodes.Status413PayloadTooLarge, "payload_too_large");
        if (!http.Request.HasJsonContentType()) return Fail(StatusCodes.Status400BadRequest, "invalid_body");
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await http.Request.Body.ReadAsync(chunk, http.RequestAborted)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes) return Fail(StatusCodes.Status413PayloadTooLarge, "payload_too_large");
            buffer.Write(chunk, 0, read);
        }
        if (buffer.Length == 0) return Fail(StatusCodes.Status400BadRequest, "invalid_body");
        try
        {
            var options = http.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
            var input = JsonSerializer.Deserialize<PriceSourcesReevaluateInput>(buffer.ToArray(), options);
            return input is null ? Fail(StatusCodes.Status400BadRequest, "invalid_body") : new PriceSourcesReevaluateRequestInput { ReceiptIds = input.ReceiptIds };
        }
        catch (JsonException)
        {
            return Fail(StatusCodes.Status400BadRequest, "invalid_body");
        }
    }

    private static PriceSourcesReevaluateRequestInput Fail(int status, string code) => new() { ErrorStatus = status, ErrorCode = code };
}
