using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.RateLimiting;
using bBasket.Infrastructure.Persistence;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace bBasket.Api.Security;

internal sealed record AuthDeployment(string? PublicOrigin, X509Certificate2? Certificate = null) : IDisposable
{
    public bool IsConfigured => PublicOrigin is not null;

    public void Dispose() => Certificate?.Dispose();
}

internal static class BasketIdentity
{
    public const string LoginRateLimit = "basket-login";
    public const string CsrfHeader = "X-CSRF-TOKEN";

    public static void AddBasketIdentity(this IServiceCollection services, IConfiguration configuration)
    {
        var deployment = ConfigureProtection(services, configuration.GetSection("Auth"));
        services.AddSingleton(_ => deployment);
        services.AddScoped<RequestActor>();
        services.AddScoped<IAuthorizationHandler, ActorAuthorizationHandler>();
        services.AddAuthorization(BasketPolicies.Configure);
        services.AddHealthChecks().AddCheck<IdentityReadinessCheck>("identity", tags: ["ready"]);

        services.AddIdentity<BasketUser, IdentityRole<Guid>>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 12;
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(10);
            })
            .AddEntityFrameworkStores<BasketDbContext>();

        services.ConfigureApplicationCookie(options =>
        {
            options.Cookie.Name = "__Host-bbasket";
            options.Cookie.Path = "/";
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = false;
            options.Events.OnValidatePrincipal = ValidatePrincipalAsync;
            options.Events.OnRedirectToLogin = context => SetStatusAsync(context.HttpContext, StatusCodes.Status401Unauthorized);
            options.Events.OnRedirectToAccessDenied = context => SetStatusAsync(context.HttpContext, StatusCodes.Status403Forbidden);
        });

        services.AddAntiforgery(options =>
        {
            options.HeaderName = CsrfHeader;
            options.Cookie.Name = "__Host-bbasket-csrf";
            options.Cookie.Path = "/";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.SuppressReadingTokenFromFormBody = true;
        });

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(LoginRateLimit, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "no-address",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 20,
                    QueueLimit = 0,
                    Window = TimeSpan.FromMinutes(1)
                }));
        });

        var proxies = configuration.GetSection("Auth:TrustedProxyAddresses").Get<string[]>() ?? [];
        var addresses = proxies.Select(address => IPAddress.TryParse(address, out var ip)
            ? ip
            : throw new InvalidOperationException("Auth:TrustedProxyAddresses must contain IP addresses.")).ToArray();
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
            options.ForwardedHeaders = ForwardedHeaders.None;
            if (addresses.Length > 0)
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                options.ForwardLimit = 1;
                foreach (var ip in addresses)
                {
                    options.KnownProxies.Add(ip);
                }
            }
        });
    }

    public static async Task ProtectApiAsync(HttpContext context, RequestDelegate next)
    {
        if (!context.Request.Path.StartsWithSegments("/api/v1", out var relativePath))
        {
            await next(context);
            return;
        }

        context.Response.OnStarting(() =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            return Task.CompletedTask;
        });

        if (context.GetEndpoint() is null || IsOperationsRoute(relativePath))
        {
            await next(context);
            return;
        }

        var deployment = context.RequestServices.GetRequiredService<AuthDeployment>();
        if (!deployment.IsConfigured)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        var request = context.Request;
        var requestOrigin = $"{request.Scheme}://{request.Host.ToUriComponent()}";
        if (!request.IsHttps || !IsPublicOrigin(requestOrigin, deployment.PublicOrigin!) ||
            (request.Headers.TryGetValue("Origin", out var origin) &&
             (origin.Count != 1 || !IsPublicOrigin(origin[0], deployment.PublicOrigin!))))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        await next(context);
    }

    private static bool IsOperationsRoute(PathString relativePath)
        => relativePath.Value?.TrimEnd('/') is { } route &&
           (string.Equals(route, "/health", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(route, "/ready", StringComparison.OrdinalIgnoreCase));

    private static bool IsPublicOrigin(string? candidate, string publicOrigin)
        => Uri.TryCreate(candidate, UriKind.Absolute, out var uri) &&
           uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 &&
           uri.AbsolutePath == "/" && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
           string.Equals(uri.GetLeftPart(UriPartial.Authority), publicOrigin, StringComparison.OrdinalIgnoreCase);

    private static AuthDeployment ConfigureProtection(IServiceCollection services, IConfigurationSection auth)
    {
        var origin = auth["PublicOrigin"];
        var keyPath = auth["DataProtection:KeyDirectory"];
        var certificatePath = auth["DataProtection:CertificatePath"];
        var certificatePassword = auth["DataProtection:CertificatePassword"];
        if (origin is null && keyPath is null && certificatePath is null && certificatePassword is null)
        {
            // Operations can run without auth configuration, but private endpoints are unavailable in this mode.
            services.AddDataProtection().DisableAutomaticKeyGeneration().UseEphemeralDataProtectionProvider();
            return new AuthDeployment(null);
        }

        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || !IsPublicOrigin(origin, uri.GetLeftPart(UriPartial.Authority)) ||
            !Path.IsPathFullyQualified(keyPath ?? "") || !Path.IsPathFullyQualified(certificatePath ?? "") ||
            string.IsNullOrEmpty(certificatePassword))
        {
            throw new InvalidOperationException("Auth requires a public HTTPS origin and protected Data Protection settings.");
        }

        try
        {
            var directory = Directory.CreateDirectory(keyPath!);
            var certificate = X509CertificateLoader.LoadPkcs12FromFile(certificatePath!, certificatePassword,
                X509KeyStorageFlags.EphemeralKeySet);
            if (!certificate.HasPrivateKey)
            {
                certificate.Dispose();
                throw new InvalidOperationException("The Data Protection certificate requires a private key.");
            }

            services.AddDataProtection()
                .SetApplicationName("bBasket.Web")
                .PersistKeysToFileSystem(directory)
                .ProtectKeysWithCertificate(certificate);
            return new AuthDeployment(uri.GetLeftPart(UriPartial.Authority), certificate);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
        {
            throw new InvalidOperationException("Unable to open the configured Data Protection directory or certificate.");
        }

    }

    private static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        if (context.Request.Path.StartsWithSegments("/api/v1", out var path) && IsOperationsRoute(path))
        {
            context.RejectPrincipal();
            return;
        }

        var services = context.HttpContext.RequestServices;
        var signIn = services.GetRequiredService<SignInManager<BasketUser>>();
        var user = await signIn.ValidateSecurityStampAsync(context.Principal);
        if (user is null || !user.IsActive)
        {
            context.RejectPrincipal();
            await signIn.SignOutAsync();
            return;
        }

        var db = services.GetRequiredService<BasketDbContext>();
        var token = context.HttpContext.RequestAborted;
        var workspaceId = await db.WorkspaceAccesses
            .Where(access => access.UserId == user.Id && access.IsActive &&
                             db.Workspaces.Any(workspace => workspace.Id == access.WorkspaceId && workspace.IsActive))
            .OrderBy(access => access.WorkspaceId)
            .Select(access => (Guid?)access.WorkspaceId)
            .FirstOrDefaultAsync(token);
        var capabilities = await db.AccountGrants
            .Where(grant => grant.UserId == user.Id && grant.IsActive &&
                            (workspaceId.HasValue || grant.Capability != AccountCapability.ConfirmReceiptDiscrepancy))
            .OrderBy(grant => grant.Capability)
            .Select(grant => grant.Capability)
            .ToListAsync(token);
        services.GetRequiredService<RequestActor>().Initialize(user, workspaceId, capabilities.AsReadOnly());
        if (workspaceId.HasValue)
        {
            services.GetRequiredService<WorkspaceScope>().Bind(workspaceId.Value);
        }
    }

    private static Task SetStatusAsync(HttpContext context, int status)
    {
        context.Response.StatusCode = status;
        return Task.CompletedTask;
    }
}

internal sealed class IdentityReadinessCheck(AuthDeployment deployment, BasketDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default)
        => deployment.IsConfigured && await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy();
}

internal sealed class CookieAntiforgeryFilter(IAntiforgery antiforgery) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        var method = context.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method))
        {
            return await next(invocation);
        }

        if (context.Request.Headers[BasketIdentity.CsrfHeader].Count != 1)
        {
            return TypedResults.BadRequest();
        }

        try
        {
            await antiforgery.ValidateRequestAsync(context);
        }
        catch (AntiforgeryValidationException)
        {
            return TypedResults.BadRequest();
        }

        return await next(invocation);
    }
}
