namespace UniieWinUI3.Host.Rendering;

/// <summary>
/// 窗口外观的几个尺寸常量。
///
/// 这几个数字在好几个地方都要用（渲染层画外壳、Win32 层裁边、拖动还原时
/// 对齐光标），各写各的必然会对不上——之前标题栏高度就写错过一次。
/// </summary>
internal static class WindowChrome
{
    /// <summary>标题栏高度（DIP）。</summary>
    public const int TitleBarHeight = 32;

    /// <summary>
    /// 窗口内容区四周留的透明边宽多少（DIP）。
    ///
    /// 外框线画在这圈透明边的内边界（距物理边 TransparentMargin 处）。
    /// 比 <see cref="OuterTrim"/> 宽得多：这样框线和缩放命中条都落在窗口
    /// 区域内、远离被 SetWindowRgn 裁掉的最外 10px——命中条不会被裁掉、
    /// 鼠标收得到，脏边也照样遮住。
    /// </summary>
    public const int TransparentMargin = 50;

    /// <summary>
    /// 窗口最外圈要裁掉的像素。
    ///
    /// 用来遮 DWM 合成缓存没及时更新留下的那条约 8px 半透明脏边。
    /// </summary>
    public const int OuterTrim = 10;

    /// <summary>
    /// 边缘缩放判定带的半宽（DIP）：可见框线内外各扩这么多。
    ///
    /// 命中判定（CustomChrome）和调试可视化（FormRenderer）共用一个常量，
    /// 免得各写各的、标出来的位置和真正在判的位置对不上。
    /// </summary>
    public const int ResizeEdge = 5;
}
