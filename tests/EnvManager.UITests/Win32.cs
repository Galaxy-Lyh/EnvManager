using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace EnvManager.UITests;

/// <summary>原生 Win32 窗口操作:UIA 桌面级枚举在目标线程处于模态循环时可能永久阻塞,
/// 凡是需要跨进程找对话框/关对话框的场景一律走这里(带超时,不会挂死)。</summary>
internal static class Win32
{
    private const uint WM_CLOSE = 0x0010;
    private const uint SMTO_ABORTIFHUNG = 0x0002;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
        uint flags, uint timeoutMs, out IntPtr result);

    /// <summary>查找指定进程的可见顶层窗口标题(按标题精确匹配)。</summary>
    public static IntPtr FindVisibleWindow(uint processId, string title)
    {
        var found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h))
            {
                return true;
            }

            GetWindowThreadProcessId(h, out var pid);
            if (pid != processId)
            {
                return true;
            }

            var sb = new StringBuilder(512);
            GetWindowTextW(h, sb, 512);
            if (sb.ToString() == title)
            {
                found = h;
                return false;
            }

            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>列出指定进程全部可见顶层窗口的标题。</summary>
    public static List<string> VisibleWindowTitles(uint processId)
    {
        var list = new List<string>();
        EnumWindows((h, _) =>
        {
            if (IsWindowVisible(h))
            {
                GetWindowThreadProcessId(h, out var pid);
                if (pid == processId)
                {
                    var sb = new StringBuilder(512);
                    GetWindowTextW(h, sb, 512);
                    if (sb.Length > 0)
                    {
                        list.Add(sb.ToString());
                    }
                }
            }

            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>向窗口发送 WM_CLOSE(带 3 秒超时,目标挂起也不会阻塞调用方)。</summary>
    public static bool CloseWindow(IntPtr hWnd)
    {
        var r = SendMessageTimeout(hWnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero,
            SMTO_ABORTIFHUNG, 3000, out _);
        return r != IntPtr.Zero;
    }
}
