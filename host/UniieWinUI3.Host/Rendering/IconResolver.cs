using System;
using UniieWinUI3.Host;
using System.IO;
using System.Linq;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace UniieWinUI3.Host.Rendering;

internal static class IconResolver
{
    private static readonly string[] ImageExtensions =
        { ".png", ".jpg", ".jpeg", ".ico", ".bmp", ".svg" };

    internal static bool LooksLikePath(string icon) =>
        icon.Contains('\\') || icon.Contains('/')
        || ImageExtensions.Any(ext => icon.EndsWith(ext, StringComparison.OrdinalIgnoreCase));

    internal static IconSource? ResolveSource(string? icon, Action<string> warn)
    {
        if (string.IsNullOrWhiteSpace(icon))
        {
            return null;
        }

        if (!LooksLikePath(icon))
        {
            return new FontIconSource { Glyph = icon, FontSize = 16 };
        }

        try
        {
            var path = Path.IsPathRooted(icon) ? icon : Path.GetFullPath(icon);
            if (!File.Exists(path))
            {
                warn(L.Fmt("icon 文件不存在: {0}", path));
                return null;
            }

            return new ImageIconSource { ImageSource = LoadImage(path) };
        }
        catch (Exception ex)
        {
            warn(L.Fmt("icon 加载失败: {0}", ex.Message));
            return null;
        }
    }

    internal static IconElement? ResolveElement(string? icon, Action<string> warn)
    {
        if (string.IsNullOrWhiteSpace(icon))
        {
            return null;
        }

        if (!LooksLikePath(icon))
        {
            return new FontIcon { Glyph = icon, FontSize = 16 };
        }

        try
        {
            var path = Path.IsPathRooted(icon) ? icon : Path.GetFullPath(icon);
            if (!File.Exists(path))
            {
                warn(L.Fmt("icon 文件不存在: {0}", path));
                return null;
            }
            return new ImageIcon { Source = LoadImage(path) };
        }
        catch (Exception ex)
        {
            warn(L.Fmt("icon 加载失败: {0}", ex.Message));
            return null;
        }
    }

    internal static ImageSource LoadImage(string path)
    {
        return Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase)
            ? new SvgImageSource(new Uri(path))
            {
                RasterizePixelWidth = 32,
                RasterizePixelHeight = 32,
            }
            : new BitmapImage(new Uri(path));
    }
}
