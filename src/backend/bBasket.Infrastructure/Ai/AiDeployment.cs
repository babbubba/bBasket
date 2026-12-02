using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace bBasket.Infrastructure.Ai;

public sealed record AiModelOption(string Model, AiProviderKind Provider, IReadOnlyList<AiSpecialist> Specialists, bool VisionVerified,
    bool StructuredOutput);

internal sealed record AiModelDefinition(string Alias, string ServerModel, AiSpecialist[] Specialists,
    bool VisionVerified, bool StructuredOutput)
{
    public bool Supports(AiSpecialist specialist) => Specialists.Contains(specialist) &&
        (!AiContracts.RequiresVision(specialist) || VisionVerified);

    public AiModelPin Pin(AiSpecialist specialist, AiProviderKind kind)
        => new(specialist, kind, Alias, ServerModel, StructuredOutput, AiContracts.VersionFor(specialist));
}

internal sealed class AiDeployment
{
    private static readonly AiModelDefinition[] FakeModels =
    [
        new("fake-v1", "fake-v1", Enum.GetValues<AiSpecialist>(), true, true),
        new("fake-text-v1", "fake-text-v1", [AiSpecialist.ProductResolver, AiSpecialist.MerchandiseClassifier], false, true)
    ];

    public AiDeployment(IConfiguration configuration)
    {
        var section = configuration.GetSection("Ai");
        var mode = section["Mode"] ?? "Fake";
        DefaultKind = mode switch
        {
            "Fake" => AiProviderKind.Fake,
            "Sparky" => AiProviderKind.Sparky,
            "OpenRouter" => AiProviderKind.OpenRouter,
            _ => throw new InvalidOperationException("Ai:Mode must select Fake, Sparky or OpenRouter.")
        };

        // OpenRouter is independent of the local provider: Mode=OpenRouter is a cloud-only install and implies Enabled. A missing key
        // is not a startup error (ADR-34): the provider is then "not configured" until a key arrives from the deployment or the
        // admin panel. A key that is present but malformed is still a configuration error.
        OpenRouterEnabled = DefaultKind == AiProviderKind.OpenRouter || section.GetValue<bool>("OpenRouter:Enabled");
        OpenRouterAllowedHosts = ParseHosts(section, "OpenRouter:AllowedHosts");
        var configuredKey = section["OpenRouter:ApiKey"]?.Trim();
        if (!string.IsNullOrEmpty(configuredKey))
        {
            if (configuredKey.Length > 512 || configuredKey.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
            {
                throw new InvalidOperationException("OpenRouter requires a valid private API key.");
            }
            OpenRouterKey = configuredKey;
        }

        if (DefaultKind == AiProviderKind.OpenRouter)
        {
            Models = [];
            return;
        }
        if (DefaultKind == AiProviderKind.Fake)
        {
            Models = FakeModels;
            return;
        }

        // Sparky: URL and key may also arrive from the admin panel (ADR-34), so absent values leave the provider unconfigured;
        // values that are present must still be well-formed.
        var baseUrl = section["Sparky:BaseUrl"];
        if (!string.IsNullOrWhiteSpace(baseUrl))
        {
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var endpoint) ||
                (endpoint.Scheme != Uri.UriSchemeHttps &&
                 !(endpoint.Scheme == Uri.UriSchemeHttp && section.GetValue<bool>("Sparky:AllowPrivateHttp"))) ||
                endpoint.UserInfo.Length > 0 || endpoint.Query.Length > 0 || endpoint.Fragment.Length > 0 ||
                !endpoint.AbsolutePath.TrimEnd('/').EndsWith("/v1", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Sparky requires a private OpenAI-compatible /v1 endpoint.");
            }
            Endpoint = new Uri(endpoint.AbsoluteUri.TrimEnd('/'));
        }
        DisableThinking = section.GetValue<bool>("Sparky:DisableThinking");
        SparkyKey = string.IsNullOrWhiteSpace(section["Sparky:ApiKey"]) ? null : section["Sparky:ApiKey"];
        SparkyAllowedHosts = ParseHosts(section, "Sparky:AllowedHosts");
        SparkyAllowPrivateHttp = section.GetValue<bool>("Sparky:AllowPrivateHttp");

        Models = section.GetSection("Sparky:Models").GetChildren().Select(ParseModel).ToArray();
        if (Models.Count == 0 || Models.Select(model => model.Alias).Distinct(StringComparer.Ordinal).Count() != Models.Count)
        {
            throw new InvalidOperationException("Sparky requires a nonempty, unique model allowlist.");
        }
    }

    /// <summary>
    /// The provider of the legacy built-in profiles and of legacy selections that name no provider. Never used for routing:
    /// requests are dispatched by the provider of their pin.
    /// </summary>
    public AiProviderKind DefaultKind { get; }
    /// <summary>Sparky endpoint from the deployment configuration; null when not configured there (it may come from the admin panel).</summary>
    public Uri? Endpoint { get; }
    /// <summary>Sparky key from the deployment configuration (null when absent).</summary>
    public string? SparkyKey { get; }
    /// <summary>
    /// Hosts an admin-panel Sparky URL may use (Ai:Sparky:AllowedHosts). Empty = any host that resolves to a private address, which is
    /// what the connect-time check enforces anyway. The deployment's own endpoint is never restricted by it.
    /// </summary>
    public IReadOnlyList<string> SparkyAllowedHosts { get; } = [];

    /// <summary>Plain http for Sparky URLs (Ai:Sparky:AllowPrivateHttp); applies to the deployment URL and to panel URLs alike.</summary>
    public bool SparkyAllowPrivateHttp { get; }
    /// <summary>
    /// Extra hosts an admin-panel OpenRouter URL may use besides openrouter.ai (Ai:OpenRouter:AllowedHosts): trusted
    /// destinations decided by the deployment, not editable from the panel.
    /// </summary>
    public IReadOnlyList<string> OpenRouterAllowedHosts { get; private set; } = [];
    public bool DisableThinking { get; }
    /// <summary>OpenRouter enabled by the deployment configuration (the admin panel may override it, see <see cref="AiProviderSettings"/>).</summary>
    public bool OpenRouterEnabled { get; }
    /// <summary>OpenRouter key of the deployment configuration (null when absent).</summary>
    public string? OpenRouterKey { get; }
    /// <summary>Credential handed to the OpenAI SDK when Sparky has no key; the transport removes the Authorization header again.</summary>
    internal const string SparkyNoAuthPlaceholder = "configured-private-no-auth";
    /// <summary>Server allowlist of the local provider (Fake or Sparky). Empty in a cloud-only install.</summary>
    public IReadOnlyList<AiModelDefinition> Models { get; }

    /// <summary>The local provider that owns <see cref="Models"/>; null in a cloud-only install.</summary>
    public AiProviderKind? LocalKind => DefaultKind is AiProviderKind.Fake or AiProviderKind.Sparky ? DefaultKind : null;

    /// <summary>Availability by the deployment configuration alone. The runtime view, which includes admin-panel overrides, is <see cref="AiProviderSettings"/>.</summary>
    public bool IsAvailable(AiProviderKind kind) => kind switch
    {
        AiProviderKind.Fake => DefaultKind == AiProviderKind.Fake,
        AiProviderKind.Sparky => Endpoint is not null,
        AiProviderKind.OpenRouter => OpenRouterEnabled && OpenRouterKey is not null,
        _ => false
    };

    public static AiModelPin[] BuiltInFakeProfiles()
        => Enum.GetValues<AiSpecialist>().Select(specialist => FakeModels[0].Pin(specialist, AiProviderKind.Fake)).ToArray();

    /// <summary>Host names from indexed entries (Ai__X__AllowedHosts__0) or one comma-separated value; lowercase, validated.</summary>
    private static IReadOnlyList<string> ParseHosts(IConfigurationSection section, string path)
    {
        var node = section.GetSection(path);
        var values = node.GetChildren().Select(child => child.Value).Append(node.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .SelectMany(value => value!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(value => value.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToArray();
        if (values.Any(value => Uri.CheckHostName(value) == UriHostNameType.Unknown || value.Contains('/', StringComparison.Ordinal)))
            throw new InvalidOperationException($"Ai:{path} must list plain host names.");
        return values;
    }

    private static AiModelDefinition ParseModel(IConfigurationSection section)
    {
        var alias = section["Alias"];
        var model = section["Id"];
        var specialists = section.GetSection("Specialists").Get<string[]>() ?? [];
        if (alias is null || !Regex.IsMatch(alias, "^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$", RegexOptions.CultureInvariant) ||
            string.IsNullOrWhiteSpace(model) || model.Length > 256 || specialists.Length == 0 ||
            specialists.Any(name => !Enum.GetNames<AiSpecialist>().Contains(name, StringComparer.Ordinal)))
        {
            throw new InvalidOperationException("Sparky model allowlist contains an invalid entry.");
        }
        return new AiModelDefinition(alias, model, specialists.Select(Enum.Parse<AiSpecialist>).Distinct().ToArray(),
            section.GetValue<bool>("VisionVerified"), section.GetValue("StructuredOutput", true));
    }

    public static ValueTask<Stream> ConnectPrivateAsync(SocketsHttpConnectionContext context, CancellationToken token)
        => ConnectAsync(context, IsPrivate, "The configured AI endpoint is not reachable on a private address.", token);

    /// <summary>
    /// Connect callback of the Sparky transports: private addresses only, and loopback only for the host of the deployment's own
    /// endpoint (<paramref name="loopbackHost"/>), so a URL typed in the panel can never reach services on the API host itself.
    /// </summary>
    public static Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> PrivateConnector(string? loopbackHost)
        => (context, token) => ConnectAsync(context,
            address => IsPrivate(address) && (!IsLoopbackAddress(address) ||
                                              loopbackHost is not null &&
                                              string.Equals(context.DnsEndPoint.Host.TrimEnd('.'), loopbackHost, StringComparison.OrdinalIgnoreCase)),
            "The configured AI endpoint is not reachable on a private address.", token);

    private static bool IsLoopbackAddress(IPAddress address) => IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);

    /// <summary>
    /// Connect callback of the OpenRouter transports (ADR-34): the admin-chosen URL may only resolve to public addresses, so the
    /// key and the request can never be steered to the loopback, the LAN or a cloud metadata endpoint.
    /// </summary>
    public static ValueTask<Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken token)
        => ConnectAsync(context, IsPublic, "The configured AI endpoint does not resolve to a public address.", token);

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, Func<IPAddress, bool> allowed,
        string refusal, CancellationToken token)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, token);
        foreach (var address in addresses.Where(allowed))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) { socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new HttpRequestException(refusal);
    }

    private static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        var bytes = address.GetAddressBytes();
        if (bytes.Length == 16) return (bytes[0] & 0xfe) == 0xfc;
        return bytes[0] is 10 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 ||
            bytes[0] == 192 && bytes[1] == 168 || bytes[0] == 100 && bytes[1] is >= 64 and <= 127;
    }

    /// <summary>
    /// IPv6 prefixes that embed or tunnel an IPv4 address (an address that looks public could reach a private or metadata target) or are
    /// not globally routable: ::/96, 64:ff9b::/96, 64:ff9b:1::/48 (NAT64), 2002::/16 (6to4), 2001::/32 (Teredo), 2001:db8::/32, 100::/64.
    /// </summary>
    private static bool IsTransitionOrReserved(byte[] b)
    {
        bool Zero(int from, int to) { for (var i = from; i < to; i++) if (b[i] != 0) return false; return true; }
        if (Zero(0, 12)) return true;
        if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b && (Zero(4, 12) || b[4] == 0x00 && b[5] == 0x01)) return true;
        if (b[0] == 0x20 && b[1] == 0x02) return true;
        if (b[0] == 0x20 && b[1] == 0x01 && (b[2] == 0x00 && b[3] == 0x00 || b[2] == 0x0d && b[3] == 0xb8)) return true;
        return b[0] == 0x01 && b[1] == 0x00 && Zero(2, 8);
    }

    /// <summary>Globally routable unicast only: no loopback, private, CGNAT, link-local, unspecified, multicast or reserved ranges.</summary>
    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || IsPrivate(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ||
            address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast) return false;
        var bytes = address.GetAddressBytes();
        if (bytes.Length == 16) return !IsTransitionOrReserved(bytes);
        return !(bytes[0] == 0 || bytes[0] == 169 && bytes[1] == 254 || bytes[0] >= 224 ||
                 bytes[0] == 192 && bytes[1] == 0 && bytes[2] == 0 || bytes[0] == 198 && bytes[1] is 18 or 19);
    }
}
