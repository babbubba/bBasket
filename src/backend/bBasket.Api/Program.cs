using bBasket.Api.Ai;
using bBasket.Api.Catalog;
using bBasket.Api.Configuration;
using bBasket.Api.Market;
using bBasket.Api.Receipts;
using bBasket.Api.Security;
using bBasket.Api.Storage;
using bBasket.Infrastructure;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

var provisioning = args.Length > 0 && args[0] == "--provision-account";
var sweepingStorage = args is ["--sweep-storage"];
var migrating = args is ["--migrate"];
var backfillingPrices = args is ["--backfill-prices"];
if (provisioning && args.Length != 2)
{
    Console.Error.WriteLine("Usage: bBasket.Api --provision-account <private-config-file>");
    return 2;
}

var builder = WebApplication.CreateBuilder(provisioning || sweepingStorage || migrating || backfillingPrices ? [] : args);
var configDirectory = Environment.GetEnvironmentVariable("BBASKET_CONFIG_DIRECTORY");
if (!string.IsNullOrEmpty(configDirectory))
{
    builder.Configuration.AddKeyPerFile(configDirectory, optional: false);
}
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);

builder.Services
    .AddOptions<BackendOptions>()
    .Bind(builder.Configuration.GetSection(BackendOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        context.ProblemDetails.Extensions.TryAdd("code",
            context.ProblemDetails.Status == StatusCodes.Status404NotFound ? "not_found" : "request_failed");
        context.ProblemDetails.Extensions["correlationId"] = context.HttpContext.TraceIdentifier;
    };
});
builder.Services.AddOpenApi("v1");
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddMarket();
if (migrating || backfillingPrices)
{
    await using var migrationApp = builder.Build();
    await using var scope = migrationApp.Services.CreateAsyncScope();
    if (migrating)
    {
        var database = scope.ServiceProvider.GetRequiredService<BasketDbContext>().Database;
        await database.MigrateAsync();
        Console.WriteLine("Database migrations applied.");
        var keys = await RetailerKeyBackfill.RunAsync(scope.ServiceProvider.GetRequiredService<BasketDbContext>(), CancellationToken.None);
        Console.WriteLine($"Retailer keys recomputed (correlation {keys.CorrelationId}): {keys.Chains} chain(s), {keys.LegalEntities} legal " +
            $"entit(ies), {keys.Stores} store(s), {keys.SearchTexts} store search text(s); {keys.Collisions.Count} collision(s) left to curator review.");
        // Ids only (global catalog records, no private data): the curator finds each one in the review queue.
        foreach (var collision in keys.Collisions)
            Console.WriteLine($"Retailer key collision (correlation {keys.CorrelationId}): {collision.EntityType} {collision.EntityId} " +
                $"has the key of {collision.ExistingId}.");
        var printed = await PrintedMerchantKeyBackfill.RunAsync(scope.ServiceProvider.GetRequiredService<BasketDbContext>(), CancellationToken.None);
        Console.WriteLine($"Printed merchant keys and handles computed for {printed} receipt revision(s).");
    }

    var workspaces = await scope.ServiceProvider.GetRequiredService<PriceProjection>().BackfillAllAsync(CancellationToken.None);
    Console.WriteLine($"Price sources re-evaluated for {workspaces} workspace(s).");
    return 0;
}

builder.Services.AddReceiptIntake();
builder.Services.AddRetailerCatalog();
builder.Services.AddBasketIdentity(builder.Configuration);
builder.Services.AddReceiptStorage(builder.Configuration);
builder.Services.AddAiHarness(builder.Configuration);
builder.Services.AddAiProviderSettingsRateLimit();
builder.Services.AddReceiptExtraction(builder.Configuration);

var app = builder.Build();

if (provisioning)
{
    await using var scope = app.Services.CreateAsyncScope();
    return await AccountProvisioning.RunAsync(scope.ServiceProvider, args[1]);
}

if (sweepingStorage) return await ReceiptStorageRegistration.RunSweepAsync(app.Services);

app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseRouting();
app.Use(BasketIdentity.ProtectApiAsync);
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.UseAntiforgery();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

var api = app.MapGroup("/api/v1").RequireAuthorization();
api.AddEndpointFilter<CookieAntiforgeryFilter>();
api.MapBasketIdentity();
api.MapWorkspaceReads();
api.MapReceiptStorage();
api.MapReceiptIntake();
api.MapSpending();
api.MapPersonalPrices();
api.MapAiConfiguration();
api.MapAiProviderSettings();
api.MapAiUsage();
api.MapReceiptExtraction();
api.MapExtractionDiagnostics();
api.MapRetailerCatalog();
api.MapCommercialCatalog();
api.MapCatalogProposals();
api.MapCatalogRelink();
api.MapNutrition();
api.MapMarket();
api.MapGet("/health", () => Results.Ok(new { status = "ok" }))
    .AllowAnonymous()
    .WithTags("Operations")
    .WithSummary("Minimal liveness status.");
api.MapGet("/ready", async (HealthCheckService healthChecks, CancellationToken cancellationToken) =>
    {
        var report = await healthChecks.CheckHealthAsync(
            check => check.Tags.Contains("ready"), cancellationToken);
        return Results.Json(
            new { status = report.Status == HealthStatus.Healthy ? "ready" : "unavailable" },
            statusCode: report.Status == HealthStatus.Healthy
                ? StatusCodes.Status200OK
                : StatusCodes.Status503ServiceUnavailable);
    })
    .AllowAnonymous()
    .WithTags("Operations")
    .WithSummary("Minimal readiness status.");

app.Run();
return 0;

public partial class Program
{
}
