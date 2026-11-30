using bBasket.Api.Configuration;
using bBasket.Api.Security;
using bBasket.Api.Storage;
using bBasket.Infrastructure;
using Microsoft.Extensions.Diagnostics.HealthChecks;

var provisioning = args.Length > 0 && args[0] == "--provision-account";
var sweepingStorage = args is ["--sweep-storage"];
if (provisioning && args.Length != 2)
{
    Console.Error.WriteLine("Usage: bBasket.Api --provision-account <private-config-file>");
    return 2;
}

var builder = WebApplication.CreateBuilder(provisioning || sweepingStorage ? [] : args);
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
builder.Services.AddBasketIdentity(builder.Configuration);
builder.Services.AddReceiptStorage(builder.Configuration);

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
