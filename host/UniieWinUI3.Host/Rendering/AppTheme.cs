using Microsoft.Win32;

namespace UniieWinUI3.Host.Rendering;

internal static class AppTheme
{
    public static bool IsDark => ReadSystemDark();

    public static Windows.UI.Color TitleBarBackground => IsDark
        ? Windows.UI.Color.FromArgb(255, 0x20, 0x20, 0x20)
        : Windows.UI.Color.FromArgb(255, 0xFF, 0xFF, 0xFF);

    public static Windows.UI.Color TitleBarForeground => IsDark
        ? Windows.UI.Color.FromArgb(255, 0xE8, 0xE8, 0xE8)
        : Windows.UI.Color.FromArgb(255, 0x1A, 0x1A, 0x1A);

    public static Windows.UI.Color ContentBackground => IsDark
        ? Windows.UI.Color.FromArgb(255, 0x20, 0x20, 0x20)
        : Windows.UI.Color.FromArgb(255, 0xFF, 0xFF, 0xFF);

    public static Windows.UI.Color FrameBorder => IsDark
        ? Windows.UI.Color.FromArgb(191, 0x80, 0x80, 0x80)
        : Windows.UI.Color.FromArgb(64, 0x80, 0x80, 0x80);

    private static bool ReadSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");

            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch
        {
            return false;
        }
    }
}
