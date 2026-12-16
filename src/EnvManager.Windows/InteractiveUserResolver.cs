using System;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using EnvManager.Core.Environment;

namespace EnvManager.Windows;

/// <summary>
/// 识别当前控制台会话的交互用户。
/// 思路:程序以管理员(可能是另一账户)运行时,WindowsIdentity 拿到的是提权账户;
/// 真正的桌面用户通过"控制台会话中 explorer.exe 的属主"确定,再解析其 SID。
/// </summary>
public static class InteractiveUserResolver
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WTSGetActiveConsoleSessionId();

    private const uint NoConsoleSession = 0xFFFFFFFF;

    public static InteractiveUserResult Resolve()
    {
        string? processAccount = null;
        string? processSid = null;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            processAccount = identity.Name;
            processSid = identity.User?.Value;
        }
        catch (Exception ex)
        {
            return InteractiveUserResult.Failed($"无法读取进程账户: {ex.Message}");
        }

        uint sessionId = WTSGetActiveConsoleSessionId();

        // 控制台会话无桌面(锁屏服务会话等):回退用进程自身账户,并标记会话无效
        if (sessionId == NoConsoleSession)
        {
            return new InteractiveUserResult
            {
                Success = true,
                Account = processAccount,
                UserName = ExtractUser(processAccount),
                Domain = ExtractDomain(processAccount),
                Sid = processSid,
                SessionId = 0,
                ProcessAccount = processAccount,
                IsSameAsProcessUser = true,
                Error = "未检测到活动控制台会话,已回退为进程账户",
            };
        }

        try
        {
            var explorerOwner = FindConsoleExplorerOwner(sessionId);
            if (explorerOwner is null)
            {
                // explorer 未运行(罕见):回退进程账户
                return new InteractiveUserResult
                {
                    Success = true,
                    Account = processAccount,
                    UserName = ExtractUser(processAccount),
                    Domain = ExtractDomain(processAccount),
                    Sid = processSid,
                    SessionId = sessionId,
                    ProcessAccount = processAccount,
                    IsSameAsProcessUser = true,
                    Error = "未找到桌面 shell 进程,已回退为进程账户",
                };
            }

            var (domain, user) = explorerOwner.Value;
            var account = $"{domain}\\{user}";
            string? sid = null;
            try
            {
                var ntAccount = new NTAccount(domain, user);
                sid = ((SecurityIdentifier)ntAccount.Translate(typeof(SecurityIdentifier))).Value;
            }
            catch
            {
                // SID 解析失败:识别仍可用,但注册表根未知
            }

            return new InteractiveUserResult
            {
                Success = sid is not null,
                Account = account,
                UserName = user,
                Domain = domain,
                Sid = sid,
                SessionId = sessionId,
                ProcessAccount = processAccount,
                IsSameAsProcessUser = string.Equals(sid, processSid, StringComparison.OrdinalIgnoreCase),
                Error = sid is null ? "无法解析交互用户 SID" : null,
            };
        }
        catch (Exception ex)
        {
            return InteractiveUserResult.Failed($"识别交互用户失败: {ex.Message}", processAccount);
        }
    }

    /// <summary>返回与指定会话匹配的 explorer.exe 属主 (domain, user)。</summary>
    private static (string Domain, string User)? FindConsoleExplorerOwner(uint sessionId)
    {
        using var searcher = new ManagementObjectSearcher(
            "SELECT ProcessId, SessionId FROM Win32_Process WHERE Name='explorer.exe'");

        foreach (var obj in searcher.Get())
        {
            var procSession = Convert.ToUInt32(obj["SessionId"]);
            if (procSession != sessionId)
            {
                continue;
            }

            using var mo = new ManagementObject($"Win32_Process.Handle={obj["ProcessId"]}");
            using var outArgs = mo.InvokeMethod("GetOwner", null, null);
            var user = outArgs?["User"] as string;
            var domain = outArgs?["Domain"] as string;
            if (!string.IsNullOrEmpty(user))
            {
                return (domain ?? ".", user!);
            }
        }

        return null;
    }

    private static string ExtractUser(string? account)
    {
        if (account is null)
        {
            return "";
        }

        var i = account.LastIndexOf('\\');
        return i >= 0 ? account[(i + 1)..] : account;
    }

    private static string ExtractDomain(string? account)
    {
        if (account is null)
        {
            return "";
        }

        var i = account.LastIndexOf('\\');
        return i >= 0 ? account[..i] : "";
    }
}
