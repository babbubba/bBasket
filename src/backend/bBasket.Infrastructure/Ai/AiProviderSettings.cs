using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using bBasket.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace bBasket.Infrastructure.Ai;

/// <summary>
/// Where the effective value of a provider setting comes from (ADR-34): Database = saved from the admin panel, Deployment = the
/// private configuration files (ai.env, key file), Default = nothing configured anywhere (built-in default or absent).
/// </summary>
public enum AiSettingsSource { Database, Deployment, Default }

public enum AiKeySource { Database, Deployment, None }

/// <summary>Operation on the stored API key requested by a settings change.</summary>
public enum AiApiKeyAction
{
    /// <summary>Leave the key as it is (a first save keeps resolving to the deployment key).</summary>
    Keep,
    /// <summary>Store the supplied key (protected with Data Protection).</summary>
    Replace,
    /// <summary>No key at all (valid for Sparky without authentication).</summary>
    Remove,
    /// <summary>Use the key of the deployment (key file) again.</summary>
    UseDeployment
}

/// <summary>
/// Admin-panel override of one provider (OpenRouter, Sparky). One row per provider, kept after a reset as a tombstone
/// (<see cref="Overridden"/> false) so the version never repeats. The API key is only ever stored protected with ASP.NET Core Data
/// Protection and never leaves the server.
/// </summary>
public sealed class AiProviderSettingsRow
{
    public const string KeyDeployment = "deployment";
    public const string KeyDatabase = "database";
    public const string KeyNone = "none";

    public required string Provider { get; set; }
    /// <summary>False after a reset: the deployment configuration applies and the other fields are ignored.</summary>
    public bool Overridden { get; set; }
    public string? BaseUrl { get; set; }
    public bool Enabled { get; set; }
    /// <summary>deployment = the key of the deployment configuration; database = <see cref="ApiKeyProtected"/>; none = no key.</summary>
    public string ApiKeyMode { get; set; } = KeyDeployment;
    public string? ApiKeyProtected { get; set; }
    /// <summary>
    /// Data-retention policy (ADR-35), OpenRouter only: protected (default, ZDR and no data collection) or permissive. It is part of
    /// the override: a reset drops it back to protected, and every change bumps <see cref="Version"/> (the job fence).
    /// </summary>
    public string DataMode { get; set; } = AiDataModes.ProtectedName;
    public long Version { get; set; }
    public Guid UpdatedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public override string ToString() => nameof(AiProviderSettingsRow);
}

/// <summary>The settings of one provider as they apply right now. Holds the plaintext key in memory only; never printed.</summary>
internal sealed record AiProviderEffective(AiProviderKind Kind, bool Applicable, string? BaseUrl, bool UrlAllowed, bool Enabled,
    AiSettingsSource Source, AiSettingsSource UrlSource, AiSettingsSource EnabledSource, AiKeySource KeySource, string? ApiKey,
    bool KeyUnreadable, long Version, DateTimeOffset? UpdatedAt, Guid? UpdatedBy, AiDataMode DataMode = AiDataMode.Protected)
{
    /// <summary>
    /// A usable URL and the credentials the provider needs are known (it may still be disabled). OpenRouter always needs a key;
    /// Sparky (llama.cpp) works without one: the request then carries no Authorization header.
    /// </summary>
    public bool Configured => Applicable && BaseUrl is not null && UrlAllowed && !KeyUnreadable &&
                              (Kind == AiProviderKind.Sparky || ApiKey is not null);
    public bool Available => Enabled && Configured;
    public override string ToString() => $"{nameof(AiProviderEffective)}({Kind})";
}

/// <summary>What a provider call needs: a normalized base URL (no trailing slash) and the key (null only for Sparky without authentication).</summary>
internal sealed record AiProviderConnection(string BaseUrl, string? ApiKey, long Revision, long Version = 0,
    AiDataMode DataMode = AiDataMode.Protected)
{
    public override string ToString() => nameof(AiProviderConnection);
}

/// <summary>Last connection test of a saved configuration (memory only, cleared when the settings change).</summary>
public sealed record AiConnectionTestRecord(DateTimeOffset At, bool Ok, string Status, int? HttpStatus, int LatencyMs);

public static class AiProviderUrl
{
    public const int MaxLength = 200;
    public const string OpenRouterDefault = "https://openrouter.ai/api/v1";
    public const string OpenRouterDefaultHost = "openrouter.ai";

    /// <summary>
    /// Validates and normalizes an admin-supplied provider URL: http/https only (OpenRouter: https only), no user info, no query or
    /// fragment, bounded length, Sparky needs the OpenAI-compatible /v1 path, and the host must be an allowed destination (see
    /// <see cref="IsHostAllowed"/>). Returns null and a stable error code on rejection.
    /// </summary>
    public static Uri? TryNormalize(AiProviderKind kind, string? value, IReadOnlyCollection<string> allowedHosts, bool allowPrivateHttp,
        out string error)
    {
        error = "invalid_url";
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Length > MaxLength) { error = "url_too_long"; return null; }
        if (value.Any(character => char.IsWhiteSpace(character) || char.IsControl(character))) return null;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Host.Length == 0) return null;
        if (!IsSchemeAllowed(kind, uri, allowPrivateHttp))
        {
            error = "url_scheme_not_allowed";
            return null;
        }
        if (uri.UserInfo.Length > 0 || value.Contains('@', StringComparison.Ordinal)) { error = "url_credentials_not_allowed"; return null; }
        if (uri.Query.Length > 0 || uri.Fragment.Length > 0 || value.Contains('?', StringComparison.Ordinal) ||
            value.Contains('#', StringComparison.Ordinal))
        {
            error = "url_query_not_allowed";
            return null;
        }
        var normalized = new Uri(uri.GetLeftPart(UriPartial.Path).TrimEnd('/'));
        if (kind == AiProviderKind.Sparky && !normalized.AbsolutePath.EndsWith("/v1", StringComparison.Ordinal))
        {
            error = "url_path_invalid";
            return null;
        }
        if (!IsHostAllowed(kind, normalized, allowedHosts))
        {
            error = "url_host_not_allowed";
            return null;
        }
        return normalized;
    }

    /// <summary>https always; http only for Sparky and only when the deployment allows it (Ai:Sparky:AllowPrivateHttp), as for its own URL.</summary>
    public static bool IsSchemeAllowed(AiProviderKind kind, Uri uri, bool allowPrivateHttp)
        => uri.Scheme == Uri.UriSchemeHttps || kind == AiProviderKind.Sparky && allowPrivateHttp && uri.Scheme == Uri.UriSchemeHttp;

    /// <summary>localhost, *.localhost and loopback address literals: only the deployment itself may point Sparky at the local machine.</summary>
    internal static bool IsLoopbackHost(Uri uri)
    {
        var host = uri.IdnHost.ToLowerInvariant().TrimEnd('.');
        return host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal) ||
               IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) &&
               IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);
    }

    /// <summary>
    /// OpenRouter: openrouter.ai or a host the deployment lists in Ai:OpenRouter:AllowedHosts, and never a private, loopback or
    /// link-local address literal (the connect-time check refuses such resolutions too). Sparky: any host when the deployment lists
    /// none (private addresses only are enforced at connect time), otherwise only the listed ones.
    /// </summary>
    public static bool IsHostAllowed(AiProviderKind kind, Uri uri, IReadOnlyCollection<string> allowedHosts)
    {
        var host = uri.IdnHost.ToLowerInvariant();
        if (kind == AiProviderKind.OpenRouter)
        {
            if (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) && !AiDeployment.IsPublic(address)) return false;
            return host == OpenRouterDefaultHost || allowedHosts.Contains(host, StringComparer.Ordinal);
        }
        // Sparky from the panel: never the local machine (only the deployment may use loopback), and with a deployment list only those hosts.
        if (IsLoopbackHost(uri)) return false;
        return allowedHosts.Count == 0 || allowedHosts.Contains(host, StringComparer.Ordinal);
    }

    /// <summary>scheme://host:port, the unit that decides whether a key may follow a URL change.</summary>
    internal static string Authority(string? url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? $"{uri.Scheme}://{uri.IdnHost.ToLowerInvariant()}:{uri.Port}" : string.Empty;

    /// <summary>Host only: the part of a URL that may appear in a log line.</summary>
    internal static string HostOf(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.IdnHost : "-";
}

/// <summary>Protects provider API keys with the application key ring (ADR-34). The ciphertext is bound to the provider.</summary>
internal sealed class AiProviderKeyProtector(IDataProtectionProvider provider)
{
    internal const string Purpose = "bBasket.Ai.ProviderSettings.ApiKey.v1";

    private IDataProtector For(AiProviderKind kind) => provider.CreateProtector(Purpose, kind.ToString());

    public string Protect(AiProviderKind kind, string apiKey) => For(kind).Protect(apiKey);

    /// <summary>Null when the ciphertext cannot be read (key ring lost or rotated away, wrong provider, tampering).</summary>
    public string? TryUnprotect(AiProviderKind kind, string protectedKey)
    {
        try { return For(kind).Unprotect(protectedKey); }
        catch (CryptographicException) { return null; }
        catch (FormatException) { return null; }
    }
}

/// <summary>
/// Effective provider settings at runtime (ADR-34). Precedence per provider: the database override saved from the admin panel
/// when it exists, else the deployment configuration (ai.env and key files, unchanged by the upgrade), else the defaults. The
/// view is cached in memory and replaced when a change is saved, so a change applies to the next call without a restart. A
/// provider without the required values is "not configured": its calls fail with an explicit error, never a fallback.
/// </summary>
internal sealed class AiProviderSettings
{
    private static readonly AiProviderKind[] Configurable = [AiProviderKind.OpenRouter, AiProviderKind.Sparky];
    private const long RetryAfterFailureMs = 5000;
    /// <summary>Expiry of an invalidated snapshot: already past (0 means "never expires").</summary>
    private const long ExpiredTick = long.MinValue;
    private static readonly EventId PermissiveInForceEvent = new(7103, "AiProviderDataPolicyPermissiveInForce");

    private sealed record Snapshot(IReadOnlyDictionary<AiProviderKind, AiProviderEffective> Effective, long Revision, long ExpiresAtTick);

    private readonly AiDeployment deployment;
    private readonly IServiceScopeFactory? scopes;
    private readonly AiProviderKeyProtector? protector;
    private readonly ILogger logger;
    private readonly object gate = new();
    private readonly ConcurrentDictionary<AiProviderKind, AiConnectionTestRecord> tests = new();
    private volatile Snapshot? snapshot;
    private long lastFailureLoggedTick = long.MinValue;

    public AiProviderSettings(AiDeployment deployment, IServiceScopeFactory? scopes, AiProviderKeyProtector? protector,
        ILogger<AiProviderSettings>? logger = null)
    {
        this.deployment = deployment;
        this.scopes = scopes;
        this.protector = protector;
        this.logger = logger ?? NullLogger<AiProviderSettings>.Instance;
    }

    /// <summary>Settings from the deployment configuration only (no database): the seam of tests and of hosts without a store.</summary>
    public static AiProviderSettings ForDeployment(AiDeployment deployment) => new(deployment, null, null);

    /// <summary>Raised after a saved change, with the provider whose settings changed (caches keyed on the connection must reset).</summary>
    public event Action<AiProviderKind>? Changed;

    public static bool IsConfigurable(AiProviderKind kind) => Configurable.Contains(kind);

    public AiProviderEffective Get(AiProviderKind kind)
        => CurrentSnapshot().Effective.TryGetValue(kind, out var value) ? value : throw new ArgumentOutOfRangeException(nameof(kind));

    /// <summary>Version of the provider's settings (0 = never overridden); the fence of queued and running jobs.</summary>
    public long Version(AiProviderKind kind) => IsConfigurable(kind) ? Get(kind).Version : 0;

    public bool IsAvailable(AiProviderKind kind) => kind switch
    {
        AiProviderKind.Fake => deployment.DefaultKind == AiProviderKind.Fake,
        _ => Get(kind).Available
    };

    /// <summary>The destinations the deployment trusts for the provider (never editable from the admin panel).</summary>
    public IReadOnlyList<string> AllowedHosts(AiProviderKind kind)
        => kind == AiProviderKind.OpenRouter ? deployment.OpenRouterAllowedHosts : deployment.SparkyAllowedHosts;

    /// <summary>The URL of the deployment configuration for the provider (the destination its key was meant for), if any.</summary>
    public string? DeploymentUrl(AiProviderKind kind)
        => kind == AiProviderKind.Sparky ? deployment.Endpoint?.AbsoluteUri.TrimEnd('/') : AiProviderUrl.OpenRouterDefault;

    /// <summary>Whether the deployment allows plain http for the provider's URLs (Ai:Sparky:AllowPrivateHttp; never for OpenRouter).</summary>
    public bool AllowPrivateHttp(AiProviderKind kind) => kind == AiProviderKind.Sparky && deployment.SparkyAllowPrivateHttp;

    /// <summary>The key of the deployment configuration for the provider, if any.</summary>
    public string? DeploymentKey(AiProviderKind kind) => kind == AiProviderKind.Sparky ? deployment.SparkyKey : deployment.OpenRouterKey;

    /// <summary>The URL and key to call the provider with, or null when it is disabled, not applicable or not configured.</summary>
    public AiProviderConnection? Connection(AiProviderKind kind)
    {
        if (!IsConfigurable(kind)) return null;
        var current = CurrentSnapshot();
        var effective = current.Effective[kind];
        return effective.Available
            ? new AiProviderConnection(effective.BaseUrl!, effective.ApiKey, current.Revision, effective.Version, effective.DataMode)
            : null;
    }

    public AiConnectionTestRecord? LastTest(AiProviderKind kind) => tests.TryGetValue(kind, out var record) ? record : null;
    public void RecordTest(AiProviderKind kind, AiConnectionTestRecord record) => tests[kind] = record;

    /// <summary>Resolves the effective settings of a provider from an optional stored row (pure; used for loading and for saving).</summary>
    public AiProviderEffective Resolve(AiProviderKind kind, AiProviderSettingsRow? row)
    {
        var sparky = kind == AiProviderKind.Sparky;
        var applicable = !sparky || deployment.DefaultKind == AiProviderKind.Sparky;
        var deploymentKey = DeploymentKey(kind);
        DateTimeOffset? updatedAt = row?.UpdatedAt;
        Guid? updatedBy = row is null ? null : row.UpdatedBy;
        var version = row?.Version ?? 0;

        if (row is { Overridden: true })
        {
            var keySource = row.ApiKeyMode switch
            {
                AiProviderSettingsRow.KeyDatabase => AiKeySource.Database,
                AiProviderSettingsRow.KeyNone => AiKeySource.None,
                _ => AiKeySource.Deployment
            };
            string? key = keySource switch
            {
                AiKeySource.Database => row.ApiKeyProtected is { } cipher ? protector?.TryUnprotect(kind, cipher) : null,
                AiKeySource.Deployment => deploymentKey,
                _ => null
            };
            var allowed = Uri.TryCreate(row.BaseUrl, UriKind.Absolute, out var uri) &&
                          AiProviderUrl.IsSchemeAllowed(kind, uri, AllowPrivateHttp(kind)) &&
                          AiProviderUrl.IsHostAllowed(kind, uri, AllowedHosts(kind));
            // Only OpenRouter has a data policy; an unknown stored value is read as the protected default, never as permissive.
            var dataMode = kind == AiProviderKind.OpenRouter && AiDataModes.TryParse(row.DataMode, out var stored) ? stored : AiDataMode.Protected;
            return new AiProviderEffective(kind, applicable, row.BaseUrl, allowed, row.Enabled, AiSettingsSource.Database,
                AiSettingsSource.Database, AiSettingsSource.Database, keySource, key,
                keySource == AiKeySource.Database && key is null, version, updatedAt, updatedBy, dataMode);
        }

        var keyFromDeployment = deploymentKey is null ? AiKeySource.None : AiKeySource.Deployment;
        if (sparky)
        {
            var url = deployment.Endpoint?.AbsoluteUri.TrimEnd('/');
            return new AiProviderEffective(kind, applicable, url, true, applicable,
                applicable ? AiSettingsSource.Deployment : AiSettingsSource.Default,
                url is null ? AiSettingsSource.Default : AiSettingsSource.Deployment,
                applicable ? AiSettingsSource.Deployment : AiSettingsSource.Default, keyFromDeployment, deploymentKey, false,
                version, updatedAt, updatedBy);
        }
        var enabled = deployment.OpenRouterEnabled;
        return new AiProviderEffective(kind, applicable, AiProviderUrl.OpenRouterDefault, true, enabled,
            enabled || deploymentKey is not null ? AiSettingsSource.Deployment : AiSettingsSource.Default, AiSettingsSource.Default,
            enabled ? AiSettingsSource.Deployment : AiSettingsSource.Default, keyFromDeployment, deploymentKey, false, version,
            updatedAt, updatedBy);
    }

    /// <summary>Replaces the cached view with the given stored rows and notifies subscribers.</summary>
    public void Apply(IReadOnlyCollection<AiProviderSettingsRow> rows) => Replace(rows, keepNewer: false);

    /// <summary>
    /// Applies the rows of a committed save or reset, as read inside its write transaction (no database access, nothing to cancel).
    /// A provider never steps back to an older version: a save that committed later may already have been applied.
    /// </summary>
    public void ApplyCommitted(IReadOnlyCollection<AiProviderSettingsRow> rows) => Replace(rows, keepNewer: true);

    /// <summary>
    /// Expires the cached view after a failure that followed a commit: the next read reloads it from the database, so a committed
    /// change (a data policy included) can never stay unapplied in this process. The revision keeps counting.
    /// </summary>
    public void Invalidate()
    {
        lock (gate)
        {
            if (snapshot is { } current) snapshot = current with { ExpiresAtTick = ExpiredTick };
        }
    }

    private void Replace(IReadOnlyCollection<AiProviderSettingsRow> rows, bool keepNewer)
    {
        Snapshot? previous;
        Snapshot next;
        lock (gate)
        {
            previous = snapshot;
            next = Build(rows, (previous?.Revision ?? 0) + 1, 0);
            if (keepNewer && previous is not null)
            {
                next = next with
                {
                    Effective = Configurable.ToDictionary(kind => kind, kind =>
                        previous.Effective[kind].Version > next.Effective[kind].Version ? previous.Effective[kind] : next.Effective[kind])
                };
            }
            snapshot = next;
        }
        Notify(previous, next);
    }

    private void Notify(Snapshot? previous, Snapshot next)
    {
        foreach (var kind in Configurable)
        {
            if (previous is null || previous.Effective[kind].Version != next.Effective[kind].Version ||
                previous.Effective[kind].Source != next.Effective[kind].Source)
            {
                // What was learned or tested with the old URL, key or switch no longer applies.
                tests.TryRemove(kind, out _);
                Changed?.Invoke(kind);
            }
        }
    }

    private Snapshot CurrentSnapshot()
    {
        var current = snapshot;
        if (current is not null && (current.ExpiresAtTick == 0 || Environment.TickCount64 < current.ExpiresAtTick)) return current;
        Snapshot? reloaded = null;
        Snapshot? replaced = null;
        try
        {
            lock (gate)
            {
                current = snapshot;
                if (current is not null && (current.ExpiresAtTick == 0 || Environment.TickCount64 < current.ExpiresAtTick)) return current;
                return LoadLocked(current, out reloaded, out replaced);
            }
        }
        finally
        {
            // Outside the lock: subscribers (catalog reset) must not run under it. A reload after an invalidation or a failed read
            // may bring another version: what was learned with the old one is dropped, as after a save.
            if (reloaded is not null && replaced is not null) Notify(replaced, reloaded);
        }
    }

    private Snapshot LoadLocked(Snapshot? current, out Snapshot? reloaded, out Snapshot? replaced)
    {
        reloaded = null;
        replaced = current;
        var revision = (current?.Revision ?? 0) + 1;
        if (scopes is null) return snapshot = Build([], revision, 0);
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<BasketDbContext>();
            var rows = db.Set<AiProviderSettingsRow>().AsNoTracking().ToList();
            reloaded = snapshot = Build(rows, revision, 0);
            WarnIfPermissive(reloaded);
            return reloaded;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            var now = Environment.TickCount64;
            if (IsMissingTable(exception))
            {
                // Not migrated yet: there cannot be any override, so the deployment configuration is the whole truth; retry soon.
                if (now - lastFailureLoggedTick > 60_000)
                {
                    lastFailureLoggedTick = now;
                    logger.LogWarning("AI provider settings table is missing; using the deployment configuration.");
                }
                return snapshot = Build([], revision, now + RetryAfterFailureMs);
            }
            // Any other read failure: an override (a disabled provider, another URL or key) may exist and cannot be seen, so the
            // configurable providers are treated as not configured instead of falling back to the deployment values. Versions
            // are kept so the fence of pinned jobs is unchanged. Retry soon.
            if (now - lastFailureLoggedTick > 60_000)
            {
                lastFailureLoggedTick = now;
                logger.LogWarning("AI provider settings could not be read from the database ({Type}); the configurable providers are treated as not configured until it can be read.",
                    exception.GetType().Name);
            }
            var unreadable = Configurable.ToDictionary(kind => kind, kind => Resolve(kind, null) with
            {
                BaseUrl = null, UrlAllowed = false, ApiKey = null, KeySource = AiKeySource.None, KeyUnreadable = false,
                Version = current is not null && current.Effective.TryGetValue(kind, out var known) ? known.Version : 0
            });
            return snapshot = new Snapshot(unreadable, revision, now + RetryAfterFailureMs);
        }
    }

    /// <summary>
    /// Every load from the database (process start, reload after an invalidation) states a permissive OpenRouter policy as a warning
    /// (ADR-35): it is an explicit admin choice, but one that must stay visible in the logs of every run, not only at the change.
    /// </summary>
    private void WarnIfPermissive(Snapshot loaded)
    {
        var openRouter = loaded.Effective[AiProviderKind.OpenRouter];
        if (openRouter.DataMode != AiDataMode.Permissive) return;
        logger.Log(LogLevel.Warning, PermissiveInForceEvent,
            "AI provider data policy in force: provider {Provider} is {DataPolicy} (data_collection {DataCollection}, zdr {Zdr}), set by {ActorId} at {At}; version {Version}.",
            AiProviderKind.OpenRouter, AiDataModes.PermissiveName, AiDataModes.DataCollection(AiDataMode.Permissive),
            AiDataModes.Zdr(AiDataMode.Permissive), openRouter.UpdatedBy, openRouter.UpdatedAt, openRouter.Version);
    }

    /// <summary>PostgreSQL 42P01 (undefined table) anywhere in the exception chain.</summary>
    private static bool IsMissingTable(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is Npgsql.PostgresException { SqlState: "42P01" }) return true;
        }
        return false;
    }

    private Snapshot Build(IReadOnlyCollection<AiProviderSettingsRow> rows, long revision, long expiresAtTick)
    {
        var effective = Configurable.ToDictionary(kind => kind,
            kind => Resolve(kind, rows.FirstOrDefault(row => string.Equals(row.Provider, kind.ToString(), StringComparison.Ordinal))));
        foreach (var item in effective.Values.Where(item => item.KeyUnreadable))
        {
            logger.LogWarning("The stored API key of provider {Provider} cannot be decrypted with the current key ring; it must be entered again.",
                item.Kind);
        }
        return new Snapshot(effective, revision, expiresAtTick);
    }
}

/// <summary>
/// Loads the provider settings once when the API starts, so the data policy in force is stated in the log of every run (a permissive
/// OpenRouter policy is a warning, ADR-35) instead of only at the first AI call. Runs off the startup path: it never delays the host.
/// </summary>
internal sealed class AiDataPolicyStartupCheck(AiProviderSettings settings) : Microsoft.Extensions.Hosting.IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = Task.Run(() => settings.Get(AiProviderKind.OpenRouter), CancellationToken.None);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
