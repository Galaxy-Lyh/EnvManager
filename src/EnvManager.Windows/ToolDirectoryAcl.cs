using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace EnvManager.Windows;

/// <summary>
/// 受管工具目录 ACL:SYSTEM/Administrators 完全控制,Users 只读+执行,
/// 防止普通用户篡改被系统级 Path 引用的可执行文件。
/// </summary>
public static class ToolDirectoryAcl
{
    /// <summary>对目录及其后继承的新文件重设 ACL;失败返回错误信息(不抛)。</summary>
    public static string? TryApply(string toolsRoot)
    {
        try
        {
            if (!Directory.Exists(toolsRoot))
            {
                Directory.CreateDirectory(toolsRoot);
            }

            var dir = new DirectoryInfo(toolsRoot);
            DirectorySecurity security = dir.GetAccessControl(AccessControlSections.Access);
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.PurgeAccessRules(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null));
            security.PurgeAccessRules(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null));

            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                FileSystemRights.ReadAndExecute,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));

            dir.SetAccessControl(security);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
