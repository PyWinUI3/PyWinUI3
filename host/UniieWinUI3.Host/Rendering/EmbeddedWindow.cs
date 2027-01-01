using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;
using UniieWinUI3.Host.Protocol;

namespace UniieWinUI3.Host.Rendering;

internal static class EmbeddedWindow
{
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;

    private const long WS_CHILD = 0x40000000L;
    private const long WS_POPUP = 0x80000000L;
    private const long WS_CAPTION = 0x00C00000L;
    private const long WS_THICKFRAME = 0x00040000L;
    private const long WS_MINIMIZEBOX = 0x00020000L;
    private const long WS_MAXIMIZEBOX = 0x00010000L;
    private const long WS_SYSMENU = 0x00080000L;
    private const long WS_BORDER = 0x00800000L;
    private const long WS_DLGFRAME = 0x00400000L;
    private const long WS_VISIBLE = 0x10000000L;
    private const long WS_CLIPCHILDREN = 0x02000000L;
    private const long WS_CLIPSIBLINGS = 0x04000000L;

    private const long WS_EX_APPWINDOW = 0x00040000L;
    private const long WS_EX_DLGMODALFRAME = 0x00000001L;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_SHOWWINDOW = 0x0040;

    private const uint WM_NCLBUTTONDOWN = 0x00A1;

    private const int HTCAPTION = 2;

    private static readonly IntPtr HWND_TOP = IntPtr.Zero;

    private static readonly Dictionary<IntPtr, List<IntPtr>> Siblings = new();

    private static readonly Dictionary<IntPtr, int> TitleBarHeights = new();

    public static void SetTitleBarHeight(IntPtr hwnd, int height)
    {
        if (hwnd != IntPtr.Zero)
        {
            TitleBarHeights[hwnd] = Math.Max(0, height);
        }
    }

    private static int TitleBarHeightOf(IntPtr hwnd) =>
        hwnd != IntPtr.Zero && TitleBarHeights.TryGetValue(hwnd, out var height)
            ? height
            : WindowChrome.TitleBarHeight;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    // ---- 折叠（最小化到底部）----

    private const int CollapsedWidth = 220;
    private const int CollapsedHeight = 32;

    private static readonly Dictionary<IntPtr, (int X, int Y, int W, int H)> SavedRects = new();

    private static readonly HashSet<IntPtr> CollapsedWindows = new();

    private static readonly HashSet<IntPtr> MaximizedWindows = new();

    public static bool IsMaximized(Window window)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        return hwnd != IntPtr.Zero && MaximizedWindows.Contains(hwnd);
    }

    public static void ToggleMaximize(Window child, Window parent)
    {
        var hwnd = WindowNative.GetWindowHandle(child);
        var parentHwnd = WindowNative.GetWindowHandle(parent);
        if (hwnd == IntPtr.Zero || parentHwnd == IntPtr.Zero)
        {
            return;
        }

        GetClientRect(parentHwnd, out var client);

        if (MaximizedWindows.Remove(hwnd))
        {
            if (SavedRects.TryGetValue(hwnd, out var saved))
            {
                SetWindowPos(hwnd, HWND_TOP, saved.X, saved.Y, saved.W, saved.H,
                    SWP_FRAMECHANGED | SWP_SHOWWINDOW | SWP_NOACTIVATE);
            }

            HostLog.Write("[embed] restored");
            return;
        }

        if (CollapsedWindows.Remove(hwnd))
        {
            HostLog.Write("[embed] expand before maximize");
        }

        GetWindowRect(hwnd, out var screen);
        var origin = new POINT { X = screen.Left, Y = screen.Top };
        ScreenToClient(parentHwnd, ref origin);
        SavedRects[hwnd] = (
            origin.X, origin.Y,
            screen.Right - screen.Left, screen.Bottom - screen.Top);

        SetWindowPos(hwnd, HWND_TOP, 0, 0,
            Math.Max(1, client.Right - client.Left),
            Math.Max(1, client.Bottom - client.Top),
            SWP_FRAMECHANGED | SWP_SHOWWINDOW | SWP_NOACTIVATE);

        MaximizedWindows.Add(hwnd);
        HostLog.Write("[embed] maximized to parent client area");
    }

    public static bool IsCollapsed(Window window)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        return hwnd != IntPtr.Zero && CollapsedWindows.Contains(hwnd);
    }

    public static void ToggleCollapse(Window child, Window parent)
    {
        var hwnd = WindowNative.GetWindowHandle(child);
        var parentHwnd = WindowNative.GetWindowHandle(parent);
        if (hwnd == IntPtr.Zero || parentHwnd == IntPtr.Zero)
        {
            return;
        }

        GetClientRect(parentHwnd, out var client);
        var clientHeight = Math.Max(1, client.Bottom - client.Top);

        if (CollapsedWindows.Remove(hwnd))
        {
            if (SavedRects.TryGetValue(hwnd, out var saved))
            {
                SetWindowPos(hwnd, HWND_TOP, saved.X, saved.Y, saved.W, saved.H,
                    SWP_FRAMECHANGED | SWP_SHOWWINDOW | SWP_NOACTIVATE);
            }

            HostLog.Write("[embed] expanded");
            return;
        }

        // 记下当前几何（屏幕坐标 -> 父客户区坐标）
        GetWindowRect(hwnd, out var screen);
        var origin = new POINT { X = screen.Left, Y = screen.Top };
        ScreenToClient(parentHwnd, ref origin);
        SavedRects[hwnd] = (
            origin.X, origin.Y,
            screen.Right - screen.Left, screen.Bottom - screen.Top);

        // 折叠成的小条落在父窗口可见区域的左下角。
        var trim = ParentTrim(parentHwnd);

        SetWindowPos(hwnd, HWND_TOP, trim, clientHeight - CollapsedHeight,
            CollapsedWidth, CollapsedHeight,
            SWP_FRAMECHANGED | SWP_SHOWWINDOW | SWP_NOACTIVATE);

        CollapsedWindows.Add(hwnd);
        HostLog.Write("[embed] collapsed to bottom-left");
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private const int SW_RESTORE = 9;

    [DllImport("user32.dll")]
    private static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(
        int x1, int y1, int x2, int y2, int widthEllipse, int heightEllipse);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("kernel32.dll")]
    private static extern void SetLastError(uint dwErrCode);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    // ---- 手动拖动 ----
    // 左键确实处于按下状态，而 XAML 的 PointerPressed 把控制权交给系统的时机
    // 总是差一拍，结果就是「松手后才进入可移动状态、再点一次才退出」。

    private struct DragOrigin
    {
        public int CursorX;
        public int CursorY;
        public int WindowX;
        public int WindowY;
    }

    private static readonly Dictionary<IntPtr, DragOrigin> DragOrigins = new();

    public static void BeginDrag(Window window, double pointerXInTitleBar, double pointerYInTitleBar)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == IntPtr.Zero || !GetCursorPos(out var cursor))
        {
            return;
        }

        // 最大化状态下拖标题栏 = 先还原（Windows 的标准行为）。
        // 而光标还停在屏幕中间——接着一拖，窗口就「跳」了。
        RestoreForDrag(window, hwnd, cursor, pointerXInTitleBar, pointerYInTitleBar);

        if (!GetWindowRect(hwnd, out var rect))
        {
            return;
        }

        DragOrigins[hwnd] = new DragOrigin
        {
            CursorX = cursor.X,
            CursorY = cursor.Y,
            WindowX = rect.Left,
            WindowY = rect.Top,
        };
    }

    private const long WS_MAXIMIZE = 0x01000000L;

    private static void RestoreForDrag(
        Window window,
        IntPtr hwnd,
        POINT cursor,
        double pointerXInTitleBar,
        double pointerYInTitleBar)
    {
        if ((GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64() & WS_MAXIMIZE) == 0)
        {
            return;
        }

        // presenter.Restore() 是走框架的异步还原：它会把窗口放回自己保存的
        // maximized 位置，我们随后设的位置会被顶掉——表现是「无论在标题栏
        // 哪儿拖动，还原后光标都落在标题栏的同一个位置」（固定偏移，跟拖动点无关）。
        // ShowWindow 是同步的，返回时窗口已经还原完，后面的定位就是最后生效的。
        ShowWindow(hwnd, SW_RESTORE);

        if (!GetWindowRect(hwnd, out _))
        {
            return;
        }

        // 还原后标题栏**不在窗口顶部**：外面还有 OuterTrim 的裁剪
        // 和 TransparentMargin 的透明边。不把这层算进去，光标就会落在
        // 那圈透明 padding 上，而不是标题栏上。
        var margin = WindowChrome.OuterTrim + WindowChrome.TransparentMargin;

        // 把标题栏上「指针按下的那个点」对回鼠标当前位置：
        // 指针按在标题栏哪里，还原后就在哪里。
        var x = (int)(cursor.X - margin - pointerXInTitleBar);
        var y = (int)(cursor.Y - margin - pointerYInTitleBar);

        MoveTo(hwnd, x, y);

        // 再摆一次窗口，把上面那次 SetWindowPos 顶掉——表现就是
        // 「还原后窗口偏上，光标落在标题栏下面」。
        var queue = window.DispatcherQueue;
        if (queue is not null)
        {
            queue.TryEnqueue(() =>
            {
                Task.Delay(120).ContinueWith(_ =>
                {
                    queue.TryEnqueue(() => MoveTo(hwnd, x, y));
                });
            });
        }
    }

    private static void MoveTo(IntPtr hwnd, int x, int y)
    {
        SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0,
            SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    public static void MoveTo(Window window, int x, int y)
    {
        MoveTo(WindowNative.GetWindowHandle(window), x, y);
    }

    private static int ParentTrim(IntPtr parentHwnd)
    {
        const long WS_MAXIMIZE = 0x01000000L;
        if ((GetWindowLongPtr(parentHwnd, GWL_STYLE).ToInt64() & WS_MAXIMIZE) != 0)
        {
            return 0;
        }

        return WindowChrome.OuterTrim;
    }

    public static void UpdateDrag(Window window)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == IntPtr.Zero || !DragOrigins.TryGetValue(hwnd, out var origin))
        {
            return;
        }

        if (!GetCursorPos(out var cursor))
        {
            return;
        }

        var target = new POINT
        {
            X = origin.WindowX + (cursor.X - origin.CursorX),
            Y = origin.WindowY + (cursor.Y - origin.CursorY),
        };

        // 子窗口的坐标是相对父客户区的，屏幕坐标得先换算
        var parentHwnd = GetParent(hwnd);
        if (parentHwnd != IntPtr.Zero)
        {
            ScreenToClient(parentHwnd, ref target);

            // 子窗口的活动范围 = 父窗口的**可见区域**。
            // 换算成「相对可见区域左上角」，在这里限制，最后再换回去——
            // 这样子窗口能一路拖到窗口边缘，而不是缩在一圈内缩里。
            if (GetClientRect(parentHwnd, out var parentClient)
                && GetWindowRect(hwnd, out var childRect))
            {
                var trim = ParentTrim(parentHwnd);

                var childWidth = childRect.Right - childRect.Left;
                var childHeight = childRect.Bottom - childRect.Top;

                var visibleWidth = parentClient.Right - parentClient.Left - trim * 2;
                var visibleHeight = parentClient.Bottom - parentClient.Top - trim * 2;

                var maxX = Math.Max(0, visibleWidth - childWidth);
                var maxY = Math.Max(0, visibleHeight - childHeight);

                // 上边缘不给到 0：父窗口的标题栏占着最上面一条，
                // 子窗口爬上去会压住标题栏（标题、按钮都在那儿）。
                var topLimit = TitleBarHeightOf(parentHwnd);

                target.X = Math.Clamp(target.X - trim, 0, maxX) + trim;
                target.Y = Math.Clamp(target.Y - trim, topLimit, maxY) + trim;
            }
        }

        SetWindowPos(hwnd, IntPtr.Zero, target.X, target.Y, 0, 0,
            SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    public static void EndDrag(Window window)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd != IntPtr.Zero)
        {
            DragOrigins.Remove(hwnd);
        }
    }

    public static void StartMove(Window window)
    {
        var hwnd = WindowNative.GetWindowHandle(window);
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        ReleaseCapture();
        SendMessage(hwnd, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
    }

    public static bool Attach(Window child, Window parent, WindowSpec spec, Action<string> warn)
    {
        var childHwnd = WindowNative.GetWindowHandle(child);
        var parentHwnd = WindowNative.GetWindowHandle(parent);

        if (childHwnd == IntPtr.Zero || parentHwnd == IntPtr.Zero)
        {
            warn("嵌入失败：拿不到窗口句柄");
            return false;
        }

        // 1. 顶层弹出窗 -> 无边框子窗口。
        var style = GetWindowLongPtr(childHwnd, GWL_STYLE).ToInt64();
        style &= ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX
                   | WS_MAXIMIZEBOX | WS_SYSMENU | WS_BORDER | WS_DLGFRAME);
        style |= WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS;
        SetWindowLongPtr(childHwnd, GWL_STYLE, new IntPtr(style));

        var exStyle = GetWindowLongPtr(childHwnd, GWL_EXSTYLE).ToInt64();
        exStyle &= ~(WS_EX_APPWINDOW | WS_EX_DLGMODALFRAME);
        SetWindowLongPtr(childHwnd, GWL_EXSTYLE, new IntPtr(exStyle));

        // 1.5 子窗口也做圆角：客户区归零 + 不擦背景，
        //     圆角外保留父窗口已画的像素，视觉上与父窗口融为一体。
        CustomChrome.EnableEmbedded(childHwnd);

        // 2. 换父。SetParent 失败时返回 NULL，且 LastError 非 0
        SetLastError(0);
        SetParent(childHwnd, parentHwnd);
        var error = Marshal.GetLastWin32Error();
        if (error != 0)
        {
            warn($"嵌入失败：SetParent 返回错误 {error}");
            return false;
        }

        var scale = GetDpiForWindow(parentHwnd) / 96.0;
        if (scale <= 0)
        {
            scale = 1.0;
        }

        GetClientRect(parentHwnd, out var client);
        var (relX, relY, relW, relH) = Ratios(spec, client, scale);
        Apply(childHwnd, parentHwnd, spec.Layer, client, relX, relY, relW, relH);

        // 3. 父窗口缩放时按比例跟随。子窗口是相对父客户区定位的，
        parent.SizeChanged += (_, _) =>
        {
            if (!IsWindow(childHwnd))
            {
                return;
            }

            GetClientRect(parentHwnd, out var now);

            // 折叠中的子窗口永远贴着左下角，不参与比例缩放
            if (CollapsedWindows.Contains(childHwnd))
            {
                var clientHeight = Math.Max(1, now.Bottom - now.Top);
                SetWindowPos(childHwnd, HWND_TOP, 0, clientHeight - CollapsedHeight,
                    CollapsedWidth, CollapsedHeight,
                    SWP_FRAMECHANGED | SWP_SHOWWINDOW | SWP_NOACTIVATE);
                return;
            }

            Apply(childHwnd, parentHwnd, spec.Layer, now, relX, relY, relW, relH);
        };

        HostLog.Write($"[embed] {child.Title} -> parent {parentHwnd}, layer={spec.Layer ?? "highest"}");
        return true;
    }

    private static (double X, double Y, double W, double H) Ratios(WindowSpec spec, RECT client, double scale)
    {
        var cw = Math.Max(1.0, client.Right - client.Left);
        var ch = Math.Max(1.0, client.Bottom - client.Top);

        if (spec.Width is { } width && spec.Height is { } height)
        {
            var pw = Math.Min(cw, width * scale);
            var ph = Math.Min(ch, height * scale);
            var px = spec.X is { } x ? x * scale : (cw - pw) / 2;
            var py = spec.Y is { } y ? y * scale : (ch - ph) / 2;

            // 负坐标在子窗口里没有意义，夹回客户区
            px = Math.Clamp(px, 0, Math.Max(0, cw - pw));
            py = Math.Clamp(py, 0, Math.Max(0, ch - ph));
            return (px / cw, py / ch, pw / cw, ph / ch);
        }

        return (0.1, 0.1, 0.8, 0.8);
    }

    private static void Apply(
        IntPtr childHwnd, IntPtr parentHwnd, string? layer, RECT client,
        double relX, double relY, double relW, double relH)
    {
        var cw = Math.Max(1.0, client.Right - client.Left);
        var ch = Math.Max(1.0, client.Bottom - client.Top);

        var x = (int)Math.Round(relX * cw);
        var y = (int)Math.Round(relY * ch);
        var w = Math.Max(1, (int)Math.Round(relW * cw));
        var h = Math.Max(1, (int)Math.Round(relH * ch));

        if (!Siblings.TryGetValue(parentHwnd, out var siblings))
        {
            siblings = new List<IntPtr>();
            Siblings[parentHwnd] = siblings;
        }

        if (!siblings.Contains(childHwnd))
        {
            siblings.Add(childHwnd);
        }

        var insertAfter = HWND_TOP;
        if (string.Equals(layer, "lowest", StringComparison.OrdinalIgnoreCase))
        {
            // 垫在第一个兄弟下面，而不是 HWND_BOTTOM（那会被父窗口内容盖住）
            var anchor = siblings.FirstOrDefault(h => h != childHwnd);
            if (anchor != IntPtr.Zero)
            {
                insertAfter = anchor;
            }
        }

        // 父客户区最外一圈被裁掉了，子窗口要往里挪那么多，
        // 它的边框才落在可见区域的边缘上，而不是缺一条。
        var trim = ParentTrim(parentHwnd);

        // 上边缘同样不让到 0——别把子窗口摆在父窗口的标题栏上。
        var top = Math.Max(y, TitleBarHeightOf(parentHwnd));

        SetWindowPos(childHwnd, insertAfter, x + trim, top + trim, w, h,
            SWP_FRAMECHANGED | SWP_SHOWWINDOW | SWP_NOACTIVATE);

        // 圆角**只**由 XAML 侧负责（Composition 的几何裁剪），这里不再用
        // SetWindowRgn 去裁窗口形状。
        // 两套裁剪叠在一起会出问题：Win32 那套只把**窗口形状**裁成圆角，
        // 里面 XAML 画的白底仍是矩形，折叠成小条时尤其明显——线框是圆的，
        // 背后却糊着一块矩形白底。统一交给 XAML 之后，角上的像素由
        // Composition 裁掉，抗锯齿也更好。
    }
}
