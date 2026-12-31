using System;
using System.IO;
using System.Linq;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace UniieWinUI3.Host.Rendering;

/// <summary>
/// 把控件给的 icon 字符串解析成图标。
///
/// 全项目共用这一套：标题栏输入框图标、TabView 标签图标等都走这里，
/// 保证「字形 / 图片文件」的写法在所有控件上一致。
///
/// - 不带路径分隔符、也不像图片扩展名 → 当成 Segoe Fluent Icons 字形
/// - .png / .jpg / .jpeg / .ico / .bmp / .svg → 本地图片文件（相对路径按 cwd 解析）
/// - 空串 → null（去掉图标）
/// </summary>
internal static class IconResolver
{
    private static readonly string[] ImageExtensions =
        { ".png", ".jpg", ".jpeg", ".ico", ".bmp", ".svg" };

    /// <summary>判断这个 icon 字符串是不是「图片文件路径」而非字形。</summary>
    internal static bool LooksLikePath(string icon) =>
        icon.Contains('\\') || icon.Contains('/')
        || ImageExtensions.Any(ext => icon.EndsWith(ext, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 解析成 IconSource（给 TabView 等用 IconSource 的控件）。
    /// 失败返回 null 并通过 warn 报告。
    /// </summary>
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
                warn($"icon 文件不存在: {path}");
                return null;
            }

            return new ImageIconSource { ImageSource = LoadImage(path) };
        }
        catch (Exception ex)
        {
            warn($"icon 加载失败: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 解析成 IconElement（给 AppBarButton 等用 IconElement 的控件）。
    /// 和 ResolveSource 走同一套「字形/路径」判定，只是输出类型不同。
    /// </summary>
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
                warn($"icon 文件不存在: {path}");
                return null;
            }
            return new ImageIcon { Source = LoadImage(path) };
        }
        catch (Exception ex)
        {
            warn($"icon 加载失败: {ex.Message}");
            return null;
        }
    }

    /// <summary>SVG 必须用 SvgImageSource，BitmapImage 解不了矢量图。</summary>
    internal static ImageSource LoadImage(string path)
    {
        return Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase)
            ? new SvgImageSource(new Uri(path))
            {
                // 图标槽是 16 逻辑像素，32px 能覆盖 200% DPI，
                // 又不至于像无尺寸 SVG 那样按自然大小撑出巨大位图。
                RasterizePixelWidth = 32,
                RasterizePixelHeight = 32,
            }
            : new BitmapImage(new Uri(path));
    }
}
