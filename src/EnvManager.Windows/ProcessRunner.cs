using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using EnvManager.Core.Tools;

namespace EnvManager.Windows;

/// <summary>
/// 进程执行(5.4 命令执行安全):
/// 捕获 stdout+stderr(java -version 输出在 stderr);超时杀整棵进程树;
/// .cmd/.bat 批处理入口走受控 cmd.exe /d /s /c;输出限长防止异常程序撑爆内存。
/// </summary>
public sealed class ProcessRunner : IProcessRunner
{
    /// <summary>单流最大读取字符数,超出截断。</summary>
    private const int MaxOutputChars = 256 * 1024;

    public ProcessResult Run(string fileName, IReadOnlyList<string> args, int timeoutMs,
        IReadOnlyDictionary<string, string?>? env = null)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };

            var isBatch = fileName.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                          || fileName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
            if (isBatch)
            {
                // cmd.exe 不识别 .NET ArgumentList 的 \" 转义(会把反斜杠+引号原样当作命令名,
                // 报"不是内部或外部命令")。必须用原始 Arguments 字符串,并借助 /s 让 cmd
                // 剥掉最外层一对引号,内层引号路径才能被正确解析;参数各自加引号避免 & ^ % 被解释。
                var cmdLine = new StringBuilder().Append('"').Append(fileName).Append('"');
                foreach (var a in args)
                {
                    cmdLine.Append(' ').Append('"').Append(a).Append('"');
                }

                psi.FileName = Path.Combine(
                    System.Environment.GetFolderPath(System.Environment.SpecialFolder.System), "cmd.exe");
                psi.Arguments = "/d /s /c \"" + cmdLine + "\"";
            }
            else
            {
                psi.FileName = fileName;
                foreach (var a in args)
                {
                    psi.ArgumentList.Add(a);
                }
            }

            if (env is not null)
            {
                foreach (var kv in env)
                {
                    if (kv.Value is null)
                    {
                        psi.Environment.Remove(kv.Key);
                    }
                    else
                    {
                        psi.Environment[kv.Key] = kv.Value;
                    }
                }
            }

            // 工作目录固定为程序所在目录,避免继承当前目录造成意外解析
            var dir = Path.GetDirectoryName(fileName);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                psi.WorkingDirectory = dir;
            }

            using var p = Process.Start(psi);
            if (p is null)
            {
                return new ProcessResult(false, null, "", "Process.Start returned null");
            }

            var outTask = ReadLimitedAsync(p.StandardOutput);
            var errTask = ReadLimitedAsync(p.StandardError);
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

                return new ProcessResult(true, null, Await(outTask), Await(errTask));
            }

            p.WaitForExit(); // 冲刷异步读取
            return new ProcessResult(false, p.ExitCode, Await(outTask), Await(errTask));
        }
        catch (Exception ex)
        {
            return new ProcessResult(false, null, "", ex.Message);
        }
    }

    private static async Task<string> ReadLimitedAsync(StreamReader reader)
    {
        var sb = new StringBuilder();
        var buf = new char[4096];
        int n;
        while ((n = await reader.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false)) > 0)
        {
            if (sb.Length < MaxOutputChars)
            {
                sb.Append(buf, 0, Math.Min(n, MaxOutputChars - sb.Length));
            }
        }

        if (sb.Length == MaxOutputChars)
        {
            sb.Append(" …[truncated]");
        }

        return sb.ToString();
    }

    private static string Await(Task<string> t)
    {
        try
        {
            return t.Wait(2000) ? t.Result : "";
        }
        catch (Exception)
        {
            return "";
        }
    }
}
