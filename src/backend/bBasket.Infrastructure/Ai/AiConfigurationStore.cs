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

public sealed record AiSelection(AiSpecialist Specialist, string? Model, AiProviderKind? Provider, string? ContractVersion);
public sealed record AiConfigurationView(long Version, IReadOnlyList<AiSelection> Selections);
public sealed class AiConfigurationException(int status, string code) : Exception
{
    public int Status => status;
    public string Code => code;
}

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

    // Receipt extraction needs both its specialists on the active provider.
    public Task<string> PinCurrentAsync(CancellationToken cancellationToken)
        => PinCurrentAsync([AiSpecialist.ReceiptTranscriber, AiSpecialist.ReceiptExtractor], cancellationToken);

    /// <summary>Pins the current configuration snapshot for work that needs exactly these specialists on the active provider.</summary>
    public async Task<string> PinCurrentAsync(IReadOnlyCollection<AiSpecialist> required, CancellationToken cancellationToken)
    {
        var current = await CurrentAsync(cancellationToken);
        if (current is null) return providers.Kind == AiProviderKind.Fake ? FakeDefaultPin : UnconfiguredPin;
        var profiles = Profiles(current);
        var ready = required.All(specialist =>
            profiles.SingleOrDefault(row => row.Specialist == specialist)?.Provider == providers.Kind);
        return ready ? $"ai-{current.Id:N}" : UnconfiguredPin;
    }

    public async Task<AiModelPin?> ResolvePinAsync(string snapshot, AiSpecialist specialist, CancellationToken cancellationToken)
    {
        if (snapshot == FakeDefaultPin)
        {
            return AiDeployment.BuiltInFakeProfiles().Single(row => row.Specialist == specialist);
        }

        if (!snapshot.StartsWith("ai-", StringComparison.Ordinal) || !Guid.TryParseExact(snapshot.AsSpan(3), "N", out var id))
            return null;
        var revision = await db.Set<AiConfigurationRevision>().AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, cancellationToken);
        // A revision stores the model choice; the contract version is code. A revision saved before a contract bump
        // (v3 to v4) would otherwise fail every call as invalid input until an administrator saved it again.
        return revision is null ? null : Profiles(revision).SingleOrDefault(row => row.Specialist == specialist) is { } pin
            ? pin with { Version = AiContracts.VersionFor(specialist) } : null;
    }

    public async Task<AiConfigurationView> GetAsync(CancellationToken cancellationToken)
    {
        var current = await CurrentAsync(cancellationToken);
        return ToView(current?.Version ?? 0, current is null ? DefaultProfiles() : Profiles(current));
    }

    public async Task<IReadOnlyList<AiModelOption>> DiscoverAsync(CancellationToken cancellationToken)
    {
        var available = await AvailableAsync(cancellationToken);
        return available.Select(model => new AiModelOption(model.Alias, providers.Kind,
            model.Specialists.Where(model.Supports).ToArray(), model.VisionVerified, model.StructuredOutput)).ToArray();
    }

    public async Task<AiConfigurationView> SaveAsync(AiSpecialist specialist, string modelAlias, long expectedVersion,
        Guid actorId, string? securityStamp, CancellationToken cancellationToken)
    {
        if (!providers.Models.Any(model => model.Alias == modelAlias && model.Supports(specialist)))
            throw new AiConfigurationException(422, "model_incompatible");
        var model = (await AvailableAsync(cancellationToken)).SingleOrDefault(model => model.Alias == modelAlias);
        if (model is null) throw new AiConfigurationException(409, "model_unavailable");

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({ConfigurationLock})", cancellationToken);
        var authorized = await db.Database.SqlQuery<bool>($"""
            SELECT true AS "Value" FROM personal.account_grants AS g
            JOIN personal.asp_net_users AS u ON u.id = g.user_id
            WHERE g.user_id = {actorId} AND u.security_stamp = {securityStamp}
            AND g.capability = 'AiConfigurationAdmin' AND u.is_active AND g.is_active
            FOR SHARE OF g, u
            """).SingleOrDefaultAsync(cancellationToken);
        if (!authorized) throw new AiConfigurationException(403, "forbidden");

        var current = await CurrentAsync(cancellationToken);
        var currentVersion = current?.Version ?? 0;
        if (currentVersion != expectedVersion) throw new AiConfigurationException(412, "configuration_version_mismatch");
        var profiles = (current is null ? DefaultProfiles() : Profiles(current))
            .Where(pin => pin.Specialist != specialist && pin.Provider == providers.Kind)
            .Append(model.Pin(specialist, providers.Kind)).ToArray();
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
        => providers.Kind == AiProviderKind.Fake ? AiDeployment.BuiltInFakeProfiles() : [];

    private static AiModelPin[] Profiles(AiConfigurationRevision row)
        => JsonSerializer.Deserialize<AiModelPin[]>(row.ProfilesJson, StorageJson)
           ?? throw new InvalidOperationException("Invalid stored AI configuration.");

    private static AiConfigurationView ToView(long version, AiModelPin[] profiles) => new(version,
        Enum.GetValues<AiSpecialist>().Select(specialist =>
        {
            var profile = profiles.SingleOrDefault(item => item.Specialist == specialist);
            return new AiSelection(specialist, profile?.Model, profile?.Provider, profile?.Version);
        }).ToArray());
}
