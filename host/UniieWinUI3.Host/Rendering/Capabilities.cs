using UniieWinUI3.Host.Protocol;

namespace UniieWinUI3.Host.Rendering;

public static class Capabilities
{
    // Mica 与圆角是 Windows 11 (build 22000) 引入的视觉特性
    private const int Windows11Build = 22000;

    // Acrylic 从 Windows 10 1803 起可用
    private const int AcrylicMinBuild = 17134;

    private static CapabilitiesInfo? _cached;

    public static CapabilitiesInfo Detect()
    {
        if (_cached is not null)
        {
            return _cached;
        }

        var build = Environment.OSVersion.Version.Build;
        var mica = build >= Windows11Build;
        var acrylic = build >= AcrylicMinBuild;
        var rounded = build >= Windows11Build;

        _cached = new CapabilitiesInfo(
            Mica: mica,
            Acrylic: acrylic,
            RoundedCorners: rounded,
            Backdrop: mica ? "mica" : acrylic ? "acrylic" : "none");

        return _cached;
    }

    public static OsInfo DescribeOs()
    {
        var version = Environment.OSVersion.Version;
        return new OsInfo(version.ToString(), version.Build);
    }

    public static string ResolveBackdrop(string? requested)
    {
        var caps = Detect();
        return requested switch
        {
            null or "" or "auto" => caps.Backdrop,
            "mica" => caps.Mica ? "mica" : caps.Backdrop,
            "acrylic" => caps.Acrylic ? "acrylic" : "none",
            "none" => "none",
            _ => caps.Backdrop,
        };
    }
}
