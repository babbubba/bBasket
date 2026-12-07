using System.Text.Json;
using System.Text.Json.Serialization;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.ClientModel;

namespace bBasket.Infrastructure.Ai;

public sealed class AiConfigurationRevision
{
    public Guid Id { get; set; }
    public long Version { get; set; }
    public Guid ActorId { get; set; }
    public required string ProfilesJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// Reasoning and MaxOutputTokens are what the revision pinned (null = legacy revision saved before they existed: no reasoning parameter
/// is sent and the contract's default budget applies). ReasoningCode is the stable text code (see AiReasoningPolicy.Code); EffectiveMaxOutputTokens
/// is the budget a call sends (pinned value, else the contract default).
/// </summary>
public sealed record AiSelection(AiSpecialist Specialist, string? Model, AiProviderKind? Provider, string? ContractVersion,
    AiReasoningSetting? Reasoning = null, int? MaxOutputTokens = null, string? ReasoningCode = null, int? EffectiveMaxOutputTokens = null);
public sealed record AiConfigurationView(long Version, IReadOnlyList<AiSelection> Selections);
public sealed class AiConfigurationException(int status, string code) : Exception
{
    public int Status => status;
    public string Code => code;
}

/// <summary>Token prices are USD per 1M tokens; Image and Request are USD per image / per request as published. Null = unknown, not free.</summary>
public sealed record AiModelPricing(decimal? PromptPerMillion, decimal? CompletionPerMillion, decimal? InputCacheReadPerMillion,
    decimal? ImageUsd, decimal? RequestUsd);

public sealed record AiModelEntry(string Model, AiProviderKind Provider, string? Name, IReadOnlyList<AiSpecialist> Specialists,
    bool VisionVerified, bool StructuredOutput, IReadOnlyList<string> InputModalities, IReadOnlyList<string> OutputModalities,
    int? ContextLength, int? MaxCompletionTokens, AiModelPricing? Pricing, IReadOnlyList<AiSpecialistCompatibility> Compatibility,
    AiDataPolicy? DataPolicy = null, AiReasoningCapability? Reasoning = null);

/// <summary>Reason is a sanitized code (never an HTTP detail or secret). CatalogFetchedAt/Stale apply to catalog-based providers.</summary>
public sealed record AiProviderStatus(AiProviderKind Kind, bool Enabled, bool Configured, bool Available, string? Reason,
    DateTimeOffset? CatalogFetchedAt, bool Stale);

public sealed record AiCatalogRefreshOutcome(AiProviderStatus Status, bool Throttled, int RetryAfterSeconds);

public sealed class AiConfigurationStore
{
    public const string FakeDefaultPin = "ai-fake-default-v1";
    private const string UnconfiguredPin = "ai-unconfigured-v1";
    private const long ConfigurationLock = 0x624261736B657412;
    private static readonly JsonSerializerOptions StorageJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    private readonly BasketDbContext db;
    private readonly AiProviderRouter providers;
    private readonly TimeProvider clock;

    internal AiConfigurationStore(BasketDbContext db, AiProviderRouter providers, TimeProvider clock)
    {
        this.db = db;
        this.providers = providers;
        this.clock = clock;
    }

    // Receipt extraction needs both its specialists on an available provider.
    public Task<string> PinCurrentAsync(CancellationToken cancellationToken)
        => PinCurrentAsync([AiSpecialist.ReceiptTranscriber, AiSpecialist.ReceiptExtractor], cancellationToken);

    /// <summary>Pins the current configuration snapshot for work that needs exactly these specialists, each on a currently available provider.</summary>
    public async Task<string> PinCurrentAsync(IReadOnlyCollection<AiSpecialist> required, CancellationToken cancellationToken)
    {
        var current = await CurrentAsync(cancellationToken);
        if (current is null) return providers.DefaultKind == AiProviderKind.Fake ? FakeDefaultPin : UnconfiguredPin;
        var profiles = Profiles(current);
        var ready = required.All(specialist =>
            profiles.SingleOrDefault(row => row.Specialist == specialist) is { } pin && providers.IsAvailable(pin.Provider));
        return ready ? $"ai-{current.Id:N}{ProviderFence(required.Select(specialist => profiles.Single(row => row.Specialist == specialist).Provider))}"
            : UnconfiguredPin;
    }

    /// <summary>
    /// Version fence of the provider settings (ADR-34): ".o{n}" / ".s{n}" with the version of the OpenRouter / Sparky settings
    /// at pin time, omitted while 0 (never overridden), so pins of unchanged installs keep their plain form. A call whose pin's
    /// provider has a different version now is refused (see <see cref="ProviderSettingsCurrent"/>). Only providers used by the pinned
    /// specialists are recorded.
    /// </summary>
    private string ProviderFence(IEnumerable<AiProviderKind> used)
    {
        var fence = "";
        var kinds = used.ToHashSet();
        if (kinds.Contains(AiProviderKind.OpenRouter) && providers.Settings.Version(AiProviderKind.OpenRouter) is > 0 and var openRouter)
            fence += $".o{openRouter}";
        if (kinds.Contains(AiProviderKind.Sparky) && providers.Settings.Version(AiProviderKind.Sparky) is > 0 and var sparky)
            fence += $".s{sparky}";
        return fence;
    }

    /// <summary>Splits a snapshot into its revision id and the recorded provider settings versions; false when malformed.</summary>
    private static bool TryParseSnapshot(string snapshot, out Guid id, out long openRouter, out long sparky)
    {
        id = default;
        openRouter = sparky = 0;
        if (!snapshot.StartsWith("ai-", StringComparison.Ordinal)) return false;
        var parts = snapshot[3..].Split('.');
        if (!Guid.TryParseExact(parts[0], "N", out id)) return false;
        foreach (var part in parts.Skip(1))
        {
            if (part.Length < 2 || !long.TryParse(part.AsSpan(1), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var version)) return false;
            switch (part[0])
            {
                case 'o' when openRouter == 0: openRouter = version; break;
                case 's' when sparky == 0: sparky = version; break;
                default: return false;
            }
        }
        return true;
    }

    /// <summary>
    /// False when the settings (URL, key, switch) of the pin's provider changed since the snapshot was pinned: a queued or running
    /// job must not silently continue against another endpoint or with another key. Fake pins and plain snapshots are unaffected.
    /// </summary>
    /// <summary>The settings version of the pin's provider recorded in the snapshot, handed to the provider as the fence; null when none applies.</summary>
    public long? RecordedSettingsVersion(string snapshot, AiModelPin pin)
    {
        if (!AiProviderSettings.IsConfigurable(pin.Provider)) return null;
        if (!TryParseSnapshot(snapshot, out _, out var openRouter, out var sparky)) return null;
        return pin.Provider == AiProviderKind.OpenRouter ? openRouter : sparky;
    }

    public bool ProviderSettingsCurrent(string snapshot, AiModelPin pin)
    {
        if (!AiProviderSettings.IsConfigurable(pin.Provider)) return true;
        if (!TryParseSnapshot(snapshot, out _, out var openRouter, out var sparky)) return true;
        return (pin.Provider == AiProviderKind.OpenRouter ? openRouter : sparky) == providers.Settings.Version(pin.Provider);
    }

    public async Task<AiModelPin?> ResolvePinAsync(string snapshot, AiSpecialist specialist, CancellationToken cancellationToken)
    {
        if (snapshot == FakeDefaultPin)
        {
            return AiDeployment.BuiltInFakeProfiles().Single(row => row.Specialist == specialist);
        }

        if (!TryParseSnapshot(snapshot, out var id, out _, out _)) return null;
        var revision = await db.Set<AiConfigurationRevision>().AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        // A revision stores the model choice; the contract version is code. A revision saved before a contract bump
        // (v3 to v4) would otherwise fail every call as invalid input until an administrator saved it again.
        return revision is null ? null : Profiles(revision).SingleOrDefault(row => row.Specialist == specialist) is { } pin
            ? pin with { Version = AiContracts.VersionFor(specialist, pin.Provider) } : null;
    }

    public async Task<AiConfigurationView> GetAsync(CancellationToken cancellationToken)
    {
        var current = await CurrentAsync(cancellationToken);
        return ToView(current?.Version ?? 0, current is null ? DefaultProfiles() : Profiles(current));
    }

    /// <summary>Provider state from deployment and last known discovery outcome; makes no network call.</summary>
    public IReadOnlyList<AiProviderStatus> GetProviders()
    {
        var result = new List<AiProviderStatus>();
        if (providers.DefaultKind == AiProviderKind.Fake) result.Add(StatusOf(AiProviderKind.Fake));
        result.Add(StatusOf(AiProviderKind.Sparky));
        result.Add(StatusOf(AiProviderKind.OpenRouter));
        return result;
    }

    private AiProviderStatus StatusOf(AiProviderKind kind)
    {
        var available = providers.IsAvailable(kind);
        var snapshot = kind == AiProviderKind.OpenRouter ? providers.OpenRouterCatalog?.Current : null;
        if (!AiProviderSettings.IsConfigurable(kind))
            return new AiProviderStatus(kind, available, available, available, providers.DiscoveryError(kind), null, false);

        // Enabled = switched on (deployment or admin panel); Configured = URL and key are known; Available = both. A switched-on
        // provider without a key is "not_configured": its calls fail explicitly and nothing falls back (ADR-34).
        var effective = providers.Settings.Get(kind);
        var enabled = effective.Applicable && effective.Enabled;
        var reason = !effective.Applicable ? "not_configured" : !effective.Enabled ? "disabled"
            : !effective.Configured ? "not_configured" : snapshot?.ErrorCode ?? providers.DiscoveryError(kind);
        return new AiProviderStatus(kind, enabled, effective.Configured, available, reason, snapshot?.FetchedAt, snapshot?.Stale ?? false);
    }

    /// <summary>
    /// Models an administrator may select. Providers are discovered independently: with no provider filter an outage of one
    /// provider only omits its models (see <see cref="GetProviders"/>); with a filter it is reported as 503.
    /// </summary>
    public async Task<IReadOnlyList<AiModelEntry>> DiscoverAsync(AiProviderKind? provider, CancellationToken cancellationToken)
    {
        if (provider is { } requested && !providers.IsAvailable(requested)) throw new AiConfigurationException(409, "provider_unavailable");
        AiProviderKind[] kinds = provider is { } one ? [one] : Enum.GetValues<AiProviderKind>().Where(providers.IsAvailable).ToArray();
        var entries = new List<AiModelEntry>();
        foreach (var kind in kinds)
        {
            try
            {
                entries.AddRange(kind == AiProviderKind.OpenRouter ? await DiscoverOpenRouterAsync(cancellationToken)
                    : await DiscoverLocalAsync(kind, cancellationToken));
                providers.RecordDiscovery(kind, null);
            }
            catch (AiConfigurationException exception)
            {
                providers.RecordDiscovery(kind, exception.Code);
                if (provider is not null) throw;
            }
        }
        return entries;
    }

    /// <summary>Manual catalog refresh: rate-limited, and a failed refresh keeps the stale cache.</summary>
    public async Task<AiCatalogRefreshOutcome> RefreshCatalogAsync(AiProviderKind provider, CancellationToken cancellationToken)
    {
        if (provider != AiProviderKind.OpenRouter) throw new AiConfigurationException(400, "refresh_not_supported");
        if (!providers.IsAvailable(provider) || providers.OpenRouterCatalog is not { } catalog)
            throw new AiConfigurationException(409, "provider_unavailable");
        var result = await catalog.RefreshAsync(cancellationToken);
        return new AiCatalogRefreshOutcome(StatusOf(provider), result.Throttled, (int)Math.Ceiling(result.RetryAfter.TotalSeconds));
    }

    public Task<AiConfigurationView> SaveAsync(AiSpecialist specialist, AiProviderKind? requestedProvider, string model,
        long expectedVersion, Guid actorId, string? securityStamp, CancellationToken cancellationToken)
        => SaveAsync(specialist, requestedProvider, model, null, null, expectedVersion, actorId, securityStamp, cancellationToken);

    /// <param name="reasoning">Requested reasoning setting; null = explicit Off (the default of a new selection).</param>
    /// <param name="maxOutputTokens">Requested generation budget (reasoning + visible output); null = the contract's default.</param>
    public async Task<AiConfigurationView> SaveAsync(AiSpecialist specialist, AiProviderKind? requestedProvider, string model,
        AiReasoningSetting? reasoning, int? maxOutputTokens, long expectedVersion, Guid actorId, string? securityStamp,
        CancellationToken cancellationToken)
    {
        // A legacy request names no provider: it means the deployment's local provider (Fake or Sparky alias), never the cloud.
        var provider = requestedProvider ?? providers.DefaultKind;
        if (!providers.IsAvailable(provider)) throw new AiConfigurationException(409, "provider_unavailable");
        var pin = provider == AiProviderKind.OpenRouter
            ? await OpenRouterPinAsync(specialist, model, reasoning, maxOutputTokens, cancellationToken)
            : await LocalPinAsync(provider, specialist, model, reasoning, maxOutputTokens, cancellationToken);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({ConfigurationLock})", cancellationToken);
        if (!await AiAdminGuard.IsAuthorizedAsync(db, actorId, securityStamp, cancellationToken))
            throw new AiConfigurationException(403, "forbidden");

        var current = await CurrentAsync(cancellationToken);
        var currentVersion = current?.Version ?? 0;
        if (currentVersion != expectedVersion) throw new AiConfigurationException(412, "configuration_version_mismatch");
        // The other specialists keep their pins whatever their provider; availability is checked when work is pinned.
        var profiles = (current is null ? DefaultProfiles() : Profiles(current))
            .Where(existing => existing.Specialist != specialist).Append(pin).ToArray();
        var revision = new AiConfigurationRevision
        {
            Id = Guid.NewGuid(), Version = currentVersion + 1, ActorId = actorId,
            ProfilesJson = JsonSerializer.Serialize(profiles, StorageJson), CreatedAt = clock.GetUtcNow()
        };
        db.Set<AiConfigurationRevision>().Add(revision);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ToView(revision.Version, profiles);
    }

    private async Task<AiModelPin> LocalPinAsync(AiProviderKind provider, AiSpecialist specialist, string modelAlias,
        AiReasoningSetting? reasoning, int? maxOutputTokens, CancellationToken cancellationToken)
    {
        if (!providers.Models.Any(model => model.Alias == modelAlias && model.Supports(specialist)))
            throw new AiConfigurationException(422, "model_incompatible");
        // Local providers keep the deployment's reasoning behaviour (Sparky DisableThinking): only Off is accepted and nothing is pinned.
        AiReasoningPolicy.ResolveForSave(provider, specialist, reasoning, maxOutputTokens, null);
        var model = (await AvailableAsync(cancellationToken)).SingleOrDefault(model => model.Alias == modelAlias);
        if (model is null) throw new AiConfigurationException(409, "model_unavailable");
        // No budget is pinned for a local provider: it always follows the contract's default.
        return model.Pin(specialist, provider);
    }

    /// <summary>
    /// Pin for the manual reachability probe: the same selection checks as saving, with reasoning Off where the model allows it (the
    /// probe's small budget must not be spent thinking) and the model's own default where reasoning is mandatory.
    /// </summary>
    internal async Task<AiModelPin> OpenRouterPinAsync(AiSpecialist specialist, string slug, CancellationToken cancellationToken)
    {
        var entry = await OpenRouterEntryAsync(specialist, slug, cancellationToken);
        var off = entry.Reasoning is not { Mandatory: true };
        return new AiModelPin(specialist, AiProviderKind.OpenRouter, entry.Id, entry.Id, entry.Supports("structured_outputs"),
            AiContracts.VersionFor(specialist, AiProviderKind.OpenRouter),
            new AiReasoningSetting(off ? AiReasoningMode.Off : AiReasoningMode.ModelDefault));
    }

    /// <summary>Pin of a selection to save: reasoning and budget validated against the catalog capabilities of the model.</summary>
    internal async Task<AiModelPin> OpenRouterPinAsync(AiSpecialist specialist, string slug, AiReasoningSetting? reasoning,
        int? maxOutputTokens, CancellationToken cancellationToken)
    {
        var entry = await OpenRouterEntryAsync(specialist, slug, cancellationToken);
        var (setting, budget) = AiReasoningPolicy.ResolveForSave(AiProviderKind.OpenRouter, specialist, reasoning, maxOutputTokens, entry);
        // On OpenRouter the transcriber uses the JSON contract receipt-layout-json-v1 (OR07), so it can use structured output too.
        return new AiModelPin(specialist, AiProviderKind.OpenRouter, entry.Id, entry.Id, entry.Supports("structured_outputs"),
            AiContracts.VersionFor(specialist, AiProviderKind.OpenRouter), setting, budget);
    }

    private async Task<OpenRouterModel> OpenRouterEntryAsync(AiSpecialist specialist, string slug, CancellationToken cancellationToken)
    {
        if (!OpenRouterCatalog.IsValidSlug(slug)) throw new AiConfigurationException(422, "model_incompatible");
        var snapshot = await CatalogAsync(cancellationToken);
        // New selections need a verified-fresh catalog; the active configuration is untouched while it is stale.
        if (snapshot.Stale) throw new AiConfigurationException(409, "catalog_stale");
        var entry = snapshot.Models.FirstOrDefault(model => string.Equals(model.Id, slug, StringComparison.Ordinal));
        if (entry is null) throw new AiConfigurationException(409, "model_unavailable");
        if (OpenRouterCompatibility.Evaluate(entry, specialist, clock.GetUtcNow()).Status == AiCompatibilityStatus.Incompatible)
            throw new AiConfigurationException(422, "model_incompatible");
        return entry;
    }

    private async Task<IEnumerable<AiModelEntry>> DiscoverLocalAsync(AiProviderKind kind, CancellationToken cancellationToken)
    {
        var available = await AvailableAsync(cancellationToken);
        return available.Select(model => new AiModelEntry(model.Alias, kind, null,
            model.Specialists.Where(model.Supports).ToArray(), model.VisionVerified, model.StructuredOutput, [], [], null, null, null,
            Enum.GetValues<AiSpecialist>().Select(specialist => !model.Specialists.Contains(specialist)
                ? new AiSpecialistCompatibility(specialist, AiCompatibilityStatus.Incompatible, "not_allowlisted")
                : !model.Supports(specialist)
                    ? new AiSpecialistCompatibility(specialist, AiCompatibilityStatus.Incompatible, "vision_not_verified")
                    : new AiSpecialistCompatibility(specialist, AiCompatibilityStatus.Verified, null)).ToArray()));
    }

    private async Task<IEnumerable<AiModelEntry>> DiscoverOpenRouterAsync(CancellationToken cancellationToken)
    {
        var snapshot = await CatalogAsync(cancellationToken);
        var now = clock.GetUtcNow();
        // The advisory follows the policy in force (ADR-35); the permissive mode makes the ZDR list irrelevant, so it is not even fetched.
        var mode = providers.Settings.Get(AiProviderKind.OpenRouter).DataMode;
        var zdr = mode == AiDataMode.Permissive ? null : await ZdrAsync(cancellationToken);
        return snapshot.Models.Select(model =>
        {
            var compatibility = Enum.GetValues<AiSpecialist>()
                .Select(specialist => OpenRouterCompatibility.Evaluate(model, specialist, now)).ToArray();
            return new AiModelEntry(model.Id, AiProviderKind.OpenRouter, model.Name,
                compatibility.Where(row => row.Status != AiCompatibilityStatus.Incompatible).Select(row => row.Specialist).ToArray(),
                false, model.Supports("structured_outputs"), model.InputModalities, model.OutputModalities, model.ContextLength,
                model.MaxCompletionTokens, new AiModelPricing(PerMillion(model.Pricing.Prompt), PerMillion(model.Pricing.Completion),
                    PerMillion(model.Pricing.InputCacheRead), model.Pricing.Image, model.Pricing.Request), compatibility,
                OpenRouterDataPolicy.Evaluate(model, zdr, mode), AiReasoningPolicy.CapabilityOf(model));
        });
    }

    /// <summary>Advisory ZDR list for the listing: bounded wait, any failure or timeout = unknown, never an error of the listing.</summary>
    private async Task<IReadOnlyList<OpenRouterZdrEndpoint>?> ZdrAsync(CancellationToken cancellationToken)
    {
        if (providers.OpenRouterCatalog is not { } catalog) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try { return await catalog.GetZdrEndpointsAsync(timeout.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return null; }
    }

    private static decimal? PerMillion(decimal? perToken) => perToken is { } value ? value * 1_000_000m : null;

    private async Task<OpenRouterCatalogSnapshot> CatalogAsync(CancellationToken cancellationToken)
    {
        var catalog = providers.OpenRouterCatalog ?? throw new AiConfigurationException(409, "provider_unavailable");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try { return await catalog.GetAsync(timeout.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new AiConfigurationException(503, "model_discovery_unavailable"); }
        catch (OpenRouterCatalogException)
        { throw new AiConfigurationException(503, "model_discovery_unavailable"); }
    }

    private async Task<AiModelDefinition[]> AvailableAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try { return await providers.DiscoverAvailableAsync(timeout.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new AiConfigurationException(503, "model_discovery_unavailable"); }
        catch (Exception exception) when (exception is ClientResultException or HttpRequestException or IOException or JsonException)
        { throw new AiConfigurationException(503, "model_discovery_unavailable"); }
    }

    private Task<AiConfigurationRevision?> CurrentAsync(CancellationToken cancellationToken)
        => db.Set<AiConfigurationRevision>().AsNoTracking().OrderByDescending(row => row.Version).FirstOrDefaultAsync(cancellationToken);

    private AiModelPin[] DefaultProfiles()
        => providers.DefaultKind == AiProviderKind.Fake ? AiDeployment.BuiltInFakeProfiles() : [];

    private static AiModelPin[] Profiles(AiConfigurationRevision row)
        => JsonSerializer.Deserialize<AiModelPin[]>(row.ProfilesJson, StorageJson)
           ?? throw new InvalidOperationException("Invalid stored AI configuration.");

    private static AiConfigurationView ToView(long version, AiModelPin[] profiles) => new(version,
        Enum.GetValues<AiSpecialist>().Select(specialist =>
        {
            var profile = profiles.SingleOrDefault(item => item.Specialist == specialist);
            return profile is null ? new AiSelection(specialist, null, null, null)
                : new AiSelection(specialist, profile.Model, profile.Provider, profile.Version, profile.Reasoning, profile.MaxOutputTokens,
                    AiReasoningPolicy.Code(profile.Provider, profile.Reasoning),
                    profile.MaxOutputTokens ?? AiContracts.DefaultMaxOutputTokens(specialist, profile.Provider));
        }).ToArray());
}
