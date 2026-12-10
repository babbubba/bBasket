using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Xml.Linq;
using bBasket.Api.Security;
using bBasket.Infrastructure.Classification;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Resolution;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace bBasket.Api.Tests;

[Collection(nameof(IdentityDatabase))]
public sealed class IdentityHttpTests(IdentityDatabase factory)
{
    [PostgresFact]
    public async Task Authentic_A_and_B_only_see_own_receipts_and_share_verified_catalog()
    {
        using var a = factory.CreateBrowser();
        using var b = factory.CreateBrowser();
        using var nonmember = factory.CreateBrowser();

        using var anonymous = await a.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        AssertPrivate(anonymous);
        Assert.Null(anonymous.Headers.Location);
        await AssertStatusAsync(a, "/api/v1/ready", HttpStatusCode.OK);

        var aCookie = await LoginAsync(a, factory.AccountA);
        Assert.True(aCookie.Contains("samesite=lax", StringComparison.OrdinalIgnoreCase));
        Assert.True(aCookie.Contains("; secure", StringComparison.OrdinalIgnoreCase));
        Assert.True(aCookie.Contains("; httponly", StringComparison.OrdinalIgnoreCase));
        Assert.False(aCookie.Contains("domain=", StringComparison.OrdinalIgnoreCase));
        Assert.False(aCookie.Contains("expires=", StringComparison.OrdinalIgnoreCase));
        Assert.True(aCookie.Contains("path=/", StringComparison.OrdinalIgnoreCase));
        await LoginAsync(b, factory.AccountB);
        await LoginAsync(nonmember, factory.NoAccess);

        a.DefaultRequestHeaders.Add("X-Workspace-Id", factory.AccountB.WorkspaceId.ToString());
        a.DefaultRequestHeaders.Add("X-Forwarded-User", factory.AccountB.Email);
        a.DefaultRequestHeaders.Add("X-Role", "CatalogCurator");
        using var aSession = await a.GetAsync($"/api/v1/auth/me?workspaceId={factory.AccountB.WorkspaceId}");
        Assert.Equal(HttpStatusCode.OK, aSession.StatusCode);
        AssertPrivate(aSession);
        var aActor = await ReadAsync(aSession);
        Assert.Equal(factory.AccountA.Id, aActor.GetProperty("actorId").GetGuid());
        Assert.Equal(factory.AccountA.WorkspaceId, aActor.GetProperty("workspaceId").GetGuid());
        Assert.Empty(aActor.GetProperty("capabilities").EnumerateArray());
        await AssertStatusAsync(nonmember, "/api/v1/auth/me", HttpStatusCode.Forbidden);

        var aReceipt = $"/api/v1/receipts/{factory.AccountA.ReceiptId}";
        var bReceipt = $"/api/v1/receipts/{factory.AccountB.ReceiptId}";
        await AssertStatusAsync(a, aReceipt, HttpStatusCode.OK);
        await AssertStatusAsync(b, bReceipt, HttpStatusCode.OK);
        var foreign = await AssertStatusAsync(a, bReceipt, HttpStatusCode.NotFound);
        var nonexistent = await AssertStatusAsync(a, $"/api/v1/receipts/{Guid.NewGuid()}", HttpStatusCode.NotFound);
        Assert.Equal(nonexistent.GetProperty("code").GetString(), foreign.GetProperty("code").GetString());
        await AssertStatusAsync(b, aReceipt, HttpStatusCode.NotFound);

        var catalogPath = $"/api/v1/catalog/products/{factory.SharedProductId}";
        var aProduct = await AssertStatusAsync(a, catalogPath, HttpStatusCode.OK);
        var bProduct = await AssertStatusAsync(b, catalogPath, HttpStatusCode.OK);
        Assert.Equal(aProduct.GetRawText(), bProduct.GetRawText());
        await AssertStatusAsync(a, $"/api/v1/catalog/products/{factory.UnverifiedProductId}", HttpStatusCode.NotFound);

        await AssertPolicyAsync(a, BasketPolicies.CatalogCurator, HttpStatusCode.Forbidden);
        await AssertPolicyAsync(b, BasketPolicies.CatalogCurator, HttpStatusCode.NoContent);
        await AssertPolicyAsync(b, BasketPolicies.AiConfigurationAdmin, HttpStatusCode.Forbidden);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        await db.WorkspaceAccesses.Where(row => row.UserId == factory.AccountB.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.IsActive, false));
        var bWithoutWorkspace = await AssertStatusAsync(b, "/api/v1/auth/me", HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, bWithoutWorkspace.GetProperty("workspaceId").ValueKind);
        await AssertStatusAsync(b, bReceipt, HttpStatusCode.Forbidden);
        await AssertStatusAsync(b, catalogPath, HttpStatusCode.OK);
    }

    [PostgresFact]
    public async Task Repeated_bad_passwords_lock_account_and_excess_attempts_are_rate_limited()
    {
        using var isolatedLimiter = factory.WithWebHostBuilder(_ => { });
        using var client = isolatedLimiter.CreateClient(new() { BaseAddress = IdentityDatabase.Origin });
        var token = await GetCsrfAsync(client);
        var badPassword = factory.LockoutAccount with { Password = "intentional-invalid-test-password" };
        for (var attempt = 0; attempt < 5; attempt++)
        {
            using var failed = await SendLoginAsync(client, badPassword, token);
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        }

        using var locked = await SendLoginAsync(client, factory.LockoutAccount, token);
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        var unknown = badPassword with { Email = "unprovisioned@t08.invalid" };
        for (var attempt = 0; attempt < 14; attempt++)
        {
            using var failed = await SendLoginAsync(client, unknown, token);
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        }

        using var limited = await SendLoginAsync(client, factory.LockoutAccount, token);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        AssertPrivate(limited);
    }

    [PostgresFact]
    public async Task Grant_only_account_cannot_read_receipts_and_loses_grant_without_new_login()
    {
        using var client = factory.CreateBrowser();
        await LoginAsync(client, factory.GrantOnly);
        var actor = await AssertStatusAsync(client, "/api/v1/auth/me", HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, actor.GetProperty("workspaceId").ValueKind);
        Assert.Equal("AiConfigurationAdmin", Assert.Single(actor.GetProperty("capabilities").EnumerateArray()).GetString());
        await AssertStatusAsync(client, $"/api/v1/receipts/{factory.AccountA.ReceiptId}", HttpStatusCode.Forbidden);
        await AssertStatusAsync(client, $"/api/v1/catalog/products/{factory.SharedProductId}", HttpStatusCode.Forbidden);
        await AssertPolicyAsync(client, BasketPolicies.CatalogCurator, HttpStatusCode.Forbidden);
        await AssertPolicyAsync(client, BasketPolicies.AiConfigurationAdmin, HttpStatusCode.NoContent);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        await db.AccountGrants.Where(row => row.UserId == factory.GrantOnly.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.IsActive, false));
        await AssertPolicyAsync(client, BasketPolicies.AiConfigurationAdmin, HttpStatusCode.Forbidden);
        await AssertStatusAsync(client, "/api/v1/auth/me", HttpStatusCode.Forbidden);
        await db.Users.Where(user => user.Id == factory.GrantOnly.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.IsActive, false));
        await AssertStatusAsync(client, "/api/v1/auth/me", HttpStatusCode.Unauthorized);
    }

    [PostgresFact]
    public async Task Csrf_origin_tls_and_revocation_are_enforced_with_real_cookies()
    {
        using var client = factory.CreateBrowser();
        using var insecure = factory.CreateBrowser(new Uri("http://basket.test"));
        insecure.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        insecure.DefaultRequestHeaders.Add("X-Forwarded-Host", "basket.test");
        await AssertStatusAsync(insecure, "/api/v1/auth/csrf", HttpStatusCode.Forbidden);

        using var missingCsrf = await SendLoginAsync(client, factory.RevokeAccount);
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        AssertPrivate(missingCsrf);
        var anonymousCsrf = await GetCsrfAsync(client);
        using var alien = await SendLoginAsync(client, factory.RevokeAccount, anonymousCsrf, "https://untrusted.test");
        Assert.Equal(HttpStatusCode.Forbidden, alien.StatusCode);
        Assert.False(alien.Headers.Contains("Access-Control-Allow-Origin"));
        using var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/v1/auth/session");
        preflight.Headers.Add("Origin", "https://untrusted.test");
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        using var noCors = await client.SendAsync(preflight);
        Assert.False(noCors.Headers.Contains("Access-Control-Allow-Origin"));
        using var noSignup = await client.PostAsJsonAsync("/api/v1/auth/register", new { });
        Assert.Equal(HttpStatusCode.NotFound, noSignup.StatusCode);

        var sessionCookie = await LoginAsync(client, factory.RevokeAccount, anonymousCsrf);
        using var oldToken = await SendLogoutAsync(client, anonymousCsrf);
        Assert.Equal(HttpStatusCode.BadRequest, oldToken.StatusCode);
        var requestToken = await GetCsrfAsync(client);

        // Another host uses the same protected ring and can read the session before logout.
        using var restarted = factory.WithWebHostBuilder(_ => { });
        using var replay = restarted.CreateClient(new() { BaseAddress = IdentityDatabase.Origin, HandleCookies = false });
        replay.DefaultRequestHeaders.Add("Cookie", sessionCookie.Split(';')[0]);
        await AssertStatusAsync(replay, "/api/v1/auth/me", HttpStatusCode.OK);
        foreach (var key in Directory.EnumerateFiles(factory.KeyDirectory, "key-*.xml"))
        {
            var keyXml = XDocument.Load(key);
            Assert.Contains(keyXml.Descendants(), element => element.Name.LocalName == "encryptedSecret");
            Assert.DoesNotContain(keyXml.Descendants(), element => element.Name.LocalName == "masterKey");
        }
        Assert.NotEmpty(Directory.EnumerateFiles(factory.KeyDirectory, "key-*.xml"));

        var concurrent = await Task.WhenAll(SendLogoutAsync(client, requestToken), SendLogoutAsync(client, requestToken));
        try
        {
            Assert.Contains(concurrent, result => result.StatusCode == HttpStatusCode.NoContent);
            Assert.All(concurrent, result =>
            {
                Assert.Contains(result.StatusCode, new[] { HttpStatusCode.NoContent, HttpStatusCode.Unauthorized });
                AssertPrivate(result);
            });
        }
        finally
        {
            foreach (var response in concurrent)
            {
                response.Dispose();
            }
        }
        await AssertStatusAsync(replay, "/api/v1/auth/me", HttpStatusCode.Unauthorized);
        await AssertStatusAsync(client, "/api/v1/auth/me", HttpStatusCode.Unauthorized);
    }

    [PostgresFact]
    public async Task Private_EF_reads_and_attached_writes_enforce_the_workspace_boundary()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        Assert.Empty(await db.Receipts.AsNoTracking().ToArrayAsync());
        var workspace = scope.ServiceProvider.GetRequiredService<WorkspaceScope>();
        workspace.Bind(factory.AccountA.WorkspaceId!.Value);
        Assert.False(await db.Receipts.AnyAsync(receipt => receipt.Id == factory.AccountB.ReceiptId));
        Assert.True(await db.Receipts.AnyAsync(receipt => receipt.Id == factory.AccountA.ReceiptId));
        Assert.Throws<InvalidOperationException>(() => workspace.Bind(factory.AccountB.WorkspaceId!.Value));

        var mismatched = new Receipt { Id = Guid.NewGuid(), WorkspaceId = factory.AccountB.WorkspaceId!.Value };
        db.Receipts.Add(mismatched);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        db.Entry(mismatched).State = EntityState.Detached;

        db.Receipts.Update(new Receipt { Id = factory.AccountB.ReceiptId, WorkspaceId = factory.AccountA.WorkspaceId.Value });
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
    }

    internal static async Task<string> LoginAsync(HttpClient client, IdentityDatabase.TestAccount account, string? csrf = null)
    {
        using var response = await SendLoginAsync(client, account, csrf ?? await GetCsrfAsync(client), "https://basket.test");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        AssertPrivate(response);
        var cookies = response.Headers.GetValues("Set-Cookie").Where(value => value.StartsWith("__Host-bbasket=")).ToArray();
        Assert.True(cookies.Length is 1, "Expected one application session cookie.");
        return cookies[0];
    }

    internal static async Task<string> GetCsrfAsync(HttpClient client)
    {
        var body = await AssertStatusAsync(client, "/api/v1/auth/csrf", HttpStatusCode.OK);
        return body.GetProperty("requestToken").GetString()!;
    }

    private static async Task<HttpResponseMessage> SendLoginAsync(HttpClient client, IdentityDatabase.TestAccount account,
        string? csrf = null, string? origin = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/session")
        {
            Content = JsonContent.Create(new { account.Email, account.Password })
        };
        if (csrf is not null) request.Headers.Add("X-CSRF-TOKEN", csrf);
        if (origin is not null) request.Headers.Add("Origin", origin);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendLogoutAsync(HttpClient client, string csrf)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, "/api/v1/auth/session");
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> AssertStatusAsync(HttpClient client, string path, HttpStatusCode expected)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(expected, response.StatusCode);
        AssertPrivate(response);
        return await ReadAsync(response);
    }

    private static async Task AssertPolicyAsync(HttpClient client, string policy, HttpStatusCode expected)
    {
        using var response = await client.GetAsync($"/test-policy?name={policy}");
        Assert.Equal(expected, response.StatusCode);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    private static void AssertPrivate(HttpResponseMessage response)
    {
        Assert.True(response.Headers.CacheControl?.Private);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }
}

internal sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IdentityDatabase.ConnectionVariable)))
        {
            Skip = $"Set {IdentityDatabase.ConnectionVariable} to a disposable PostgreSQL database.";
        }
    }
}

internal sealed class PostgresTheoryAttribute : TheoryAttribute
{
    public PostgresTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(IdentityDatabase.ConnectionVariable)))
        {
            Skip = $"Set {IdentityDatabase.ConnectionVariable} to a disposable PostgreSQL database.";
        }
    }
}

[CollectionDefinition(nameof(IdentityDatabase))]
public sealed class IdentityDatabaseCollection : ICollectionFixture<IdentityDatabase>
{
}

public sealed class IdentityDatabase : WebApplicationFactory<Program>, IAsyncLifetime
{
    internal const string ConnectionVariable = "BBASKET_TEST_POSTGRES";
    private const string BrowserAddressHeader = "X-BBasket-Test-Browser-Address";
    internal static Uri Origin { get; } = new("https://basket.test");
    private readonly DirectoryInfo state = Directory.CreateTempSubdirectory("bbasket-t08-");
    private int browserSequence;
    internal string KeyDirectory => Path.Combine(state.FullName, "keys");
    internal string StorageRoot => Path.Combine(state.FullName, "storage");
    public TestAccount AccountA { get; } = TestAccount.Create(withWorkspace: true);
    public TestAccount AccountB { get; } = TestAccount.Create(withWorkspace: true);
    public TestAccount RevokeAccount { get; } = TestAccount.Create(withWorkspace: true);
    /// <summary>A second ordinary workspace member that no other test mutates (order-independent peer of AccountA).</summary>
    public TestAccount PeerWorkspace { get; } = TestAccount.Create(withWorkspace: true);
    /// <summary>A curator that keeps its workspace (AccountB loses its own in a session test): contextual and cross-tenant checks.</summary>
    public TestAccount CuratorMember { get; } = TestAccount.Create(withWorkspace: true);
    public TestAccount GrantOnly { get; } = TestAccount.Create(withWorkspace: false);
    public TestAccount NoAccess { get; } = TestAccount.Create(withWorkspace: false);
    public TestAccount LockoutAccount { get; } = TestAccount.Create(withWorkspace: false);
    public Guid SharedProductId { get; } = Guid.NewGuid();
    public Guid UnverifiedProductId { get; } = Guid.NewGuid();

    /// <summary>
    /// Each test run migrates and drops its own database derived from the configured one, so
    /// state left by a previous local run (global AI configuration, catalog seeds) cannot leak in.
    /// </summary>
    internal string? Connection { get; } = IsolatedConnection(Environment.GetEnvironmentVariable(ConnectionVariable));

    private static string? IsolatedConnection(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured)) return null;
        var builder = new Npgsql.NpgsqlConnectionStringBuilder(configured);
        builder.Database = $"{builder.Database ?? "bbasket_test"}_{Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant()}";
        return builder.ConnectionString;
    }

    private DbContextOptions<BasketDbContext> MigrationOptions(string connection)
        => new DbContextOptionsBuilder<BasketDbContext>().UseNpgsql(connection, postgres =>
            postgres.SetPostgresVersion(18, 0).MigrationsHistoryTable("__ef_migrations_history", "public")).Options;

    public IdentityDatabase()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=bBasket Identity Tests", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        File.WriteAllBytes(CertificatePath, certificate.Export(X509ContentType.Pkcs12, CertificatePassword));
    }

    internal string CertificatePath => Path.Combine(state.FullName, "keys.pfx");
    internal string CertificatePassword { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:PublicOrigin"] = Origin.GetLeftPart(UriPartial.Authority),
            ["Auth:DataProtection:KeyDirectory"] = KeyDirectory,
            ["Auth:DataProtection:CertificatePath"] = CertificatePath,
            ["Auth:DataProtection:CertificatePassword"] = CertificatePassword,
            ["ConnectionStrings:Basket"] = Connection,
            ["Processing:Enabled"] = "true",
            // The synthetic receipt images of these tests are narrow slivers (about 220 px wide, up to 1024 px tall) that stand for
            // segments, not photos: tile only what is taller than 5x its width, so budgets are computed from the segment count alone.
            ["Extraction:Transcription:MaxAspect"] = "5",
            ["Storage:RootPath"] = StorageRoot
        }));
        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
        => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IStartupFilter, PolicyProbe>();
            services.AddSingleton<ReceiptExtractionFixtures>();
            services.AddScoped<IReceiptExtractor, FixtureReceiptExtractor>();
            // Specialist runners below ProductResolver/MerchandiseClassifier: scripted per workspace, real otherwise.
            services.AddSingleton<ResolutionFixtures>();
            services.AddScoped<IProductModelRunner, FixtureProductRunner>();
            services.AddScoped<IMerchandiseModelRunner, FixtureMerchandiseRunner>();
            services.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider>(AttestationLog);
            // ADR-36 addendum (2026-12-09): the deploy option as a switch the price tests flip; on by default here so the
            // eligibility-v2 tests run unchanged (regression), the suspension tests turn it off in a try/finally.
            services.AddSingleton<Microsoft.Extensions.Options.IOptionsMonitor<bBasket.Api.Market.PricePublicationOptions>>(PricePublication);
            // G4c: scripted page geometry failures per derivative size, the real analyzer otherwise.
            services.AddSingleton<Imaging.GeometryFaults>();
            services.AddSingleton<bBasket.Infrastructure.Imaging.IReceiptGeometryAnalyzer>(provider => new Imaging.FaultyGeometryAnalyzer(
                provider.GetRequiredService<Imaging.GeometryFaults>(), new bBasket.Infrastructure.Imaging.OpenCvReceiptGeometryAnalyzer(
                    provider.GetRequiredService<bBasket.Infrastructure.Imaging.ReceiptNormalizationOptions>())));
        });

    /// <summary>PricePublication:TrustExtractedAmounts of the host under test (true unless a suspension test turns it off).</summary>
    internal PricePublicationSwitch PricePublication { get; } = new();

    /// <summary>Captures the structured amount-attestation audit log events (ADR-36) of the host under test.</summary>
    internal AttestationLogCapture AttestationLog { get; } = new();

    internal HttpClient CreateBrowser(Uri? address = null)
    {
        var client = CreateClient(new() { BaseAddress = address ?? Origin, AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add(BrowserAddressHeader, $"2001:db8::{Interlocked.Increment(ref browserSequence):x}");
        return client;
    }

    public async Task InitializeAsync()
    {
        if (Connection is not { } connection) return;
        await using (var migrations = new BasketDbContext(MigrationOptions(connection)))
        {
            await migrations.Database.MigrateAsync();
        }
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        await SeedAsync(AccountA);
        await SeedAsync(AccountB, AccountCapability.CatalogCurator);
        await SeedAsync(CuratorMember, AccountCapability.CatalogCurator);
        await SeedAsync(RevokeAccount);
        await SeedAsync(PeerWorkspace);
        await SeedAsync(GrantOnly, AccountCapability.AiConfigurationAdmin);
        await SeedAsync(NoAccess);
        await SeedAsync(LockoutAccount);
        db.CommercialProducts.AddRange(
            new CommercialProduct { Id = SharedProductId, CanonicalName = "Global synthetic product", IsVerified = true },
            new CommercialProduct { Id = UnverifiedProductId, CanonicalName = "Unverified synthetic product" });
        await db.SaveChangesAsync();
    }

    internal async Task SeedAsync(TestAccount account, AccountCapability? capability = null)
    {
        await using var scope = Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<BasketUser>>();
        Assert.True((await users.CreateAsync(new BasketUser
        {
            Id = account.Id, UserName = account.Email, Email = account.Email, EmailConfirmed = true
        }, account.Password)).Succeeded);
        var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
        if (account.WorkspaceId is { } workspace)
        {
            scope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(workspace);
            db.Workspaces.Add(new Workspace { Id = workspace, Name = "Synthetic workspace" });
            db.WorkspaceAccesses.Add(new WorkspaceAccess { UserId = account.Id, WorkspaceId = workspace });
            db.Receipts.Add(new Receipt { Id = account.ReceiptId, WorkspaceId = workspace, CreatedAt = DateTimeOffset.UtcNow });
        }
        if (capability.HasValue)
        {
            db.AccountGrants.Add(new AccountGrant { UserId = account.Id, Capability = capability.Value });
        }
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// A fresh owner with its own workspace, for tests that change workspace-wide state (Price consent, re-evaluation, projection
    /// bypass) or assert absolute counts: shared accounts stay untouched, so the outcome never depends on test order.
    /// </summary>
    internal async Task<TestAccount> NewOwnerAsync(AccountCapability? capability = null)
    {
        var account = TestAccount.Create(withWorkspace: true);
        await SeedAsync(account, capability);
        return account;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
        if (Connection is { } connection)
        {
            Npgsql.NpgsqlConnection.ClearAllPools();
            await using var cleanup = new BasketDbContext(MigrationOptions(connection));
            await cleanup.Database.EnsureDeletedAsync();
        }
        state.Delete(recursive: true);
    }

    public sealed record TestAccount(Guid Id, Guid? WorkspaceId, Guid ReceiptId, string Email, string Password)
    {
        public static TestAccount Create(bool withWorkspace) => new(Guid.NewGuid(), withWorkspace ? Guid.NewGuid() : null,
            Guid.NewGuid(), $"{Guid.NewGuid():N}@t08.invalid", "T8a!" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));
    }

    private sealed class PolicyProbe : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            // TestServer has no remote address. Keep browser clients in their own login throttle partitions.
            app.Use((context, proceed) =>
            {
                if (IPAddress.TryParse(context.Request.Headers[BrowserAddressHeader], out var address))
                    context.Connection.RemoteIpAddress = address;
                return proceed(context);
            });
            // The consumer feature endpoints land after T08. Probe the named policies with the real cookie handler.
            app.Map("/test-policy", branch => branch.Run(async context =>
            {
                var authentication = await context.AuthenticateAsync();
                if (!authentication.Succeeded)
                {
                    context.Response.StatusCode = (int)HttpStatusCode.Unauthorized;
                    return;
                }

                var authorization = context.RequestServices.GetRequiredService<IAuthorizationService>();
                var result = await authorization.AuthorizeAsync(authentication.Principal!, context, context.Request.Query["name"].ToString());
                context.Response.StatusCode = (int)(result.Succeeded ? HttpStatusCode.NoContent : HttpStatusCode.Forbidden);
            }));
            next(app);
        };
    }
}
