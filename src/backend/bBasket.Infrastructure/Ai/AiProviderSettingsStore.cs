using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace bBasket.Infrastructure.Ai;

/// <summary>Configuration state of a provider: switched off, switched on but missing something, or usable.</summary>
public enum AiProviderConfigState { Configured, NotConfigured, Disabled }

/// <summary>
/// Settings of one provider for the admin panel. Never carries the API key: only whether one is usable and where it comes from.
/// Source is the overall origin; UrlSource, EnabledSource and ApiKeySource say where each value comes from (Default = built-in
/// default, or no key anywhere).
/// </summary>
public sealed record AiProviderSettingsView(AiProviderKind Provider, bool Applicable, string? Url, string? DefaultUrl, bool Enabled,
    AiProviderConfigState State, AiSettingsSource Source, AiSettingsSource UrlSource, AiSettingsSource EnabledSource,
    AiSettingsSource ApiKeySource, bool HasApiKey, bool ApiKeyUnreadable, bool Configured, bool Available,
    IReadOnlyList<string> AllowedHosts, long Version, DateTimeOffset? UpdatedAt, Guid? UpdatedBy, AiConnectionTestRecord? LastTest,
    AiDataMode? DataMode = null, AiSettingsSource DataModeSource = AiSettingsSource.Default);

/// <summary>
/// A requested change. ApiKey is only read for <see cref="AiApiKeyAction.Replace"/>; it is write-only and never printed.
/// DataMode (OpenRouter only, ADR-35): null keeps the current mode (protected on a first save). Moving to permissive needs
/// <paramref name="DataModeAcknowledged"/>: the administrator has read the consequences.
/// </summary>
public sealed record AiProviderSettingsChange(string? Url, bool? Enabled, AiApiKeyAction KeyAction, string? ApiKey,
    AiDataMode? DataMode = null, bool DataModeAcknowledged = false)
{
    public override string ToString() => nameof(AiProviderSettingsChange);
}

public sealed record AiConnectionTestResult(bool Ok, string Status, int? HttpStatus, int LatencyMs);

/// <summary>Capability re-check inside the write transaction, shared by the admin stores: a revoked or re-stamped session cannot save.</summary>
internal static class AiAdminGuard
{
    public static async Task<bool> IsAuthorizedAsync(BasketDbContext db, Guid actorId, string? securityStamp, CancellationToken cancellationToken)
        => await db.Database.SqlQuery<bool>($"""
            SELECT true AS "Value" FROM personal.account_grants AS g
            JOIN personal.asp_net_users AS u ON u.id = g.user_id
            WHERE g.user_id = {actorId} AND u.security_stamp = {securityStamp}
            AND g.capability = 'AiConfigurationAdmin' AND u.is_active AND g.is_active
            FOR SHARE OF g, u
            """).SingleOrDefaultAsync(cancellationToken);
}

/// <summary>
/// Reads and saves the provider settings edited from the admin panel (ADR-34). Writes are optimistic (If-Match version), serialized
/// by an advisory lock, re-authorized inside the transaction and applied to the running process without a restart. Each change
/// is logged as a structured event (who, when, which provider, key changed yes/no) that never contains the key.
/// </summary>
public sealed class AiProviderSettingsStore
{
    private const long SettingsLock = 0x624261736B657413;
    private const int MaxKeyLength = 512;
    private static readonly EventId ChangedEvent = new(7101, "AiProviderSettingsChanged");
    private static readonly EventId DataPolicyChangedEvent = new(7102, "AiProviderDataPolicyChanged");
    private static readonly EventId UncertainCommitEvent = new(7104, "AiProviderSettingsCommitUncertain");

    private readonly BasketDbContext db;
    private readonly AiProviderSettings settings;
    private readonly AiProviderKeyProtector protector;
    private readonly TimeProvider clock;
    private readonly ILogger<AiProviderSettingsStore> logger;

    internal AiProviderSettingsStore(BasketDbContext db, AiProviderSettings settings, AiProviderKeyProtector protector, TimeProvider clock,
        ILogger<AiProviderSettingsStore> logger)
    {
        this.db = db;
        this.settings = settings;
        this.protector = protector;
        this.clock = clock;
        this.logger = logger;
    }

    public AiProviderSettingsView Get(AiProviderKind kind)
    {
        EnsureConfigurable(kind);
        return ViewOf(kind);
    }

    public async Task<AiProviderSettingsView> SaveAsync(AiProviderKind kind, AiProviderSettingsChange change, long expectedVersion,
        Guid actorId, string? securityStamp, CancellationToken cancellationToken)
    {
        EnsureConfigurable(kind);
        EnsureApplicable(kind);
        var uri = AiProviderUrl.TryNormalize(kind, change.Url, settings.AllowedHosts(kind), settings.AllowPrivateHttp(kind), out var error)
            ?? throw new AiConfigurationException(400, error);
        if (change.Enabled is not { } enabled) throw new AiConfigurationException(400, "invalid_settings");
        var apiKey = ValidateKey(change);
        // The data policy exists for OpenRouter only: a Sparky save carrying one is a malformed request, not a silent no-op.
        if (change.DataMode is not null && kind != AiProviderKind.OpenRouter) throw new AiConfigurationException(400, "data_mode_not_supported");
        var url = uri.AbsoluteUri.TrimEnd('/');

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({SettingsLock})", cancellationToken);
        if (!await AiAdminGuard.IsAuthorizedAsync(db, actorId, securityStamp, cancellationToken))
            throw new AiConfigurationException(403, "forbidden");

        var name = kind.ToString();
        // Every row is read under the lock (fresh, untracked): with the row written below, they are what the running process applies
        // once this change is committed.
        var stored = await db.Set<AiProviderSettingsRow>().AsNoTracking().ToListAsync(cancellationToken);
        var row = await db.Set<AiProviderSettingsRow>().SingleOrDefaultAsync(item => item.Provider == name, cancellationToken);
        if ((row?.Version ?? 0) != expectedVersion) throw new AiConfigurationException(412, "settings_version_mismatch");

        // A key never follows a URL change to another host silently: the stored key was entrusted to the old host. Keeping the
        // key (or going back to the deployment key) on a different host needs an explicit replace or remove instead.
        var before = settings.Resolve(kind, row);
        // Keep: the key stays with the host it was entrusted to. UseDeployment: the deployment key is only meant for the deployment's own
        // destination.
        // "A key exists" comes from where the key is kept (stored ciphertext or deployment key), never from the decrypted value: a
        // stored key that can no longer be read must not follow a host change either. An unknown previous destination counts as
        // different.
        var keyExists = before.KeySource switch
        {
            AiKeySource.Database => true,
            AiKeySource.Deployment => settings.DeploymentKey(kind) is not null,
            _ => false
        };
        var newAuthority = AiProviderUrl.Authority(url);
        var keyMovesHost = change.KeyAction switch
        {
            AiApiKeyAction.Keep => keyExists && (before.BaseUrl is null || AiProviderUrl.Authority(before.BaseUrl) != newAuthority),
            AiApiKeyAction.UseDeployment => settings.DeploymentKey(kind) is not null &&
                                            (settings.DeploymentUrl(kind) is not { } deploymentUrl ||
                                             AiProviderUrl.Authority(deploymentUrl) != newAuthority),
            _ => false
        };
        if (keyMovesHost) throw new AiConfigurationException(422, "api_key_required");

        string mode;
        string? cipher;
        switch (change.KeyAction)
        {
            case AiApiKeyAction.Replace: mode = AiProviderSettingsRow.KeyDatabase; cipher = protector.Protect(kind, apiKey!); break;
            case AiApiKeyAction.Remove: mode = AiProviderSettingsRow.KeyNone; cipher = null; break;
            case AiApiKeyAction.UseDeployment: mode = AiProviderSettingsRow.KeyDeployment; cipher = null; break;
            case AiApiKeyAction.Keep when row is { Overridden: true }: mode = row.ApiKeyMode; cipher = row.ApiKeyProtected; break;
            default: mode = AiProviderSettingsRow.KeyDeployment; cipher = null; break;
        }

        // Data policy (ADR-35): omitted = keep (protected on a first save). The stricter-to-looser move is explicit and acknowledged;
        // going back to protected needs no acknowledgement.
        var previousMode = kind == AiProviderKind.OpenRouter ? before.DataMode : AiDataMode.Protected;
        var newMode = kind == AiProviderKind.OpenRouter ? change.DataMode ?? previousMode : AiDataMode.Protected;
        if (newMode == AiDataMode.Permissive && previousMode != AiDataMode.Permissive && !change.DataModeAcknowledged)
            throw new AiConfigurationException(422, "data_mode_ack_required");

        var keyChanged = change.KeyAction is AiApiKeyAction.Replace or AiApiKeyAction.Remove or AiApiKeyAction.UseDeployment;
        var urlChanged = before.BaseUrl != url;
        var now = clock.GetUtcNow();
        if (row is null)
        {
            row = new AiProviderSettingsRow { Provider = name };
            db.Set<AiProviderSettingsRow>().Add(row);
        }
        row.Overridden = true;
        row.BaseUrl = url;
        row.Enabled = enabled;
        row.ApiKeyMode = mode;
        row.ApiKeyProtected = cipher;
        row.DataMode = AiDataModes.Name(newMode);
        row.Version = expectedVersion + 1;
        row.UpdatedBy = actorId;
        row.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        await CommitAsync(transaction, kind, actorId, now, AiDataModes.Name(previousMode), AiDataModes.Name(newMode), row.Version);

        // Audit first, right after the commit: the change is durable whatever happens next.
        logger.Log(LogLevel.Information, ChangedEvent,
            "AI provider settings saved: provider {Provider} by {ActorId} at {At}; url changed {UrlChanged} (host {Host}), enabled {Enabled}, API key action {KeyAction}, key changed {KeyChanged}, data policy {PreviousDataPolicy} -> {DataPolicy}; version {Version}.",
            kind, actorId, now, urlChanged, AiProviderUrl.HostOf(url), enabled, change.KeyAction, keyChanged,
            AiDataModes.Name(previousMode), AiDataModes.Name(newMode), row.Version);
        if (newMode != previousMode)
        {
            // A change of the data-retention policy is the one setting that alters what happens to receipt photos at the provider.
            logger.Log(newMode == AiDataMode.Permissive ? LogLevel.Warning : LogLevel.Information, DataPolicyChangedEvent,
                "AI provider data policy changed: provider {Provider} by {ActorId} at {At}: {PreviousDataPolicy} -> {DataPolicy} (data_collection {DataCollection}, zdr {Zdr}); version {Version}.",
                kind, actorId, now, AiDataModes.Name(previousMode), AiDataModes.Name(newMode), AiDataModes.DataCollection(newMode),
                AiDataModes.Zdr(newMode), row.Version);
        }
        Publish([.. stored.Where(item => item.Provider != name), row]);
        return ViewOf(kind);
    }

    /// <summary>Drops the override: the deployment configuration applies again. The row stays as a tombstone so versions never repeat.</summary>
    public async Task<AiProviderSettingsView> ResetAsync(AiProviderKind kind, long expectedVersion, Guid actorId, string? securityStamp,
        CancellationToken cancellationToken)
    {
        EnsureConfigurable(kind);
        EnsureApplicable(kind);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({SettingsLock})", cancellationToken);
        if (!await AiAdminGuard.IsAuthorizedAsync(db, actorId, securityStamp, cancellationToken))
            throw new AiConfigurationException(403, "forbidden");

        var name = kind.ToString();
        var stored = await db.Set<AiProviderSettingsRow>().AsNoTracking().ToListAsync(cancellationToken);
        var row = await db.Set<AiProviderSettingsRow>().SingleOrDefaultAsync(item => item.Provider == name, cancellationToken);
        if ((row?.Version ?? 0) != expectedVersion) throw new AiConfigurationException(412, "settings_version_mismatch");
        if (row is not { Overridden: true }) return ViewOf(kind);

        var now = clock.GetUtcNow();
        row.Overridden = false;
        row.BaseUrl = null;
        row.Enabled = false;
        row.ApiKeyMode = AiProviderSettingsRow.KeyDeployment;
        row.ApiKeyProtected = null;
        // The deployment configuration knows no permissive mode: a reset always returns to the protected default (ADR-35).
        var droppedMode = row.DataMode;
        row.DataMode = AiDataModes.ProtectedName;
        row.Version = expectedVersion + 1;
        row.UpdatedBy = actorId;
        row.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        await CommitAsync(transaction, kind, actorId, now, droppedMode, AiDataModes.ProtectedName, row.Version);

        // Audit first, right after the commit, as for a save.
        logger.Log(LogLevel.Information, ChangedEvent,
            "AI provider settings reset to the deployment configuration: provider {Provider} by {ActorId} at {At}; data policy {PreviousDataPolicy} -> {DataPolicy}; version {Version}.",
            kind, actorId, now, droppedMode, AiDataModes.ProtectedName, row.Version);
        Publish([.. stored.Where(item => item.Provider != name), row]);
        return ViewOf(kind);
    }

    /// <summary>
    /// Commits without the request's token: once the change is written, a client that goes away must not leave the outcome open.
    /// If the commit reports a failure the outcome is unknown (it may have reached the database): the attempt is logged, and the
    /// cached settings are expired so the next read takes them from the database, never from memory.
    /// </summary>
    private async Task CommitAsync(IDbContextTransaction transaction, AiProviderKind kind, Guid actorId, DateTimeOffset at,
        string previousPolicy, string policy, long version)
    {
        try { await transaction.CommitAsync(CancellationToken.None); }
        catch (Exception exception)
        {
            settings.Invalidate();
            logger.Log(LogLevel.Warning, UncertainCommitEvent,
                "AI provider settings change with unknown outcome: provider {Provider} by {ActorId} at {At}, data policy {PreviousDataPolicy} -> {DataPolicy}, version {Version}; the commit failed ({Type}) and the settings are reloaded from the database.",
                kind, actorId, at, previousPolicy, policy, version, exception.GetType().Name);
            throw;
        }
    }

    /// <summary>
    /// Applies the committed change to the running process from the rows already read and written in the transaction: no further
    /// database access and no cancellation between the commit and the in-memory policy (ADR-34/35). Should applying fail anyway,
    /// the cached settings are expired so the next read (the view returned right after) reloads the committed state.
    /// </summary>
    private void Publish(IReadOnlyCollection<AiProviderSettingsRow> rows)
    {
        try { settings.ApplyCommitted(rows); }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            settings.Invalidate();
            logger.LogError("AI provider settings committed but not applied in memory ({Type}); they are reloaded from the database.",
                exception.GetType().Name);
        }
    }

    private AiProviderSettingsView ViewOf(AiProviderKind kind)
    {
        var effective = settings.Get(kind);
        var sparkyOff = kind == AiProviderKind.Sparky && !effective.Applicable;
        var state = !effective.Applicable ? AiProviderConfigState.NotConfigured : !effective.Enabled ? AiProviderConfigState.Disabled
            : effective.Configured ? AiProviderConfigState.Configured : AiProviderConfigState.NotConfigured;
        var keySource = effective.KeySource switch
        {
            AiKeySource.Database => AiSettingsSource.Database,
            AiKeySource.Deployment => AiSettingsSource.Deployment,
            _ => AiSettingsSource.Default
        };
        return new AiProviderSettingsView(kind, effective.Applicable, sparkyOff ? null : effective.BaseUrl,
            kind == AiProviderKind.OpenRouter ? AiProviderUrl.OpenRouterDefault : null, effective.Enabled, state, effective.Source,
            effective.UrlSource, effective.EnabledSource, keySource, effective.ApiKey is not null, effective.KeyUnreadable,
            effective.Configured, effective.Available, settings.AllowedHosts(kind), effective.Version, effective.UpdatedAt,
            effective.UpdatedBy, settings.LastTest(kind), kind == AiProviderKind.OpenRouter ? effective.DataMode : null,
            effective.Source == AiSettingsSource.Database ? AiSettingsSource.Database : AiSettingsSource.Default);
    }

    /// <summary>The key to store for Replace; for every other action no key may be sent. Validation errors are 400 invalid_api_key.</summary>
    internal static string? ValidateKey(AiProviderSettingsChange change)
    {
        if (change.KeyAction != AiApiKeyAction.Replace)
        {
            if (change.ApiKey is not null) throw new AiConfigurationException(400, "invalid_api_key");
            return null;
        }
        var key = change.ApiKey?.Trim();
        if (string.IsNullOrEmpty(key) || key.Length > MaxKeyLength || key.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
            throw new AiConfigurationException(400, "invalid_api_key");
        return key;
    }

    internal static void EnsureConfigurable(AiProviderKind kind)
    {
        if (!AiProviderSettings.IsConfigurable(kind)) throw new AiConfigurationException(400, "provider_not_configurable");
    }

    private void EnsureApplicable(AiProviderKind kind)
    {
        if (!settings.Get(kind).Applicable) throw new AiConfigurationException(409, "provider_not_applicable");
    }
}

/// <summary>
/// Free connection test of a provider (ADR-34): OpenRouter GET {url}/key, Sparky GET {url}/models. Neither bills anything. Tests the
/// saved settings, or a candidate URL/key from the request without saving it. The result carries only an outcome code, the HTTP
/// status and the latency: never the key, the body or the headers. Redirects are never followed.
/// </summary>
public sealed class AiProviderConnectionTester
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly AiProviderSettings settings;
    private readonly Func<AiProviderKind, HttpClient> clients;
    private readonly TimeProvider clock;
    private readonly ILogger<AiProviderConnectionTester> logger;

    internal AiProviderConnectionTester(AiProviderSettings settings, Func<AiProviderKind, HttpClient> clients, TimeProvider clock,
        ILogger<AiProviderConnectionTester> logger)
    {
        this.settings = settings;
        this.clients = clients;
        this.clock = clock;
        this.logger = logger;
    }

    public async Task<AiConnectionTestResult> TestAsync(AiProviderKind kind, string? candidateUrl, string? candidateApiKey,
        CancellationToken cancellationToken)
    {
        AiProviderSettingsStore.EnsureConfigurable(kind);
        var effective = settings.Get(kind);
        if (!effective.Applicable) throw new AiConfigurationException(409, "provider_not_applicable");

        var url = effective.UrlAllowed ? effective.BaseUrl : null;
        var key = effective.ApiKey;
        var candidate = candidateUrl is not null || candidateApiKey is not null;
        if (candidateUrl is not null)
        {
            var uri = AiProviderUrl.TryNormalize(kind, candidateUrl, settings.AllowedHosts(kind), settings.AllowPrivateHttp(kind), out var error)
                ?? throw new AiConfigurationException(400, error);
            url = uri.AbsoluteUri.TrimEnd('/');
            // The stored key is never sent to a host the admin has not saved it for.
            if (candidateApiKey is null && effective.ApiKey is not null && AiProviderUrl.Authority(effective.BaseUrl) != AiProviderUrl.Authority(url))
                throw new AiConfigurationException(422, "api_key_required");
        }
        if (candidateApiKey is not null)
        {
            key = AiProviderSettingsStore.ValidateKey(new AiProviderSettingsChange(null, null, AiApiKeyAction.Replace, candidateApiKey));
        }
        // OpenRouter needs a key; Sparky (llama.cpp) is tested without any Authorization header when it has none.
        if (url is null || (key is null && kind == AiProviderKind.OpenRouter) || effective.KeyUnreadable && candidateApiKey is null)
            return Finish(kind, new AiConnectionTestResult(false, "not_configured", null, 0), candidate);

        var path = kind == AiProviderKind.OpenRouter ? "/key" : "/models";
        var watch = Stopwatch.StartNew();
        string status;
        int? httpStatus = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, url + path);
            if (key is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            // Headers only: the body is never read, so it can neither be logged nor returned.
            using var response = await clients(kind).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            httpStatus = (int)response.StatusCode;
            status = response.StatusCode switch
            {
                >= HttpStatusCode.OK and < HttpStatusCode.MultipleChoices => "ok",
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "unauthorized",
                HttpStatusCode.TooManyRequests => "rate_limited",
                >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest => "redirect_refused",
                _ => "http_error"
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { status = "timeout"; }
        catch (Exception exception) when (exception is HttpRequestException or IOException) { status = "unreachable"; }
        watch.Stop();

        var latency = (int)Math.Min(watch.ElapsedMilliseconds, int.MaxValue);
        logger.LogInformation("AI provider connection test: provider {Provider} host {Host} outcome {Outcome} in {LatencyMs} ms.",
            kind, AiProviderUrl.HostOf(url), status, latency);
        return Finish(kind, new AiConnectionTestResult(status == "ok", status, httpStatus, latency), candidate);
    }

    /// <summary>Only a test of the saved settings is remembered (shown by the settings view); a candidate test is not.</summary>
    private AiConnectionTestResult Finish(AiProviderKind kind, AiConnectionTestResult result, bool candidate)
    {
        if (!candidate)
            settings.RecordTest(kind, new AiConnectionTestRecord(clock.GetUtcNow(), result.Ok, result.Status, result.HttpStatus, result.LatencyMs));
        return result;
    }
}
