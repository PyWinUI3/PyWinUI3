using System.Globalization;

namespace UniieWinUI3.Host;

internal static partial class L10n
{
    private static readonly string[] LangOrder = ["zh-CN", "zh-HK", "zh-TW", "en-US", "en-GB"];

    public static string Lang { get; private set; } = Detect();

    public static void SetLang(string? raw) => Lang = Normalize(raw);

    public static string Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "zh-CN";
        }
        var tag = raw.Trim().Replace('_', '-').ToLowerInvariant();
        return tag switch
        {
            "zh-hk" or "zh-mo" or "zh-hant-hk" => "zh-HK",
            "zh-tw" or "zh-hant-tw" => "zh-TW",
            _ when tag.StartsWith("zh", StringComparison.Ordinal) => "zh-CN",
            "en-gb" or "en-uk" => "en-GB",
            _ when tag.StartsWith("en", StringComparison.Ordinal) => "en-US",
            _ => "zh-CN",
        };
    }

    private static string Detect()
    {
        var env = Environment.GetEnvironmentVariable("UNIIEWINUI3_LANG");
        if (!string.IsNullOrWhiteSpace(env))
        {
            return Normalize(env);
        }
        try
        {
            return Normalize(CultureInfo.CurrentUICulture.Name);
        }
        catch
        {
            return "zh-CN";
        }
    }

    public static string Get(string zhCN)
    {
        if (!Catalog.TryGetValue(zhCN, out var entry))
        {
            return zhCN;
        }
        if (entry.TryGetValue(Lang, out var text) && !string.IsNullOrEmpty(text))
        {
            return text;
        }
        // 同语系回退
        if (Lang.StartsWith("zh", StringComparison.Ordinal)
            && entry.TryGetValue("zh-CN", out var zh))
        {
            return zh;
        }
        if (Lang.StartsWith("en", StringComparison.Ordinal))
        {
            if (entry.TryGetValue("en-US", out var us))
            {
                return us;
            }
            if (entry.TryGetValue("en-GB", out var gb))
            {
                return gb;
            }
        }
        return entry.TryGetValue("zh-CN", out var fallback) ? fallback : zhCN;
    }

    public static string Fmt(string zhCN, params object?[] args)
    {
        var template = Get(zhCN);
        try
        {
            return string.Format(template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }
}
