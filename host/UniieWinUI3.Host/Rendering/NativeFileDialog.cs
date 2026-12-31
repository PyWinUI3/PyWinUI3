using System.Runtime.InteropServices;
using System.Text;

namespace UniieWinUI3.Host.Rendering;

/// <summary>
/// 系统原生文件对话框。
///
/// 文件选择（open / openMultiple / save）走 comdlg32.GetOpenFileNameW /
/// GetSaveFileNameW：这就是 explorer 的标准「打开文件」对话框，能自定义标题、
/// 初始目录、过滤器，且 natively 支持多选（目录\0文件1\0文件2\0\0）。
/// 文件夹选择（folder）没有对应的 comdlg32 函数，仍走 IFileDialog COM
/// （FOS_PICKFOLDERS）。
///
/// 任何一步失败都抛异常，由 SystemFilePicker 决定要不要回退到 WinRT picker。
/// </summary>
internal static class NativeFileDialog
{
    private const int SIGDN_FILESYSPATH = unchecked((int)0x80058000);
    private const uint FOS_PICKFOLDERS = 0x00000020;
    private const uint FOS_FORCEFILESYSTEM = 0x00000040;

    private static readonly Guid CLSID_FileOpenDialog = new("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ComdlgFilterSpec
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string Name;

        [MarshalAs(UnmanagedType.LPWStr)]
        public string Spec;
    }

    [ComImport]
    [Guid("B4DB1657-70D7-485E-8E3E-6FCB5A5C1802")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IModalWindow
    {
        [PreserveSig]
        int Show(IntPtr hwnd);
    }

    [ComImport]
    [Guid("42F85169-0F66-467F-BF21-3269C7E1C419")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialog : IModalWindow
    {
        void SetFileTypes(uint count, [In] ComdlgFilterSpec[] filters);
        void SetFileTypeIndex(uint index);
        void GetFileTypeIndex(out uint index);
        void Advise(IntPtr events, out uint cookie);
        void Unadvise(uint cookie);
        void SetOptions(uint options);
        void GetOptions(out uint options);
        void SetDefaultFolder(IntPtr shellItem);
        void SetFolder(IntPtr shellItem);
        void GetFolder(out IntPtr shellItem);
        void GetCurrentSelection(out IntPtr shellItem);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetFileName(out IntPtr name);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void GetResult(out IntPtr shellItem);
        void AddPlace(IntPtr shellItem, uint fdap);
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
        void Close(int hr);
        void SetClientGuid(Guid guid);
        void ClearClientData();
        void SetFilter(IntPtr filter);
    }

    [ComImport]
    [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr bindCtx, Guid bhid, Guid riid, out IntPtr result);
        void GetParent(out IntPtr item);
        void GetDisplayName(int sigdn, out IntPtr name);
        void GetAttributes(uint mask, out uint attributes);
        void Compare(IntPtr item, int hint, out int order);
    }

    // ---- comdlg32 的 GetOpenFileNameW / GetSaveFileNameW ----
    // 文件选择用老牌 comdlg32：标准 explorer 对话框，原生支持多选。
    // OPENFILENAMEW 的字段顺序与 Win32 头文件严格一致（含末尾三个保留字段）。
    private const uint OFN_EXPLORER = 0x00080000;
    private const uint OFN_FILEMUSTEXIST = 0x00001000;
    private const uint OFN_PATHMUSTEXIST = 0x00000800;
    private const uint OFN_HIDEREADONLY = 0x00000004;
    private const uint OFN_ALLOWMULTISELECT = 0x00000200;
    private const uint OFN_OVERWRITEPROMPT = 0x00000002;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OPENFILENAMEW
    {
        public uint lStructSize;
        public IntPtr hwndOwner;
        public IntPtr hInstance;
        public IntPtr lpstrFilter;
        public IntPtr lpstrCustomFilter;
        public uint nMaxCustFilter;
        public uint nFilterIndex;
        public IntPtr lpstrFile;
        public uint nMaxFile;
        public IntPtr lpstrFileTitle;
        public uint nMaxFileTitle;
        public IntPtr lpstrInitialDir;
        public IntPtr lpstrTitle;
        public uint Flags;
        public ushort nFileOffset;
        public ushort nFileExtension;
        public IntPtr lpstrDefExt;
        public IntPtr lCustData;
        public IntPtr lpfnHook;
        public IntPtr lpTemplateName;
        public IntPtr pvReserved;
        public uint dwReserved;
        public uint FlagsEx;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetOpenFileNameW(ref OPENFILENAMEW ofn);

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSaveFileNameW(ref OPENFILENAMEW ofn);

    [DllImport("comdlg32.dll")]
    private static extern uint CommDlgExtendedError();

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr ptr);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string path,
        IntPtr bindCtx,
        Guid riid,
        out IntPtr item);

    private static readonly Guid IID_IShellItem = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");

    /// <summary>
    /// 用系统 IFileDialog 显示对话框，支持自定义标题。
    /// 任何一步失败都抛异常，由调用方决定要不要回退到 WinRT picker。
    /// </summary>
    /// <summary>
    /// 显示系统原生文件对话框。文件选择走 comdlg32，文件夹选择走 IFileDialog。
    /// 任何一步失败都抛异常，由 SystemFilePicker 决定要不要回退到 WinRT picker。
    /// </summary>
    public static FileDialogOutcome Show(
        IntPtr hwnd,
        string mode,
        string? title,
        string? initialDir,
        string? filter,
        string? defaultName)
    {
        return mode == "folder"
            ? ShowFolder(hwnd, title, initialDir)
            : ShowComdlg(hwnd, mode, title, initialDir, filter, defaultName);
    }

    /// <summary>
    /// 文件选择：comdlg32.GetOpenFileNameW / GetSaveFileNameW。
    /// openMultiple 靠 OFN_ALLOWMULTISELECT，缓冲区里是"目录\0文件1\0文件2\0\0"。
    /// </summary>
    private static FileDialogOutcome ShowComdlg(
        IntPtr hwnd,
        string mode,
        string? title,
        string? initialDir,
        string? filter,
        string? defaultName)
    {
        var isSave = mode == "save";
        var multi = mode == "openMultiple";

        // 过滤器：把协议的 "*.txt;*.py" 转成 Win32 的 "描述\0*.txt;*.py\0..." 双 NUL 结尾
        var filterText = BuildFilterString(filter);

        // 多选时缓冲区要够大：路径以 NUL 分隔，64 KB 足够数百个文件。
        const int bufferChars = 32768;
        var fileBuffer = Marshal.AllocHGlobal(bufferChars * 2);
        var filterPtr = Marshal.StringToHGlobalUni(filterText);
        var titlePtr = string.IsNullOrWhiteSpace(title)
            ? IntPtr.Zero : Marshal.StringToHGlobalUni(title);
        var dirPtr = !string.IsNullOrWhiteSpace(initialDir) && Directory.Exists(initialDir)
            ? Marshal.StringToHGlobalUni(initialDir) : IntPtr.Zero;

        try
        {
            // 缓冲区先清零，再用默认名预填（save 模式）
            for (var i = 0; i < bufferChars; i++)
            {
                Marshal.WriteInt16(fileBuffer, i * 2, 0);
            }
            if (isSave && !string.IsNullOrWhiteSpace(defaultName))
            {
                for (var i = 0; i < defaultName!.Length && i < bufferChars - 1; i++)
                {
                    Marshal.WriteInt16(fileBuffer, i * 2, defaultName[i]);
                }
            }

            var ofn = new OPENFILENAMEW
            {
                lStructSize = (uint)Marshal.SizeOf<OPENFILENAMEW>(),
                hwndOwner = hwnd,
                lpstrFilter = filterPtr,
                lpstrFile = fileBuffer,
                nMaxFile = bufferChars,
                lpstrInitialDir = dirPtr,
                lpstrTitle = titlePtr,
                Flags = OFN_EXPLORER | OFN_PATHMUSTEXIST | OFN_HIDEREADONLY
                    | (isSave ? OFN_OVERWRITEPROMPT : OFN_FILEMUSTEXIST)
                    | (multi ? OFN_ALLOWMULTISELECT : 0),
                nFilterIndex = 1,
            };

            var ok = isSave ? GetSaveFileNameW(ref ofn) : GetOpenFileNameW(ref ofn);
            if (!ok)
            {
                // CommDlgExtendedError() == 0 表示用户主动取消
                var err = CommDlgExtendedError();
                if (err == 0)
                {
                    return FileDialogOutcome.Cancelled;
                }
                throw new IOException($"comdlg32 文件对话框失败: 0x{err:X8}");
            }

            // 从缓冲区读出 NUL 分隔的字符串序列（遇空串结束）
            var parts = new List<string>();
            var sb = new StringBuilder();
            for (var i = 0; i < bufferChars; i++)
            {
                var ch = (char)Marshal.ReadInt16(fileBuffer, i * 2);
                if (ch == '\0')
                {
                    if (sb.Length == 0)
                    {
                        break;
                    }
                    parts.Add(sb.ToString());
                    sb.Clear();
                }
                else
                {
                    sb.Append(ch);
                }
            }

            if (parts.Count == 0)
            {
                return FileDialogOutcome.Cancelled;
            }

            if (parts.Count == 1)
            {
                // 单选：缓冲区里就是完整路径
                return FileDialogOutcome.Selected(parts[0]);
            }

            // 多选：第一项是目录，后面是文件名（相对目录）
            var dir = parts[0];
            var paths = parts.Skip(1).Select(name => Path.Combine(dir, name)).ToList();
            return paths.Count > 0
                ? new FileDialogOutcome(true, paths)
                : FileDialogOutcome.Selected(dir);
        }
        finally
        {
            Marshal.FreeHGlobal(fileBuffer);
            if (filterPtr != IntPtr.Zero) Marshal.FreeHGlobal(filterPtr);
            if (titlePtr != IntPtr.Zero) Marshal.FreeHGlobal(titlePtr);
            if (dirPtr != IntPtr.Zero) Marshal.FreeHGlobal(dirPtr);
        }
    }

    /// <summary>
    /// 把协议过滤器转成 Win32 的 NUL 分隔格式："描述\0*.zip\0所有文件\0*.*\0\0"。
    /// 协议写法："*.txt;*.py" 或 "文本|*.txt;*.py"。
    /// </summary>
    private static string BuildFilterString(string? filter)
    {
        var specs = ParseFilter(filter);
        if (specs.Length == 0)
        {
            return "所有文件\0*.*\0\0";
        }

        var sb = new StringBuilder();
        foreach (var spec in specs)
        {
            sb.Append(spec.Name).Append('\0').Append(spec.Spec).Append('\0');
        }
        sb.Append('\0');
        return sb.ToString();
    }

    /// <summary>
    /// 文件夹选择：comdlg32 没有对应函数，仍走 IFileDialog（FOS_PICKFOLDERS）。
    /// </summary>
    private static FileDialogOutcome ShowFolder(
        IntPtr hwnd,
        string? title,
        string? initialDir)
    {
        var comType = Type.GetTypeFromCLSID(CLSID_FileOpenDialog, throwOnError: true)!;
        var instance = Activator.CreateInstance(comType)!;

        try
        {
            var dialog = (IFileDialog)instance;

            if (!string.IsNullOrWhiteSpace(title))
            {
                dialog.SetTitle(title!);
            }

            if (!string.IsNullOrWhiteSpace(initialDir) && Directory.Exists(initialDir))
            {
                var hr = SHCreateItemFromParsingName(initialDir!, IntPtr.Zero, IID_IShellItem, out var folder);
                if (hr >= 0 && folder != IntPtr.Zero)
                {
                    try
                    {
                        dialog.SetFolder(folder);
                    }
                    finally
                    {
                        Marshal.Release(folder);
                    }
                }
            }

            dialog.SetOptions(FOS_FORCEFILESYSTEM | FOS_PICKFOLDERS);

            var showResult = dialog.Show(hwnd);
            if (showResult == unchecked((int)0x800704C7))
            {
                return FileDialogOutcome.Cancelled;
            }
            if (showResult < 0)
            {
                Marshal.ThrowExceptionForHR(showResult);
            }

            dialog.GetResult(out var resultPtr);
            try
            {
                return FileDialogOutcome.Selected(GetPath(resultPtr));
            }
            finally
            {
                Marshal.Release(resultPtr);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(instance);
        }
    }

    private static string GetPath(IntPtr shellItemPtr)
    {
        var item = (IShellItem)Marshal.GetObjectForIUnknown(shellItemPtr);
        item.GetDisplayName(SIGDN_FILESYSPATH, out var namePtr);
        try
        {
            return Marshal.PtrToStringUni(namePtr) ?? "";
        }
        finally
        {
            if (namePtr != IntPtr.Zero)
            {
                CoTaskMemFree(namePtr);
            }
        }
    }

    /// <summary>把 "图片|*.png;*.jpg" 转成 COMDLG_FILTERSPEC 数组。</summary>
    private static ComdlgFilterSpec[] ParseFilter(string? filter)
    {
        var result = new List<ComdlgFilterSpec>();
        if (string.IsNullOrWhiteSpace(filter))
        {
            return Array.Empty<ComdlgFilterSpec>();
        }

        foreach (var segment in filter!.Split('|'))
        {
            var parts = segment.Split(';', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                continue;
            }

            var name = parts[0].Trim();
            var spec = string.Join(";", parts.Select(p =>
            {
                var token = p.Trim();
                return token.StartsWith('*') ? token : "*." + token.TrimStart('.');
            }));

            result.Add(new ComdlgFilterSpec { Name = name, Spec = spec });
        }

        return result.ToArray();
    }
}
