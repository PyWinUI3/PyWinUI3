using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace UniieWinUI3.Host.Rendering;

/// <summary>
/// 从窗口的 Win32 属性里取**实际图标**，转成 WinUI 能用的 ImageSource。
///
/// 之前标题栏画的是硬编码的 Segoe 字形（\uE71D），跟窗口真实图标无关——
/// 用户设了 icon= 也只在系统任务栏/切换器里生效，标题栏上一个样。
///
/// 取值顺序：
///   1. WM_GETICON / ICON_SMALL — AppWindow.SetIcon 设进去的
///   2. WM_GETICON / ICON_BIG
///   3. GCLP_HICONSM / GCLP_HICON — 窗口类默认图标（exe 图标），
///      没设过 icon= 时走这条，这样标题栏至少有东西
///
/// 窗口上全拿不到时，回退到 imageres.dll 里的默认 exe 图标
///（%SystemRoot%\system32\imageres.dll，资源 ID 15 / 索引 -15）——
/// 这样标题栏永远有一个像样的图标，不会空着。
/// </summary>
internal static class WindowIcon
{
    private const uint WM_GETICON = 0x007F;
    private const int ICON_BIG = 1;
    private const int ICON_SMALL = 0;
    private const int GCLP_HICON = -14;
    private const int GCLP_HICONSM = -34;

    private const uint BI_RGB = 0;
    private const uint DIB_RGB_COLORS = 0;

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, int wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
    private static extern IntPtr GetClassLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("shell32.dll", EntryPoint = "ExtractIconExW", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(
        string lpszFile, int nIconIndex,
        out IntPtr phIconLarge, out IntPtr phIconSmall, uint nIcons);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(
        IntPtr hdc, int xLeft, int yTop, IntPtr hIcon,
        int cxWidth, int cyHeight, int istep, IntPtr hbrFlickerFreeDraw, uint diFlags);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc, ref BITMAPINFO pbmi, uint usage,
        out IntPtr ppvBits, IntPtr hSection, uint offset);

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        // 32bpp 用不到颜色表，但结构上留 1 项，避免越界
        public uint bmiColors;
    }

    private static IntPtr GetIconHandle(IntPtr hwnd)
    {
        var icon = SendMessage(hwnd, WM_GETICON, ICON_SMALL, IntPtr.Zero);
        if (icon == IntPtr.Zero)
        {
            icon = SendMessage(hwnd, WM_GETICON, ICON_BIG, IntPtr.Zero);
        }

        if (icon == IntPtr.Zero)
        {
            icon = GetClassLongPtr(hwnd, GCLP_HICONSM);
        }

        if (icon == IntPtr.Zero)
        {
            icon = GetClassLongPtr(hwnd, GCLP_HICON);
        }

        return icon;
    }

    /// <summary>
    /// imageres.dll 里的默认 exe 图标。
    ///
    /// 这个 HICON 是 ExtractIconEx **新建**的，调用方用完要 DestroyIcon。
    /// </summary>
    private static IntPtr GetDefaultIconHandle()
    {
        try
        {
            var systemDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var path = Path.Combine(systemDir, "imageres.dll");
            if (!File.Exists(path))
            {
                return IntPtr.Zero;
            }

            // 索引 -15 = 资源 ID 15，Windows 的默认可执行文件图标
            var count = ExtractIconEx(
                path, -15, out _, out var small, 1);

            return count > 0 ? small : IntPtr.Zero;
        }
        catch (Exception ex)
        {
            HostLog.Write($"[icon] 取 imageres.dll 默认图标失败: {ex.Message}");
            return IntPtr.Zero;
        }
    }

    /// <summary>指定 HICON → BGRA 像素。</summary>
    private static bool TryGetPixels(IntPtr hwnd, IntPtr icon, int size, out byte[] pixels)
    {
        pixels = Array.Empty<byte>();

        if (icon == IntPtr.Zero)
        {
            return false;
        }

        var screenDc = GetDC(hwnd);
        if (screenDc == IntPtr.Zero)
        {
            return false;
        }

        var memDc = CreateCompatibleDC(screenDc);
        var bitmap = IntPtr.Zero;
        var oldBitmap = IntPtr.Zero;

        try
        {
            var info = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = size,
                    biHeight = -size,   // 负数 = 自上而下的 DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BI_RGB,
                },
            };

            bitmap = CreateDIBSection(
                memDc, ref info, DIB_RGB_COLORS, out var bits, IntPtr.Zero, 0);

            if (bitmap == IntPtr.Zero || bits == IntPtr.Zero)
            {
                return false;
            }

            oldBitmap = SelectObject(memDc, bitmap);

            // DI_IMAGE = 0x0002，不要 DI_MASK，否则透明处会变成黑白棋盘
            if (!DrawIconEx(memDc, 0, 0, icon, size, size, 0, IntPtr.Zero, 0x0002))
            {
                return false;
            }

            // DIB section 里就是自上而下的 32bpp BGRA，直接拷出来
            pixels = new byte[size * size * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            return true;
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero)
            {
                SelectObject(memDc, oldBitmap);
            }

            if (bitmap != IntPtr.Zero)
            {
                DeleteObject(bitmap);
            }

            if (memDc != IntPtr.Zero)
            {
                DeleteDC(memDc);
            }

            ReleaseDC(hwnd, screenDc);
        }
    }

    /// <summary>
    /// 从窗口属性取图标并转成 ImageSource。
    ///
    /// 取不到（窗口还没有图标、或者句柄失效）返回 null。
    /// </summary>
    public static async Task<ImageSource?> LoadAsync(IntPtr hwnd, int size = 16)
    {
        if (hwnd == IntPtr.Zero)
        {
            return null;
        }

        // 窗口上的图标归系统所有，不能 DestroyIcon；
        // 回退的那个是 ExtractIconEx 新建的，用完要销毁。
        var icon = GetIconHandle(hwnd);
        var ownsIcon = false;

        try
        {
            if (icon == IntPtr.Zero)
            {
                icon = GetDefaultIconHandle();
                ownsIcon = icon != IntPtr.Zero;
            }

            if (!TryGetPixels(hwnd, icon, size, out var pixels))
            {
                return null;
            }

            return await IconToImageSourceAsync(hwnd, icon, size, pixels);
        }
        catch (Exception ex)
        {
            HostLog.Write($"[icon] 读取窗口图标失败: {ex.Message}");
            return null;
        }
        finally
        {
            if (ownsIcon && icon != IntPtr.Zero)
            {
                DestroyIcon(icon);
            }
        }
    }

    /// <summary>BGRA 像素 → PNG → BitmapImage。不走行序翻转：负高度 DIB 已是自上而下，
    /// BitmapEncoder 同样自上而下读，翻转会让图标上下颠倒（对称图标会掩盖这个 bug）。</summary>
    private static async Task<ImageSource?> IconToImageSourceAsync(
        IntPtr hwnd, IntPtr icon, int size, byte[]? pixels = null)
    {
        if (pixels is null)
        {
            pixels = TryGetPixels(hwnd, icon, size, out var got) ? got : Array.Empty<byte>();
        }
        if (pixels.Length == 0)
        {
            return null;
        }

        var height = size;

        using var stream = new InMemoryRandomAccessStream();
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(
            Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, stream);

        encoder.SetPixelData(
            Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
            Windows.Graphics.Imaging.BitmapAlphaMode.Straight,
            (uint)size, (uint)height, 96, 96, pixels);

        await encoder.FlushAsync();
        stream.Seek(0);

        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(stream);
        return bitmap;
    }

    /// <summary>
    /// 高质量缩小 32bpp BGRA 图像（box filter 区域平均），带抗锯齿。
    /// 比交给 Image 控件缩放平滑得多——后者在缩放大倍率时边缘有锯齿。
    /// 用预乘 alpha 求平均再还原，避免半透明像素边缘出现黑边。
    /// </summary>
    private static byte[] DownscaleBgra(byte[] src, int srcSize, int dstSize)
    {
        if (srcSize == dstSize)
        {
            return src;
        }

        var dst = new byte[dstSize * dstSize * 4];
        var scale = (double)srcSize / dstSize;

        for (var y = 0; y < dstSize; y++)
        {
            var sy0 = (int)Math.Floor(y * scale);
            var sy1 = Math.Min((int)Math.Ceiling((y + 1) * scale), srcSize);
            for (var x = 0; x < dstSize; x++)
            {
                var sx0 = (int)Math.Floor(x * scale);
                var sx1 = Math.Min((int)Math.Ceiling((x + 1) * scale), srcSize);

                double aSum = 0, rSum = 0, gSum = 0, bSum = 0;
                var count = 0;
                for (var sy = sy0; sy < sy1; sy++)
                for (var sx = sx0; sx < sx1; sx++)
                {
                    var i = (sy * srcSize + sx) * 4;
                    var a = src[i + 3] / 255.0;
                    aSum += a;
                    rSum += src[i] * a;      // 预乘
                    gSum += src[i + 1] * a;
                    bSum += src[i + 2] * a;
                    count++;
                }

                var d = (y * dstSize + x) * 4;
                if (count == 0 || aSum <= 0)
                {
                    continue;
                }
                // 反预乘还原颜色；alpha 直接取平均
                dst[d] = (byte)Math.Clamp((int)Math.Round(rSum / aSum), 0, 255);
                dst[d + 1] = (byte)Math.Clamp((int)Math.Round(gSum / aSum), 0, 255);
                dst[d + 2] = (byte)Math.Clamp((int)Math.Round(bSum / aSum), 0, 255);
                dst[d + 3] = (byte)Math.Clamp((int)Math.Round(aSum / count * 255), 0, 255);
            }
        }

        return dst;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHSTOCKICONINFO
    {
        public uint cbSize;
        public IntPtr hIcon;
        public int iSysImageIndex;
        public int iIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szPath;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetStockIconInfo(int siid, uint flags, ref SHSTOCKICONINFO info);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibraryEx(string lpFileName, IntPtr hFile, uint dwFlags);

    [DllImport("kernel32.dll")]
    private static extern bool FreeLibrary(IntPtr hModule);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "LoadImageW")]
    private static extern IntPtr LoadImageResource(
        IntPtr hInst, IntPtr lpszName, uint uType, int cx, int cy, uint fuLoad);

    /// <summary>
    /// 从 imageres.dll 取消息框的真实系统图标（不是字体字形）。
    /// 用 SHGetStockIconInfo 动态解析所在 dll 与资源索引，跨 Windows 版本稳定；
    /// 索引本身是负数（资源 ID），直接交给 ExtractIconEx。
    /// </summary>
    public static async Task<ImageSource?> LoadMessageBoxIconAsync(string icon, int size = 32)
    {
        // SHSTOCKICONID: WARNING=78, INFO=79, ERROR=80, 无 QUESTION 用 HELP=23
        var siid = icon switch
        {
            "warning" => 78,
            "error" => 80,
            "question" => 23,
            _ => 79,
        };

        // 1) 先拿图标所在的 dll 路径与资源索引（负数 = 资源 ID）
        var info = new SHSTOCKICONINFO();
        info.cbSize = (uint)Marshal.SizeOf<SHSTOCKICONINFO>();
        if (SHGetStockIconInfo(siid, 0, ref info) != 0 || string.IsNullOrEmpty(info.szPath))
        {
            return null;
        }

        // 2) 从 imageres.dll 按资源 ID 取图标。imageres.dll 里同一图标含 16/32/48/256
        //    多个尺寸，用 LoadImage 指定 256 拿最高清那份，再让 Image 控件缩小显示——
        //    这样高 DPI 屏上不会因源图只有 32px 而糊。
        const uint IMAGE_ICON = 1;
        const uint LR_DEFAULTCOLOR = 0x0000;
        const uint LOAD_LIBRARY_AS_DATAFILE = 0x00000002;
        const int hiRes = 256;

        var module = LoadLibraryEx(info.szPath, IntPtr.Zero, LOAD_LIBRARY_AS_DATAFILE);
        if (module == IntPtr.Zero)
        {
            return null;
        }

        IntPtr handle = IntPtr.Zero;
        try
        {
            // MAKEINTRESOURCE：资源 ID 就是 iIcon 的绝对值（如 -81 → 81）
            var resourceId = new IntPtr(Math.Abs(info.iIcon));
            handle = LoadImageResource(module, resourceId, IMAGE_ICON, hiRes, hiRes, LR_DEFAULTCOLOR);
            if (handle == IntPtr.Zero)
            {
                return null;
            }

            // 取 256px 像素 → box filter 抗锯齿缩小到目标尺寸 → 编码 PNG。
            // 自己缩放而不是交给 Image 控件，避免缩小锯齿。
            if (!TryGetPixels(IntPtr.Zero, handle, hiRes, out var hiPixels))
            {
                return null;
            }
            var scaled = DownscaleBgra(hiPixels, hiRes, size);
            return await IconToImageSourceAsync(IntPtr.Zero, handle, size, scaled);
        }
        catch (Exception ex)
        {
            HostLog.Write($"[icon] 取系统图标 \"{icon}\" 失败: {ex.Message}");
            return null;
        }
        finally
        {
            if (handle != IntPtr.Zero)
            {
                DestroyIcon(handle);
            }
            FreeLibrary(module);
        }
    }
}
