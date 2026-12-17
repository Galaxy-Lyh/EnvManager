using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using EnvManager.Core.Environment;
using EnvManager.Core.Tools;
using EnvManager.Windows;

namespace EnvManager.App.Services;

/// <summary>检测/版本页共用的环境快照与检测上下文。</summary>
public sealed class ToolEnvSnapshot
{
    public required ToolDetectionContext Ctx { get; init; }
    public required IReadOnlyList<EnvVarEntry> SystemEntries { get; init; }
    public required IReadOnlyList<EnvVarEntry> UserEntries { get; init; }

    public EnvVarEntry? UserPath => UserEntries.FirstOrDefault(e =>
        e.Name.Equals("Path", StringComparison.OrdinalIgnoreCase));

    public EnvVarEntry? SystemPath => SystemEntries.FirstOrDefault(e =>
        e.Name.Equals("Path", StringComparison.OrdinalIgnoreCase));

    public string? UserVar(string name) => UserEntries
        .FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.RawValue;

    public string? SystemVar(string name) => SystemEntries
        .FirstOrDefault(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.RawValue;
}

public static class ToolContextFactory
{
    public static async Task<ToolEnvSnapshot> CreateAsync(
        InteractiveUserResult user, IEnvironmentRepository repository)
    {
        var sys = await Task.Run(repository.ReadSystemVariables);
        IReadOnlyList<EnvVarEntry> usr = user.Success && user.Sid is not null
            ? await Task.Run(() => repository.ReadUserVariables(user.Sid))
            : [];

        var sysVars = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in sys)
        {
            sysVars[e.Name] = e.RawValue;
        }

        var usrVars = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in usr)
        {
            usrVars[e.Name] = e.RawValue;
        }

        // 生效值:用户覆盖系统
        Func<string, string?> lookup = name =>
            usrVars.TryGetValue(name, out var u) ? u : sysVars.GetValueOrDefault(name);

        var roots = new List<string>();
        foreach (var folder in new[]
                 {
                     System.Environment.SpecialFolder.ProgramFiles,
                     System.Environment.SpecialFolder.ProgramFilesX86,
                     System.Environment.SpecialFolder.LocalApplicationData,
                 })
        {
            var p = System.Environment.GetFolderPath(folder);
            if (folder == System.Environment.SpecialFolder.LocalApplicationData)
            {
                p = string.IsNullOrEmpty(p) ? "" : Path.Combine(p, "Programs");
            }

            if (!string.IsNullOrEmpty(p) && !roots.Contains(p, StringComparer.OrdinalIgnoreCase))
            {
                roots.Add(p);
            }
        }

        // 应用内下载安装的受管工具目录(新装落 Program Files,旧 ProgramData 根兼容扫描)
        foreach (var toolsRoot in new[] { ManagedPaths.ToolsRoot, ManagedPaths.LegacyToolsRoot })
        {
            if (!roots.Contains(toolsRoot, StringComparer.OrdinalIgnoreCase))
            {
                roots.Add(toolsRoot);
            }
        }

        var pathDirs = ToolDetectionContext.BuildPathDirs(
            PathParser.Split(sysVars.GetValueOrDefault("Path")),
            PathParser.Split(usrVars.GetValueOrDefault("Path")),
            lookup);

        // 子进程环境:注册表生效值(用户覆盖系统);PATH 用展开后的生效目录,
        // 避免应用进程继承了启动前的旧环境导致 mvn.cmd 等误报失败
        var childEnv = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in sys)
        {
            childEnv[e.Name] = e.RawValue;
        }

        foreach (var e in usr)
        {
            childEnv[e.Name] = e.RawValue;
        }

        childEnv.Remove("Path");
        childEnv["PATH"] = string.Join(";", pathDirs);

        var ctx = new ToolDetectionContext
        {
            LookupVar = lookup,
            PathDirs = pathDirs,
            Fs = new FileSystemProbe(),
            Runner = new ProcessRunner(),
            CommonRoots = roots,
            UninstallProbe = UninstallRegistryScanner.Scan,
            ChildEnv = childEnv,
        };

        return new ToolEnvSnapshot { Ctx = ctx, SystemEntries = sys, UserEntries = usr };
    }
}
