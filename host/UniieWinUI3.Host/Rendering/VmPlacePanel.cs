using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace UniieWinUI3.Host.Rendering;

/// <summary>
/// 虚拟绝对定位容器（Python 侧的 <c>vm_place</c>）。
///
/// 布局计算全在 C#：每个直接子控件用附加属性描述位置与尺寸，
/// <see cref="ArrangeOverride"/> 按容器实际尺寸把坐标算出来。Python 只下发属性，
/// 不监听尺寸变化、不算坐标——容器缩放时由 WinUI 自动重新 Arrange。
///
/// 语义对齐 tkinter <c>place()</c>：
/// - <c>x</c> / <c>y</c>：绝对像素偏移
/// - <c>relX</c> / <c>relY</c>：相对容器宽高的比例（0..1），与 x/y 相加
/// - <c>width</c> / <c>height</c>：显式尺寸；没有则用 DesiredSize
/// - <c>relWidth</c> / <c>relHeight</c>：相对容器宽高的比例，优先于显式尺寸
/// - <c>anchor</c>：x/y 指向控件的哪个锚点（nw/n/ne/w/center/e/sw/s/se，默认 nw）
///
/// 可嵌套：本类本身是 Panel，放进另一个 VmPlacePanel 时同样用附加属性定位。
/// 最外层（父为窗口根 StackPanel/Grid）不用这些属性，走普通布局。
/// </summary>
internal sealed class VmPlacePanel : Panel
{
    // ---------------- 附加属性 ----------------

    public static readonly DependencyProperty XProperty = Attach("X", 0.0);
    public static readonly DependencyProperty YProperty = Attach("Y", 0.0);
    public static readonly DependencyProperty RelXProperty = Attach("RelX", 0.0);
    public static readonly DependencyProperty RelYProperty = Attach("RelY", 0.0);
    public static readonly DependencyProperty RelWidthProperty = Attach("RelWidth", double.NaN);
    public static readonly DependencyProperty RelHeightProperty = Attach("RelHeight", double.NaN);
    public static readonly DependencyProperty AnchorProperty = Attach("Anchor", "nw");

    private static DependencyProperty Attach(string name, object defaultValue) =>
        DependencyProperty.RegisterAttached(
            name,
            defaultValue is double ? typeof(double) : typeof(string),
            typeof(VmPlacePanel),
            new PropertyMetadata(defaultValue));

    // 附加属性变化必须让父面板重新 Arrange，否则运行期 patch 改坐标不生效。
    // DependencyProperty 默认不标记 AffectsArrange，这里在 setter 里显式触发。
    private static void SetAndInvalidate(UIElement e, DependencyProperty prop, object value)
    {
        e.SetValue(prop, value);
        if (VisualTreeHelper.GetParent(e) is VmPlacePanel panel)
        {
            panel.InvalidateArrange();
        }
    }

    public static void SetX(UIElement e, double v) => SetAndInvalidate(e, XProperty, v);
    public static void SetY(UIElement e, double v) => SetAndInvalidate(e, YProperty, v);
    public static void SetRelX(UIElement e, double v) => SetAndInvalidate(e, RelXProperty, v);
    public static void SetRelY(UIElement e, double v) => SetAndInvalidate(e, RelYProperty, v);
    public static void SetRelWidth(UIElement e, double v) => SetAndInvalidate(e, RelWidthProperty, v);
    public static void SetRelHeight(UIElement e, double v) => SetAndInvalidate(e, RelHeightProperty, v);
    public static void SetAnchor(UIElement e, string v) => SetAndInvalidate(e, AnchorProperty, v);

    public static double GetX(UIElement e) => (double)e.GetValue(XProperty);
    public static double GetY(UIElement e) => (double)e.GetValue(YProperty);
    public static double GetRelX(UIElement e) => (double)e.GetValue(RelXProperty);
    public static double GetRelY(UIElement e) => (double)e.GetValue(RelYProperty);
    public static double GetRelWidth(UIElement e) => (double)e.GetValue(RelWidthProperty);
    public static double GetRelHeight(UIElement e) => (double)e.GetValue(RelHeightProperty);
    public static string? GetAnchor(UIElement e) => e.GetValue(AnchorProperty) as string;

    // ---------------- 布局 ----------------

    /// <summary>
    /// 有限方向撑满父容器（Grid 单元格、显式尺寸），这样 relX/relWidth
    /// 相对容器宽高才有意义；无限方向（StackPanel 的堆叠轴）返回 0，
    /// 交给显式 width/height 决定。子控件按可用空间量一次供 Arrange 用。
    /// </summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children)
        {
            child.Measure(availableSize);
        }

        var w = double.IsInfinity(availableSize.Width) ? 0.0 : availableSize.Width;
        var h = double.IsInfinity(availableSize.Height) ? 0.0 : availableSize.Height;
        return new Size(w, h);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var cw = finalSize.Width;
        var ch = finalSize.Height;

        foreach (var child in Children)
        {
            var explicitW = child is FrameworkElement fe && !double.IsNaN(fe.Width)
                ? fe.Width
                : double.NaN;
            var explicitH = child is FrameworkElement fe2 && !double.IsNaN(fe2.Height)
                ? fe2.Height
                : double.NaN;

            var relW = GetRelWidth(child);
            var relH = GetRelHeight(child);
            var w = !double.IsNaN(relW) ? relW * cw
                  : !double.IsNaN(explicitW) ? explicitW
                  : child.DesiredSize.Width;
            var h = !double.IsNaN(relH) ? relH * ch
                  : !double.IsNaN(explicitH) ? explicitH
                  : child.DesiredSize.Height;

            var x = GetX(child) + GetRelX(child) * cw;
            var y = GetY(child) + GetRelY(child) * ch;

            // anchor 指 x/y 落在控件的哪个点，换算成左上角
            var (ax, ay) = AnchorFactor(GetAnchor(child));
            x -= w * ax;
            y -= h * ay;

            child.Arrange(new Rect(x, y, w, h));
        }

        return finalSize;
    }

    private static (double X, double Y) AnchorFactor(string? anchor)
    {
        //  tuple: 控件宽/高在锚点左侧/上方的占比
        return (anchor?.ToLowerInvariant()) switch
        {
            "n" => (0.5, 0.0),
            "ne" => (1.0, 0.0),
            "w" => (0.0, 0.5),
            "center" => (0.5, 0.5),
            "e" => (1.0, 0.5),
            "sw" => (0.0, 1.0),
            "s" => (0.5, 1.0),
            "se" => (1.0, 1.0),
            _ => (0.0, 0.0), // nw 及未知值：x/y 即左上角
        };
    }
}
