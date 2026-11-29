using System.Collections.Concurrent;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
var accessSeconds = int.TryParse(Environment.GetEnvironmentVariable("T03_ACCESS_SECONDS"), out var configured)
    ? configured : 900;
builder.Logging.SetMinimumLevel(LogLevel.Error);
builder.Services.AddDbContext<ProbeStore>(options => options.UseInMemoryDatabase("T03"));
builder.Services.AddIdentityApiEndpoints<IdentityUser>()
    .AddEntityFrameworkStores<ProbeStore>();
builder.Services.Configure<Microsoft.AspNetCore.Authentication.BearerToken.BearerTokenOptions>(
    IdentityConstants.BearerScheme, options =>
    {
        options.BearerTokenExpiration = TimeSpan.FromSeconds(accessSeconds);
        options.RefreshTokenExpiration = TimeSpan.FromMinutes(30);
    });
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
});
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
    .WithOrigins("https://localhost")
    .WithMethods("GET", "POST")
    .WithHeaders("authorization", "content-type")));
builder.Services.AddAntiforgery(options => options.Cookie.SecurePolicy = CookieSecurePolicy.Always);
builder.Services.AddAuthorization();
var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
    foreach (var account in new[] { "a", "b" })
    {
        var email = $"{account}@t03.invalid";
        var password = Environment.GetEnvironmentVariable($"T03_PASSWORD_{account.ToUpperInvariant()}")!;
        if (!(await users.CreateAsync(new IdentityUser { UserName = email, Email = email, EmailConfirmed = true }, password)).Succeeded)
            throw new InvalidOperationException("PoC provisioning failed");
    }
}

var images = new ConcurrentDictionary<Guid, (string Owner, byte[] Bytes)>();
app.UseCors();
app.UseAuthentication();
app.Use(async (context, next) =>
{
    // Explicit access allowlist for the spike framework endpoints.
    if (context.Request.Path.StartsWithSegments("/identity") &&
        context.Request.Path != "/identity/login")
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    var query = context.Request.Query;
    var cookieLogin = context.Request.Path == "/identity/login" &&
        ((bool.TryParse(query["useCookies"], out var useCookies) && useCookies) ||
         (bool.TryParse(query["useSessionCookies"], out var useSessionCookies) && useSessionCookies));
    if (cookieLogin)
    {
        if (context.Request.Headers.Origin != "https://127.0.0.1:5443")
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        try
        {
            await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context);
        }
        catch (AntiforgeryValidationException)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }
    }

    if (context.User.Identity?.IsAuthenticated == true)
    {
        var signIn = context.RequestServices.GetRequiredService<SignInManager<IdentityUser>>();
        if (await signIn.ValidateSecurityStampAsync(context.User) is null)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (HttpMethods.IsPost(context.Request.Method) &&
            !(await context.AuthenticateAsync(IdentityConstants.BearerScheme)).Succeeded)
        {
            try
            {
                await context.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
        }
    }
    await next(context);
});
app.UseAuthorization();
app.MapGroup("/identity").MapIdentityApi<IdentityUser>();
app.MapGet("/health", () => Results.NoContent());
app.MapGet("/auth/csrf", (HttpContext context, IAntiforgery antiforgery) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return Results.Json(new { token = antiforgery.GetAndStoreTokens(context).RequestToken });
});
var api = app.MapGroup("/api").RequireAuthorization();
api.MapGet("/me", (HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return Results.NoContent();
});
api.MapGet("/csrf", (HttpContext context, IAntiforgery antiforgery) =>
    Results.Json(new { token = antiforgery.GetAndStoreTokens(context).RequestToken }));
api.MapPost("/upload", async (HttpContext context, UserManager<IdentityUser> users) =>
{
    var form = await context.Request.ReadFormAsync();
    var file = form.Files.GetFile("image");
    if (file is null || file.Length == 0 || file.Length > 8 * 1024 * 1024)
        return Results.BadRequest();
    await using var output = new MemoryStream();
    await file.CopyToAsync(output);
    var key = Guid.NewGuid();
    images[key] = (users.GetUserId(context.User)!, output.ToArray());
    return Results.Json(new { id = key });
});
api.MapGet("/download/{id:guid}", (Guid id, HttpContext context, UserManager<IdentityUser> users) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return images.TryGetValue(id, out var image) && image.Owner == users.GetUserId(context.User)
        ? Results.Bytes(image.Bytes, "application/octet-stream")
        : Results.NotFound();
});
api.MapPost("/logout", async (HttpContext context, UserManager<IdentityUser> users) =>
{
    var user = await users.GetUserAsync(context.User);
    // Security stamp rotation revokes all existing sessions for this principal.
    if (user is null || !(await users.UpdateSecurityStampAsync(user)).Succeeded)
        return Results.StatusCode(500);
    await context.SignOutAsync(IdentityConstants.ApplicationScheme);
    return Results.NoContent();
});
app.Run();

sealed class ProbeStore(DbContextOptions<ProbeStore> options) : IdentityDbContext(options);
