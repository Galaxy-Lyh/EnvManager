using System;
using System.Diagnostics;
using System.IO;

namespace EnvManager.Windows;

/// <summary>
/// 运行 dxdiag.exe /x 导出 XML 报告(24.5)。超时杀 dxdiag 是允许的(它不是 msiexec);
/// 读文本后删除临时文件;任何失败返回 null。
/// </summary>
public static class DxdiagRunner
{
    public static string? RunXml(int timeoutMs = 90000)
    {
        var tmp = Path.Combine(
            Path.GetTempPath(), $"em-dxdiag-{Guid.NewGuid():N}.xml");
        try
        {
            var systemDir = System.Environment.GetFolderPath(System.Environment.SpecialFolder.System);
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(systemDir, "dxdiag.exe"),
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("/x");
            psi.ArgumentList.Add(tmp);

            using var p = Process.Start(psi);
            if (p is null)
            {
                return null;
            }

            if (!p.WaitForExit(timeoutMs))
            {
                try
                {
                    p.Kill(entireProcessTree: true);
                }
                catch (Exception)
                {
                    // 已退出的竞态
                }

                return null;
            }

            if (!File.Exists(tmp))
            {
                return null;
            }

            var text = File.ReadAllText(tmp);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            try
            {
                if (File.Exists(tmp))
                {
                    File.Delete(tmp);
                }
            }
            catch (Exception)
            {
                // 尽力清理
            }
        }
    }
}
