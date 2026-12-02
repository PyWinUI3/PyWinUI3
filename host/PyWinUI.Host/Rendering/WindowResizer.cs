using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Windowing;
using Windows.Graphics;
using WinRT.Interop;

namespace PyWinUI.Host.Rendering;

/// <summary>
/// 自绘窗口的边缘缩放：手动指针驱动。
///
/// 不用系统缩放循环（WM_NCHITTEST + HTLEFT... 或 SC_SIZE）：那套要挂 Win32
/// 子类收 WM_NCHITTEST，但 WinUI3 的 XAML island 吃掉了鼠标消息，子类根本
/// 收不到。这里改由 XAML 命中条的 Pointer 事件逐帧驱动。
///
/// 关键（借鉴 WPF 版 PCL2 的 MyResizer）：改**框架的窗口尺寸**——
/// AppWindow.Resize/Move——而不是直接 SetWindowPos HWND。
/// SetWindowPos 绕过了框架，HWND 变大但 XAML 内容的 measure 约束还是旧的，
/// 内容慢一帧、新露出的圈没东西盖，拖动越快白边越宽。走框架属性则由框架
/// 保证尺寸和内容同一帧落地。
///
/// 窗口位置/尺寸用物理像素（GetCursorPos/GetWindowRect 都是），
/// AppWindow.Resize/Move 在本项目里也是按物理像素用（见 FormRenderer）。
/// </summary>
internal static class WindowResizer
{
    [Flags]
    public enum Edge
    {
        None = 0,
        Left = 1,
        Right = 2,
        Top = 4,
        Bottom = 8,
        TopLeft = Top | Left,
        TopRight = Top | Right,
        BottomLeft = Bottom | Left,
        BottomRight = Bottom | Right,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private struct ResizeOrigin
    {
        public int CursorX;
        public int CursorY;
        public int Left;
        public int Top;
        public int Width;
        public int Height;
        public Edge Edge;
    }

    private static readonly Dictionary<IntPtr, ResizeOrigin> Origins = new();

    // PointerMoved 一帧能触发好几次（高刷新率鼠标更密）。只记最后一次目标
    // 矩形，提交推到 Dispatcher 的 Render 优先级里做，一帧一次——和 PCL2
    // 的 Dispatcher.Invoke(..., DispatcherPriority.Render) 同一个套路。
    private struct PendingResize
    {
        public Window Window;
        public int X;
        public int Y;
        public int Width;
        public int Height;
    }

    private static readonly Dictionary<IntPtr, PendingResize> Pending = new();
    private static bool _renderQueued;

    // 物理像素下的最小窗口尺寸（HWND 含透明边）。太小会让内容挤没。
    private const int MinWidth = 240;
    private const int MinHeight = 160;

    // VK_LBUTTON
    private const int VK_LBUTTON = 0x01;

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    private const long WS_MAXIMIZE = 0x01000000L;
    private const int GWL_STYLE = -16;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    /// <summary>最小尺寸按 DPI 换算：常量是 96 DPI 下的物理像素基准。</summary>
    private static int MinPixels(IntPtr hwnd, int basePixels)
    {
        var dpi = GetDpiForWindow(hwnd);
        return dpi <= 0 ? basePixels : (int)Math.Round(basePixels * dpi / 96.0);
    }

    /// <summary>开始缩放：记下光标与窗口的屏幕坐标基准。</summary>
    public static void BeginResize(Window window, Edge edge)
    {
        if (edge == Edge.None)
        {
            return;
        }

        var hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == IntPtr.Zero
            || (GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64() & WS_MAXIMIZE) != 0
            || !GetCursorPos(out var cursor)
            || !GetWindowRect(hwnd, out var rect))
        {
            return;
        }

        Origins[hwnd] = new ResizeOrigin
        {
            CursorX = cursor.X,
            CursorY = cursor.Y,
            Left = rect.Left,
            Top = rect.Top,
            Width = rect.Right - rect.Left,
            Height = rect.Bottom - rect.Top,
            Edge = edge,
        };
    }

    /// <summary>缩放中：按「原始矩形 + 光标位移」算出新矩形，排队到 Render 优先级提交。</summary>
    public static void UpdateResize(Window window)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == IntPtr.Zero
            || !Origins.TryGetValue(hwnd, out var origin)
            || !GetCursorPos(out var cursor))
        {
            return;
        }

        var dx = cursor.X - origin.CursorX;
        var dy = cursor.Y - origin.CursorY;

        var x = origin.Left;
        var y = origin.Top;
        var w = origin.Width;
        var h = origin.Height;

        var minW = MinPixels(hwnd, MinWidth);
        var minH = MinPixels(hwnd, MinHeight);

        if ((origin.Edge & Edge.Left) != 0)
        {
            // 拖左边界：右边界不动，宽度减小、左边界右移；到最小值时卡住
            var shift = Math.Min(dx, origin.Width - minW);
            x += shift;
            w -= shift;
        }
        if ((origin.Edge & Edge.Right) != 0)
        {
            w = Math.Max(minW, origin.Width + dx);
        }
        if ((origin.Edge & Edge.Top) != 0)
        {
            var shift = Math.Min(dy, origin.Height - minH);
            y += shift;
            h -= shift;
        }
        if ((origin.Edge & Edge.Bottom) != 0)
        {
            h = Math.Max(minH, origin.Height + dy);
        }

        Pending[hwnd] = new PendingResize
        {
            Window = window,
            X = x,
            Y = y,
            Width = w,
            Height = h,
        };

        QueueRender(window);
    }

    /// <summary>把一次提交排到 Render 优先级，一帧只排一次。</summary>
    private static void QueueRender(Window window)
    {
        if (_renderQueued)
        {
            return;
        }
        _renderQueued = true;
        window.DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.High, FlushPending);
    }

    /// <summary>
    /// 一帧提交一次：走 AppWindow.Resize/Move 改框架尺寸，框架保证内容和窗口
    /// 同一帧落地。改完读一次鼠标键状态，松手就收尾（用原生 API，鼠标移出
    /// 窗口时 PointerReleased 不一定来——和 PCL2 用 GetAsyncKeyState 同理）。
    /// </summary>
    private static void FlushPending()
    {
        _renderQueued = false;

        if (Pending.Count == 0)
        {
            return;
        }

        var snapshot = new List<KeyValuePair<IntPtr, PendingResize>>(Pending);
        Pending.Clear();

        foreach (var (_, p) in snapshot)
        {
            var appWindow = p.Window.AppWindow;
            if (appWindow is null)
            {
                continue;
            }

            appWindow.Resize(new SizeInt32(p.Width, p.Height));
            appWindow.Move(new PointInt32(p.X, p.Y));

            // 走框架属性修好了 content 滞后，但裁剪只靠 SizeChanged 异步
            // 触发仍慢一帧、最外圈脏边照露。这里用新尺寸同步裁一次 +
            // 重挂 blur，和尺寸同一帧落地。
            var hwnd = WindowNative.GetWindowHandle(p.Window);
            CustomChrome.ApplyDwmTransparency(hwnd);
            CustomChrome.ApplyOuterTrim(hwnd, p.Width, p.Height);
        }

        // 鼠标已松开：结束这一轮（下一帧不再排队）
        if ((GetAsyncKeyState(VK_LBUTTON) & 0x8000) == 0)
        {
            foreach (var (_, p) in snapshot)
            {
                EndResize(p.Window);
            }
        }
        else
        {
            // 还在按住，排下一帧
            if (snapshot.Count > 0)
            {
                QueueRender(snapshot[0].Value.Window);
            }
        }
    }

    /// <summary>结束缩放，丢掉基准。</summary>
    public static void EndResize(Window window)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        Origins.Remove(hwnd);
        Pending.Remove(hwnd);
    }

    public static bool IsResizing(Window window)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        return hwnd != IntPtr.Zero && Origins.ContainsKey(hwnd);
    }
}
