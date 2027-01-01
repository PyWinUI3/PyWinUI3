using System.Text.Encodings.Web;
using System.Text.Json;

namespace UniieWinUI3.Host.Protocol;

public static class Wire
{
    public const int Version = 1;

    public const string HostId = "UniieWinUI3.Host/1.0.6";

    public const int MaxLineBytes = 8 * 1024 * 1024;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        // 不把中文转义成 \uXXXX：既省带宽，也让抓到的管道日志肉眼可读
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };
}

public sealed class ProtocolException : Exception
{
    public string Code { get; }

    public string? NodeId { get; }

    public ProtocolException(string code, string message, string? nodeId = null, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
        NodeId = nodeId;
    }

    public bool IsFatal => Code is "version-mismatch";
}
