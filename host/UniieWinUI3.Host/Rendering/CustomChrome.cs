using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace UniieWinUI3.Host.Rendering;

/// <summary>
/// 顶层窗口的外观：无边框 + 透明背景 + 圆角。
///
/// 分工：
/// - **无边框**归这里（框架的 SetBorderAndTitleBar + Win32 样式位 + 客户区归零）；
/// - **透明**归 WinUIEx 的 <c>TransparentTintBackdrop</c>（它接管扩展帧、
///   blur behind、背景擦除、以及 DWM 合成状态变化后的重做）；
/// - **圆角**归渲染层（对窗口外壳做圆角裁剪）。
///
/// 之前这里自己实现过一整套透明逻辑（DWM 玻璃 + SystemBackdrop 手动赋值 +
/// 焦点变化时重挂），焦点来回切总会失效——挂载时机全靠延时去猜。
/// 交给库之后时机由框架保证，稳定得多。
/// </summary>
internal static class CustomChrome
{
    private const int GWL_STYLE = -16;

    private const long WS_CAPTION = 0x00C00000L;
    private const long WS_SYSMENU = 0x00080000L;
    private const long WS_MINIMIZEBOX = 0x00020000L;
    private const long WS_MAXIMIZEBOX = 0x00010000L;
    private const long WS_THICKFRAME = 0x00040000L;

    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_SHOWWINDOW = 0x0040;

    private const uint WM_MOVE = 0x0003;

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    /// <summary>
    /// 挂透明 backdrop。**必须在窗口 Activate 之前调用**。
    ///
    /// WinUIEx 的 TransparentTintBackdrop 在 OnTargetConnected 里接管
    /// DWM 扩展帧、blur behind 和背景擦除。挂晚了，框架已经激活、
    /// 表面已经建好，这套接管就赶不上——窗口外缘会留一圈白色底色。
    /// </summary>
    public static void EnableBackdrop(Window window)
    {
        // 系统原生无边框：不再用 TransparentTintBackdrop 把窗口擦成透明。
        // 保留系统默认 backdrop（Win11 是 Mica、Win10 是纯色），圆角外的
        // 像素和阴影全部交给 DWM。内容区有自己的不透明底色，不会透出 Mica。
    }

    /// <summary>
    /// 只把根 Visual 的底色换成透明（嵌入子窗口用）。
    ///
    /// 同样必须在 Activate 之前调用。
    /// </summary>
    public static void EnableTransparentBackdrop(Window window)
    {
        window.SystemBackdrop = new TransparentBackdrop();
    }

    /// <summary>
    /// 拿到用来建透明画刷的合成器。
    ///
    /// 走 XAML 元素的 visual 拿 UI 合成器（Microsoft.UI.Composition）：
    /// 它和 SystemBackdrop 要的 CompositionBrush 类型完全对得上，
    /// 也不需要 Windows.System.DispatcherQueue——后者在 WinAppSDK 里
    /// 根本没法创建（Windows.System.DispatcherQueueController
    /// .CreateOnCurrentThread 不在 Windows.Win32 元数据里）。
    /// </summary>
    internal static Microsoft.UI.Composition.Compositor? EnsureSystemCompositor()
    {
        return _uiCompositor;
    }

    private static Microsoft.UI.Composition.Compositor? _uiCompositor;

    /// <summary>由渲染层在窗口外壳建好时登记 UI 合成器。</summary>
    internal static void RegisterUiCompositor(Microsoft.UI.Composition.Compositor? compositor)
    {
        _uiCompositor = compositor;
    }

    /// <summary>
    /// 首帧落地后发一条不带位移的 WM_MOVE，只为让框架重算最大化图标、
    /// 圆角、拖动基准——位置本身不变。
    /// </summary>
    public static void NotifyMove(Window window)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        SendMessage(hwnd, WM_MOVE, IntPtr.Zero, IntPtr.Zero);
    }

    // ---- 系统版本 ----
    //
    // Win11 21H2（build 22000）起 DWM 会给带边框的窗口画系统圆角（8px）。
    // 用 RtlGetVersion 而不是 Environment.OSVersion：后者在没有 supportedOS
    // 清单的桌面程序里会被兼容性 shim 挡成 6.2，拿到的版本号是假的。

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RTL_OSVERSIONINFOEX
    {
        public uint dwOSVersionInfoSize;
        public uint dwMajorVersion;
        public uint dwMinorVersion;
        public uint dwBuildNumber;
        public uint dwPlatformId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szCSDVersion;
    }

    [DllImport("ntdll.dll")]
    private static extern int RtlGetVersion(ref RTL_OSVERSIONINFOEX versionInfo);

    /// <summary>是不是 Windows 11（build 22000 及以上）。</summary>
    public static bool IsWindows11
    {
        get
        {
            var info = new RTL_OSVERSIONINFOEX
            {
                dwOSVersionInfoSize = (uint)Marshal.SizeOf<RTL_OSVERSIONINFOEX>(),
            };

            if (RtlGetVersion(ref info) != 0)
            {
                return false;
            }

            return info.dwMajorVersion > 10 || info.dwBuildNumber >= 22000;
        }
    }

    /// <summary>
    /// 把顶层窗口切成系统原生无边框：只去掉系统标题栏，边框保留。
    ///
    /// 圆角、阴影、边缘 resize 全部交给 DWM/系统——带系统边框的窗口才有
    /// 依据画圆角和阴影（Win11 圆角、Win10 直角，这是平台差异，不再自绘补）。
    /// 自绘标题栏照常用，只是内容通过 ExtendsContentIntoTitleBar 延伸上来。
    /// </summary>
    public static void Enable(Window window)
    {
        // 保留系统边框（hasBorder: true），只摘系统标题栏。
        // 边框是 DWM 画圆角/阴影的前提；去掉它就会退回"有阴影无圆角"。
        try
        {
            if (window.AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
            }
        }
        catch (Exception ex)
        {
            HostLog.Write("[chrome] SetBorderAndTitleBar 失败: " + ex.Message);
        }

        // 内容延伸到标题栏区，让自绘标题栏顶到窗口上沿。
        try
        {
            var titleBar = window.AppWindow?.TitleBar;
            if (titleBar is not null)
            {
                titleBar.ExtendsContentIntoTitleBar = true;
            }
        }
        catch (Exception ex)
        {
            HostLog.Write("[chrome] ExtendsContentIntoTitleBar 失败: " + ex.Message);
        }

        HostLog.Write("[chrome] 系统原生无边框已启用");
    }

    // ---- 客户区归零 ----
    //
    // WS_THICKFRAME 会带来一圈 7~8px 的非客户区，客户区因此比窗口小一圈。
    // 自绘圆角落在客户区内容上时，圆角会缩进一圈，窗口外轮廓还是方的；
    // 窗口透明之后那圈方角会直接露出来，看起来就是「根本没做圆角」。
    //
    // 在 WM_NCCALCSIZE（wParam=TRUE）里返回 0，等于告诉系统「客户区 = 整个窗口」。

    private delegate IntPtr SubclassProc(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
        UIntPtr idSubclass, IntPtr refData);

    private const uint WM_NCCALCSIZE = 0x0083;
    private const uint WM_ERASEBKGND = 0x0014;


    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    // comctl32 的序号导出。注意 412 / 413 容易写反：
    //   410 = SetWindowSubclass, 412 = RemoveWindowSubclass, 413 = DefSubclassProc
    [DllImport("comctl32.dll", EntryPoint = "#410")]
    private static extern bool SetWindowSubclass(
        IntPtr hWnd, SubclassProc proc, UIntPtr id, UIntPtr data);

    [DllImport("comctl32.dll", EntryPoint = "#413")]
    private static extern IntPtr DefSubclassProc(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    /// <summary>
    /// 嵌入用的子窗口（WS_CHILD）也做圆角处理。
    ///
    /// 子窗口和顶层窗口不一样：
    /// - 顶层窗口靠 DWM 的扩展帧 + blur behind 让**客户区**透出桌面；
    /// - 子窗口是 WS_CHILD，DWM 那套对子窗口无效（只支持顶层窗口），
    ///   它画出来的是窗口类登记的背景刷——一块不透明的方块，圆角外也是它。
    ///
    /// 所以子窗口走另一条路：客户区归零（内容铺满）+ **不擦背景**
    /// （WM_ERASEBKGND 直接返回，不填任何颜色）。圆角外的像素就保留父窗口
    /// 已经画好的内容，配合 XAML 侧的圆角裁剪，子窗口看上去就是融进父窗口的。
    /// </summary>
    public static void EnableEmbedded(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !EmbeddedWindows.Add(hwnd))
        {
            return;
        }

        if (!SetWindowSubclass(hwnd, EmbeddedProc, 3, UIntPtr.Zero))
        {
            HostLog.Write("[chrome] 子窗口 SetWindowSubclass 失败");
        }
    }

    private static readonly HashSet<IntPtr> EmbeddedWindows = new();

    private static readonly SubclassProc EmbeddedProc = OnEmbeddedMessage;

    private static IntPtr OnEmbeddedMessage(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
        UIntPtr idSubclass, IntPtr refData)
    {
        if (msg == WM_NCCALCSIZE && wParam != IntPtr.Zero)
        {
            // 客户区覆盖整个子窗口，圆角才能作用到边缘
            return IntPtr.Zero;
        }

        if (msg == WM_ERASEBKGND)
        {
            // 什么都不画：这块保留父窗口已经画好的像素
            return new IntPtr(1);
        }

        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }
}
