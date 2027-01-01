using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace UniieWinUI3.Host.Rendering;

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

    public static void EnableBackdrop(Window window)
    {
        // 系统原生无边框：不再用 TransparentTintBackdrop 把窗口擦成透明。
        // 保留系统默认 backdrop（Win11 是 Mica、Win10 是纯色），圆角外的
        // 像素和阴影全部交给 DWM。内容区有自己的不透明底色，不会透出 Mica。
    }

    public static void EnableTransparentBackdrop(Window window)
    {
        window.SystemBackdrop = new TransparentBackdrop();
    }

    internal static Microsoft.UI.Composition.Compositor? EnsureSystemCompositor()
    {
        return _uiCompositor;
    }

    private static Microsoft.UI.Composition.Compositor? _uiCompositor;

    internal static void RegisterUiCompositor(Microsoft.UI.Composition.Compositor? compositor)
    {
        _uiCompositor = compositor;
    }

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
    // Win11 21H2（build 22000）起 DWM 会给带边框的窗口画系统圆角（8px）。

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
    // WS_THICKFRAME 会带来一圈 7~8px 的非客户区，客户区因此比窗口小一圈。
    // 自绘圆角落在客户区内容上时，圆角会缩进一圈，窗口外轮廓还是方的；
    // 窗口透明之后那圈方角会直接露出来，看起来就是「根本没做圆角」。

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

    [DllImport("comctl32.dll", EntryPoint = "#410")]
    private static extern bool SetWindowSubclass(
        IntPtr hWnd, SubclassProc proc, UIntPtr id, UIntPtr data);

    [DllImport("comctl32.dll", EntryPoint = "#413")]
    private static extern IntPtr DefSubclassProc(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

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
