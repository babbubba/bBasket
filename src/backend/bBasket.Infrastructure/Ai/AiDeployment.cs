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

        // OpenRouter is independent of the local provider: Mode=OpenRouter is a cloud-only install and implies Enabled.
        OpenRouterEnabled = DefaultKind == AiProviderKind.OpenRouter || section.GetValue<bool>("OpenRouter:Enabled");
        if (OpenRouterEnabled)
        {
            var key = section["OpenRouter:ApiKey"]?.Trim();
            if (string.IsNullOrEmpty(key) || key.Length > 512 || key.Any(character => char.IsWhiteSpace(character) || char.IsControl(character)))
            {
                throw new InvalidOperationException("OpenRouter requires a valid private API key.");
            }
            OpenRouterKey = key;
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

        if (!Uri.TryCreate(section["Sparky:BaseUrl"], UriKind.Absolute, out var endpoint) ||
            (endpoint.Scheme != Uri.UriSchemeHttps &&
             !(endpoint.Scheme == Uri.UriSchemeHttp && section.GetValue<bool>("Sparky:AllowPrivateHttp"))) ||
            endpoint.UserInfo.Length > 0 || endpoint.Query.Length > 0 || endpoint.Fragment.Length > 0 ||
            !endpoint.AbsolutePath.TrimEnd('/').EndsWith("/v1", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Sparky requires a private OpenAI-compatible /v1 endpoint.");
        }
        Endpoint = new Uri(endpoint.AbsoluteUri.TrimEnd('/'));
        DisableThinking = section.GetValue<bool>("Sparky:DisableThinking");
        Key = section["Sparky:ApiKey"];
        if (string.IsNullOrWhiteSpace(Key))
        {
            if (!section.GetValue<bool>("Sparky:NoAuth")) throw new InvalidOperationException("Sparky requires private credentials.");
            Key = "configured-private-no-auth";
        }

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
    public Uri? Endpoint { get; }
    public string? Key { get; }
    public bool DisableThinking { get; }
    public bool OpenRouterEnabled { get; }
    public string? OpenRouterKey { get; }
    /// <summary>Server allowlist of the local provider (Fake or Sparky). Empty in a cloud-only install.</summary>
    public IReadOnlyList<AiModelDefinition> Models { get; }

    /// <summary>The local provider that owns <see cref="Models"/>; null in a cloud-only install.</summary>
    public AiProviderKind? LocalKind => DefaultKind is AiProviderKind.Fake or AiProviderKind.Sparky ? DefaultKind : null;

    public bool IsAvailable(AiProviderKind kind) => kind switch
    {
        AiProviderKind.Fake => DefaultKind == AiProviderKind.Fake,
        AiProviderKind.Sparky => Endpoint is not null,
        AiProviderKind.OpenRouter => OpenRouterEnabled,
        _ => false
    };

    public static AiModelPin[] BuiltInFakeProfiles()
        => Enum.GetValues<AiSpecialist>().Select(specialist => FakeModels[0].Pin(specialist, AiProviderKind.Fake)).ToArray();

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

    public static async ValueTask<Stream> ConnectPrivateAsync(SocketsHttpConnectionContext context, CancellationToken token)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, token);
        foreach (var address in addresses.Where(IsPrivate))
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
        throw new HttpRequestException("The configured AI endpoint is not reachable on a private address.");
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
}
