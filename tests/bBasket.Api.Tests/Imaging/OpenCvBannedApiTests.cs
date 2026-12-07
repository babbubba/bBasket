using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using bBasket.Infrastructure.Imaging;
using Xunit;

namespace bBasket.Api.Tests.Imaging;

/// <summary>
/// G4c (review L3, ADR-37 §2): OpenCV never decodes, encodes or reads/writes files or streams. The runtime ships the codecs, so
/// the rule is enforced here on the compiled IL of our assemblies: no reference to an imgcodecs/videoio/persistence member.
/// </summary>
public sealed class OpenCvBannedApiTests
{
    private static readonly Dictionary<string, string[]> BannedMembers = new(StringComparer.Ordinal)
    {
        ["OpenCvSharp.Cv2"] = ["ImRead", "ImReadMulti", "ImDecode", "ImWrite", "ImWriteMulti", "ImEncode", "HaveImageReader",
            "HaveImageWriter"],
        ["OpenCvSharp.Mat"] = ["FromImageData", "ImDecode", "ImEncode", "ToBytes", "ToMemoryStream", "FromStream", "WriteToStream"]
    };

    private static readonly string[] BannedTypes =
    [
        "OpenCvSharp.VideoCapture", "OpenCvSharp.VideoWriter", "OpenCvSharp.FileStorage", "OpenCvSharp.FileNode",
        "OpenCvSharp.ImageEncodingParam", "OpenCvSharp.ImreadModes"
    ];

    [Fact]
    public void Our_assemblies_reference_no_OpenCV_codec_or_file_API()
    {
        var assemblies = new[] { typeof(ReceiptPageNormalizer).Assembly, typeof(bBasket.Api.Security.RequestActor).Assembly };
        var used = new List<string>();
        foreach (var assembly in assemblies)
        {
            using var stream = File.OpenRead(assembly.Location);
            using var pe = new PEReader(stream);
            var reader = pe.GetMetadataReader();
            foreach (var handle in reader.TypeReferences)
            {
                var type = Name(reader, handle);
                if (type.StartsWith("OpenCvSharp.", StringComparison.Ordinal)) used.Add(type);
            }
            foreach (var handle in reader.MemberReferences)
            {
                var member = reader.GetMemberReference(handle);
                if (member.Parent.Kind != HandleKind.TypeReference) continue;
                var type = Name(reader, (TypeReferenceHandle)member.Parent);
                if (type.StartsWith("OpenCvSharp.", StringComparison.Ordinal)) used.Add($"{type}.{reader.GetString(member.Name)}");
            }
        }
        // Not vacuous: the analyzer's own OpenCV calls are seen.
        Assert.Contains("OpenCvSharp.Cv2.WarpPerspective", used);
        Assert.DoesNotContain(used, name => BannedTypes.Contains(name) || BannedTypes.Any(type => name.StartsWith(type + ".", StringComparison.Ordinal)));
        Assert.DoesNotContain(used, name => BannedMembers.Any(item => item.Value.Any(member =>
            string.Equals(name, $"{item.Key}.{member}", StringComparison.Ordinal))));
    }

    private static string Name(MetadataReader reader, TypeReferenceHandle handle)
    {
        var type = reader.GetTypeReference(handle);
        var name = reader.GetString(type.Name);
        if (type.ResolutionScope.Kind == HandleKind.TypeReference)
            return $"{Name(reader, (TypeReferenceHandle)type.ResolutionScope)}+{name}";
        var space = reader.GetString(type.Namespace);
        return space.Length == 0 ? name : $"{space}.{name}";
    }
}
