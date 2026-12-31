using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace UniieWinUI3.Host.Rendering;

/// <summary>
/// 自绘标题栏共用的取色与圆角。颜色全部转发到 <see cref="AppTheme"/>——
/// 它是深浅色配色的唯一来源；这里只补一个圆角计算。
/// 主窗口 FormRenderer 和消息框 MessageBoxWindow 都走这套，外观才一致。
/// </summary>
internal static class WindowChromeLook
{
    public static Windows.UI.Color Content(bool isDark) => AppTheme.ContentBackground;
    public static Windows.UI.Color Opaque(bool isDark) => AppTheme.TitleBarBackground;
    public static Windows.UI.Color Glyph(bool isDark) => AppTheme.TitleBarForeground;
    public static Windows.UI.Color Hover(bool isDark) => isDark
        ? Windows.UI.Color.FromArgb(255, 0x3A, 0x3A, 0x3A)
        : Windows.UI.Color.FromArgb(255, 0xE5, 0xE5, 0xE5);
    public static Windows.UI.Color Pressed(bool isDark) => isDark
        ? Windows.UI.Color.FromArgb(255, 0x4A, 0x4A, 0x4A)
        : Windows.UI.Color.FromArgb(255, 0xCC, 0xCC, 0xCC);
    public static Windows.UI.Color Frame => AppTheme.FrameBorder;

    /// <summary>内容圆角：Win11 为 9px，Win10 为 0（直角）。</summary>
    public static int CornerRadius(bool maximized) =>
        maximized ? 0 : CustomChrome.IsWindows11 ? 9 : 0;

    // 关闭按钮的红：透明态保留 RGB，淡入时才不会经黑色
    public static Windows.UI.Color CloseClear => Windows.UI.Color.FromArgb(0, 0xC4, 0x2B, 0x1C);
    public static Windows.UI.Color CloseHover => Windows.UI.Color.FromArgb(255, 0xC4, 0x2B, 0x1C);
    public static Windows.UI.Color ClosePressed => Windows.UI.Color.FromArgb(255, 0xF1, 0x70, 0x7A);
    public static Windows.UI.Color White => Windows.UI.Color.FromArgb(255, 255, 255, 255);

    private static readonly Dictionary<SolidColorBrush, Storyboard> Animations = new();

    /// <summary>
    /// 把 brush 颜色补间到目标色。每个 brush 复用一条 Storyboard（局部变量会被 GC
    /// 回收，动画停在半路）；From 取当前色，中途再次触发能从屏幕上的颜色接着变。
    /// </summary>
    public static void FadeBrush(SolidColorBrush brush, Windows.UI.Color to, int ms = 200)
    {
        if (!Animations.TryGetValue(brush, out var storyboard))
        {
            var created = new ColorAnimation { EnableDependentAnimation = true };
            Storyboard.SetTarget(created, brush);
            Storyboard.SetTargetProperty(created, "Color");
            storyboard = new Storyboard();
            storyboard.Children.Add(created);
            Animations[brush] = storyboard;
        }
        var animation = (ColorAnimation)storyboard.Children[0];
        storyboard.Stop();
        animation.From = brush.Color;
        animation.To = to;
        animation.Duration = new Duration(TimeSpan.FromMilliseconds(ms));
        storyboard.Begin();
    }
}
