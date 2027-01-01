using Microsoft.Win32;
using Microsoft.UI.Xaml.Controls;

namespace UniieWinUI3.Host.Rendering;

internal static class WebView2Runtime
{
    internal const string ForceFallbackEnv = "UNIIEWINUI3_WEBVIEW2_FALLBACK";

    // Evergreen Runtime 的 EdgeUpdate 客户端 GUID
    private const string ClientSubKey =
        @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";

    private static readonly Lazy<bool> Available = new(Detect);

    public static bool IsAvailable => Available.Value;

    public static async Task EnsureCore(WebView2 web)
    {
        if (web.CoreWebView2 is not null)
        {
            return;
        }

        await web.EnsureCoreWebView2Async();
    }

    public static bool ForceFallback =>
        string.Equals(Environment.GetEnvironmentVariable(ForceFallbackEnv), "1", StringComparison.Ordinal);

    private static bool Detect()
    {
        if (ForceFallback)
        {
            HostLog.Write("[webview2] fallback forced by " + ForceFallbackEnv);
            return false;
        }

        if (HasEvergreenRegistration())
        {
            HostLog.Write("[webview2] runtime found (EdgeUpdate registration)");
            return true;
        }

        if (HasRuntimeDirectory())
        {
            HostLog.Write("[webview2] runtime found (application directory)");
            return true;
        }

        HostLog.Write("[webview2] runtime NOT found, fallback view will be used");
        return false;
    }

    private static bool HasEvergreenRegistration()
    {
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(hive, view);
                    using var key = root.OpenSubKey(ClientSubKey);
                    if (key?.GetValue("pv") is string version
                        && !string.IsNullOrWhiteSpace(version)
                        && version != "0.0.0.0")
                    {
                        return true;
                    }
                }
                catch
                {
                    // 某个视图不存在或没权限，继续试下一个
                }
            }
        }

        return false;
    }

    private static bool HasRuntimeDirectory()
    {
        var candidates = new List<string>();
        var programFilesX86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)");
        var localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (!string.IsNullOrEmpty(programFilesX86))
        {
            candidates.Add(programFilesX86);
        }

        if (!string.IsNullOrEmpty(localAppData))
        {
            candidates.Add(localAppData);
        }

        foreach (var rootPath in candidates)
        {
            try
            {
                var appDir = Path.Combine(rootPath, "Microsoft", "EdgeWebView", "Application");
                if (!Directory.Exists(appDir))
                {
                    continue;
                }

                foreach (var versionDir in Directory.EnumerateDirectories(appDir))
                {
                    if (File.Exists(Path.Combine(versionDir, "msedgewebview2.exe")))
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // 目录不可读就当作没有
            }
        }

        return false;
    }
}
