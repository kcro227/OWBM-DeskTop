using System.Text.Json;
using System.Text.Json.Serialization;

namespace Owbm.Protocol;

public static class ProtocolConstants
{
    public const string ProtocolVersion = "1.1.0";
    public const int ExpectedMajorVersion = 1;
    public const int DefaultPort = 27410;

    public static bool IsServerProtocolCompatible(string serverVersion)
    {
        if (string.IsNullOrWhiteSpace(serverVersion))
            return false;
        var parts = serverVersion.Split('.');
        return parts.Length >= 1 && int.TryParse(parts[0], out var major) && major == ExpectedMajorVersion;
    }
}

public static class OwbmJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters =
        {
            new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower)
        }
    };
}
