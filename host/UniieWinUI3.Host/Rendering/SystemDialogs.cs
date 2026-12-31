using System.Runtime.InteropServices;
using System.Text;

namespace UniieWinUI3.Host.Rendering;

/// <summary>系统级对话框/剪贴板：Win32 ChooseFont 与 CF_UNICODETEXT。</summary>
internal static class SystemDialogs
{
    // ------------------------------------------------------------- 字体对话框

    private const int CF_SCREENFONTS = 0x00000001;
    private const int CF_INITTOLOGFONTSTRUCT = 0x00000040;
    private const int FW_BOLD = 700;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LOGFONT
    {
        public int lfHeight;
        public int lfWidth;
        public int lfEscapement;
        public int lfOrientation;
        public int lfWeight;
        public byte lfItalic;
        public byte lfUnderline;
        public byte lfStrikeOut;
        public byte lfCharSet;
        public byte lfOutPrecision;
        public byte lfClipPrecision;
        public byte lfQuality;
        public byte lfPitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string lfFaceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CHOOSEFONT
    {
        public int lStructSize;
        public IntPtr hwndOwner;
        public IntPtr hDC;
        public IntPtr lpLogFont;
        public int iPointSize;
        public int Flags;
        public int rgbColors;
        public IntPtr lCustData;
        public IntPtr lpfnHook;
        public string? lpTemplateName;
        public IntPtr hInstance;
        public string? lpszStyle;
        public short nFontType;
        // Win32 CHOOSEFONT 在 WORD nFontType 后有一个 2 字节对齐填充，
        // 紧接着 nSizeMin/nSizeMax 是 INT（4 字节），不是 short。
        // 少这 8 字节的话 sizeof=96，Windows 会因 lStructSize 不匹配直接
        // 让 ChooseFont 返回 FALSE——表现为「对话框一闪而过/永远取消」。
        public short alignment;
        public int nSizeMin;
        public int nSizeMax;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ChooseFont(ref CHOOSEFONT lpcf);

    public sealed record FontChoice(string Family, double Size, bool Bold, bool Italic);

    /// <summary>打开系统字体对话框。返回 null 表示用户取消。</summary>
    public static FontChoice? ChooseFont(
        IntPtr owner, string? family, double? size, bool? bold, bool? italic, int dpi)
    {
        var lf = new LOGFONT
        {
            lfFaceName = family ?? "",
            lfWeight = bold == true ? FW_BOLD : 0,
            lfItalic = italic == true ? (byte)1 : (byte)0,
            lfCharSet = 1, // DEFAULT_CHARSET
        };
        var pointSize = size is > 0 ? size.Value : 9.0;
        // LOGFONT 高度是像素，负号表示按字符高度（含内部行距）映射到磅值
        lf.lfHeight = -(int)System.Math.Round(pointSize * dpi / 72.0);

        var logFontPtr = Marshal.AllocHGlobal(Marshal.SizeOf<LOGFONT>());
        try
        {
            Marshal.StructureToPtr(lf, logFontPtr, fDeleteOld: false);
            var cf = new CHOOSEFONT
            {
                lStructSize = Marshal.SizeOf<CHOOSEFONT>(),
                hwndOwner = owner,
                lpLogFont = logFontPtr,
                Flags = CF_SCREENFONTS | CF_INITTOLOGFONTSTRUCT,
            };

            if (!ChooseFont(ref cf))
            {
                return null;
            }

            var result = Marshal.PtrToStructure<LOGFONT>(logFontPtr);
            // iPointSize 是 1/10 磅；个别系统不填时回退到 lfHeight 反算
            var chosenSize = cf.iPointSize > 0
                ? cf.iPointSize / 10.0
                : System.Math.Abs(result.lfHeight) * 72.0 / dpi;
            return new FontChoice(
                string.IsNullOrWhiteSpace(result.lfFaceName) ? family ?? "" : result.lfFaceName,
                chosenSize,
                result.lfWeight >= FW_BOLD,
                result.lfItalic != 0);
        }
        finally
        {
            Marshal.FreeHGlobal(logFontPtr);
        }
    }

    // ------------------------------------------------------------- 剪贴板

    private const uint CF_UNICODETEXT = 13;
    private const uint GMEM_MOVEABLE = 0x0002;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    /// <summary>写文本到系统剪贴板。失败返回错误信息，成功返回 null。</summary>
    public static string? SetText(string text)
    {
        // 剪贴板可能被别的进程短暂占用，重试几次再放弃
        for (var attempt = 0; attempt < 8; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero)) break;
            if (attempt == 7) return $"打开剪贴板失败: Win32 {Marshal.GetLastWin32Error()}";
            System.Threading.Thread.Sleep(30);
        }

        try
        {
            if (!EmptyClipboard())
            {
                return $"清空剪贴板失败: Win32 {Marshal.GetLastWin32Error()}";
            }

            var chars = (text ?? "").Length + 1;
            var hMem = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)(chars * 2));
            if (hMem == IntPtr.Zero)
            {
                return $"分配剪贴板内存失败: Win32 {Marshal.GetLastWin32Error()}";
            }

            var ptr = GlobalLock(hMem);
            if (ptr == IntPtr.Zero)
            {
                return $"锁定剪贴板内存失败: Win32 {Marshal.GetLastWin32Error()}";
            }
            try
            {
                Marshal.Copy((text ?? "").ToCharArray(), 0, ptr, chars - 1);
                Marshal.WriteInt16(ptr, (chars - 1) * 2, 0); // NUL 结尾
            }
            finally
            {
                GlobalUnlock(hMem);
            }

            if (SetClipboardData(CF_UNICODETEXT, hMem) == IntPtr.Zero)
            {
                return $"写入剪贴板失败: Win32 {Marshal.GetLastWin32Error()}";
            }
            // SetClipboardData 成功后系统接管 hMem，不能再 GlobalFree
            return null;
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>从系统剪贴板读取文本。失败返回错误信息，成功返回 null + out 文本。</summary>
    public static string? GetText(out string text)
    {
        text = "";
        for (var attempt = 0; attempt < 8; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero)) break;
            if (attempt == 7) return $"打开剪贴板失败: Win32 {Marshal.GetLastWin32Error()}";
            System.Threading.Thread.Sleep(30);
        }

        try
        {
            var hMem = GetClipboardData(CF_UNICODETEXT);
            if (hMem == IntPtr.Zero)
            {
                return null; // 剪贴板里没有文本，按空字符串处理，不算错误
            }
            var ptr = GlobalLock(hMem);
            if (ptr == IntPtr.Zero)
            {
                return $"锁定剪贴板内存失败: Win32 {Marshal.GetLastWin32Error()}";
            }
            try
            {
                text = Marshal.PtrToStringUni(ptr) ?? "";
            }
            finally
            {
                GlobalUnlock(hMem);
            }
            return null;
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>取窗口 DPI，用于磅值转像素。</summary>
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    public static int DpiOf(IntPtr hwnd)
    {
        try
        {
            var dpi = GetDpiForWindow(hwnd);
            return dpi > 0 ? (int)dpi : 96;
        }
        catch
        {
            return 96;
        }
    }
}
