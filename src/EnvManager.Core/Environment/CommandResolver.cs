using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace EnvManager.Core.Environment;

/// <summary>PATH 中一个能命中目标命令的目录。</summary>
public sealed record CommandHit
{
    public required EnvVarScope Scope { get; init; }
    public required int Index { get; init; }
    public required string EntryRaw { get; init; }
    public required string Directory { get; init; }
    public required string FilePath { get; init; }
}

public sealed record CommandResolution
{
    public required string Command { get; init; }
    public IReadOnlyList<CommandHit> Hits { get; init; } = [];

    /// <summary>命令实际执行的目录(第一个命中项);无命中为 null。</summary>
    public CommandHit? Winner => Hits.Count == 0 ? null : Hits[0];

    /// <summary>被更高优先级条目遮蔽的命中项。</summary>
    public IReadOnlyList<CommandHit> Shadowed => Hits.Count <= 1 ? [] : Hits.Skip(1).ToList();
}

/// <summary>检测到的第三方版本管理器。</summary>
public sealed record ManagerInfo(string Name, string Evidence);

/// <summary>
/// 命令优先级分析:按生效顺序(系统 → 用户,各自自上而下)遍历 PATH,
/// 找出所有存在 &lt;dir&gt;\&lt;command&gt;.(exe|cmd|bat) 的目录。第一个命中即实际执行,其余被遮蔽。
/// 未完全解析的条目跳过(无法可靠判断命中)。
/// </summary>
public static class CommandResolver
{
    private static readonly string[] Extensions = [".exe", ".cmd", ".bat"];

    public static CommandResolution Resolve(
        string command,
        IReadOnlyList<string> systemEntries,
        IReadOnlyList<string> userEntries,
        Func<string, string?> lookup,
        Func<string, bool> fileExists)
    {
        var name = NormalizeCommandName(command);
        var hits = new List<CommandHit>();

        void Pass(EnvVarScope scope, IReadOnlyList<string> entries)
        {
            for (var i = 0; i < entries.Count; i++)
            {
                var raw = entries[i];
                if (PathParser.IsBlank(raw))
                {
                    continue;
                }

                var exp = PathParser.Expand(raw, lookup);
                if (!exp.FullyExpanded)
                {
                    continue;
                }

                var dir = exp.Value.Trim().Trim('"').TrimEnd('\\');
                if (dir.Length == 0)
                {
                    continue;
                }

                foreach (var ext in Extensions)
                {
                    var file = dir + "\\" + name + ext;
                    if (fileExists(file))
                    {
                        hits.Add(new CommandHit
                        {
                            Scope = scope,
                            Index = i,
                            EntryRaw = raw,
                            Directory = dir,
                            FilePath = file,
                        });
                        break; // 同目录内 exe 优先于 cmd/bat
                    }
                }
            }
        }

        Pass(EnvVarScope.System, systemEntries);
        Pass(EnvVarScope.User, userEntries);
        return new CommandResolution { Command = name, Hits = hits };
    }

    /// <summary>检测第三方版本管理器(接管 PATH,手动修改可能被其覆盖)。</summary>
    public static List<ManagerInfo> DetectManagers(Func<string, string?> lookup, Func<string, bool> fileExists)
    {
        var result = new List<ManagerInfo>();

        var nvmHome = lookup("NVM_HOME");
        if (!string.IsNullOrWhiteSpace(nvmHome) && fileExists(nvmHome!.TrimEnd('\\') + "\\nvm.exe"))
        {
            var link = lookup("NVM_SYMLINK");
            result.Add(new ManagerInfo("nvm-windows",
                string.IsNullOrEmpty(link) ? nvmHome : $"{nvmHome} → {link}"));
        }

        var volta = lookup("VOLTA_HOME");
        if (!string.IsNullOrWhiteSpace(volta) && fileExists(volta!.TrimEnd('\\') + "\\bin\\volta.exe"))
        {
            result.Add(new ManagerInfo("Volta", volta));
        }

        return result;
    }

    private static string NormalizeCommandName(string command)
    {
        var s = command.Trim();
        foreach (var ext in Extensions)
        {
            if (s.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                s = s[..^ext.Length];
                break;
            }
        }

        // 用户粘贴了完整路径时只取文件名
        return Path.GetFileName(s);
    }
}
