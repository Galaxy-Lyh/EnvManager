using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace EnvManager.App.Services;

/// <summary>
/// 经典 Win32 文件夹选择(SHBrowseForFolder):树形浏览 + 编辑框 + 新建文件夹,
/// 与安装程序"选择目录"体验一致;替代自绘树对话框(盘符下展不开子目录)。
/// </summary>
public static class ShellFolderPicker
{
    private const uint BifReturnOnlyFsDirs = 0x00000001;
    private const uint BifEditBox = 0x00000010;
    private const uint BifValidate = 0x00000020;
    private const uint BifNewDialogStyle = 0x00000040;
    private const uint BifUseNewUi = BifNewDialogStyle | BifEditBox;
    private const int BffmInitialized = 1;
    private const int BffmValidateFailedW = 4;
    private const int BffmSetSelectionW = 0x667; // WM_USER + 103

    /// <summary>返回选中的文件夹路径;用户取消或失败返回 null。</summary>
    public static string? Pick(string title, string? initialPath = null, Window? owner = null)
    {
        var hwnd = IntPtr.Zero;
        try
        {
            var main = owner ?? System.Windows.Application.Current?.MainWindow;
            if (main is not null)
            {
                hwnd = new WindowInteropHelper(main).Handle;
            }
        }
        catch (Exception)
        {
            // 拿不到句柄时仍可无主窗口弹出
        }

        BrowseCallbackProc? callback = null;
        if (!string.IsNullOrWhiteSpace(initialPath))
        {
            var init = initialPath!;
            callback = (h, msg, lp, _) => msg switch
            {
                BffmInitialized => (int)SendMessageW(h, BffmSetSelectionW, new IntPtr(1), init),
                BffmValidateFailedW => 1, // 输入路径无效时保持对话框打开
                _ => 0,
            };
        }

        // 全 blittable 布局:字符串/回调手动转原生指针,杜绝任何 marshal 兼容性问题
        var displayBuf = Marshal.AllocHGlobal(260 * sizeof(char));
        var titleBuf = Marshal.StringToHGlobalUni(title ?? "");
        IntPtr cbPtr = callback is null ? IntPtr.Zero : Marshal.GetFunctionPointerForDelegate(callback);
        IntPtr pidl;
        try
        {
            var bi = new BrowseInfo
            {
                HwndOwner = hwnd,
                PidlRoot = IntPtr.Zero,
                DisplayName = displayBuf,
                Title = titleBuf,
                Flags = BifReturnOnlyFsDirs | BifUseNewUi | BifValidate,
                Callback = cbPtr,
                LParam = IntPtr.Zero,
            };

            pidl = SHBrowseForFolder(ref bi);
        }
        finally
        {
            GC.KeepAlive(callback);
            Marshal.FreeHGlobal(displayBuf);
            Marshal.FreeHGlobal(titleBuf);
        }

        if (pidl == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var sb = new StringBuilder(4096);
            return SHGetPathFromIDList(pidl, sb) ? sb.ToString() : null;
        }
        finally
        {
            CoTaskMemFree(pidl);
        }
    }

    private delegate int BrowseCallbackProc(IntPtr hwnd, int msg, IntPtr lParam, IntPtr lpData);

    [StructLayout(LayoutKind.Sequential)]
    private struct BrowseInfo
    {
        public IntPtr HwndOwner;
        public IntPtr PidlRoot;
        public IntPtr DisplayName;
        public IntPtr Title;
        public uint Flags;
        public IntPtr Callback;
        public IntPtr LParam;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHBrowseForFolder(ref BrowseInfo bi);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SHGetPathFromIDList(IntPtr pidl, StringBuilder path);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr pv);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageW(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
}
