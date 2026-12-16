using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using EnvManager.Core.Update;

namespace EnvManager.Core.RuntimeStacks;

/// <summary>
/// .NET 本地检测(24.2):以 shared/sdk 目录为准,不联网;
/// dotnet --list-runtimes / --list-sdks 仅作辅助证据,失败不报错。
/// </summary>
public static class DotNetDetector
{
    private static readonly (string Manifest, RuntimeKind Kind, string IdPrefix)[] SharedComponents =
    [
        ("Microsoft.WindowsDesktop.App", RuntimeKind.DotNetDesktop, "dotnet-desktop"),
        ("Microsoft.NETCore.App", RuntimeKind.DotNetRuntime, "dotnet-runtime"),
        ("Microsoft.AspNetCore.App", RuntimeKind.AspNetCore, "aspnetcore"),
    ];

    private static readonly Regex ListLine = new(
        @"^(?<name>\S+)\s+(?<ver>\S+)\s*\[(?<path>.*)\]\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SdkLine = new(
        @"^(?<ver>\S+)\s*\[(?<path>.*)\]\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>检测本机 .NET 运行时与 SDK,每个主版本线×组件×架构一条。</summary>
    public static List<RuntimeProduct> Detect(RuntimeDetectionContext ctx)
    {
        var rows = new List<RuntimeProduct>();
        CollectRoot(ctx, ctx.DotnetRootX64, RuntimeArch.X64, rows);
        if (!string.IsNullOrWhiteSpace(ctx.DotnetRootX86))
        {
            CollectRoot(ctx, ctx.DotnetRootX86!, RuntimeArch.X86, rows);
        }

        return rows;
    }

    private static void CollectRoot(
        RuntimeDetectionContext ctx, string root, RuntimeArch arch, List<RuntimeProduct> rows)
    {
        var sharedRoot = Path.Combine(root, "shared");
        foreach (var (manifest, kind, idPrefix) in SharedComponents)
        {
            var dir = Path.Combine(sharedRoot, manifest);
            foreach (var (line, best) in GroupLines(ctx.Fs.ListDirectories(dir)))
            {
                rows.Add(new RuntimeProduct
                {
                    Id = $"{idPrefix}-{line}-{Suffix(arch)}",
                    DisplayName = $"{manifest} {best}",
                    Version = best,
                    Kind = kind,
                    Architecture = arch,
                    Status = RuntimeDetectionStatus.Installed,
                    InstalledVersion = best,
                    InstallLocation = dir,
                    Evidence = [$"目录: {dir}\\{best}"],
                });
            }
        }

        var sdkDir = Path.Combine(root, "sdk");
        foreach (var (line, best) in GroupLines(ctx.Fs.ListDirectories(sdkDir)))
        {
            rows.Add(new RuntimeProduct
            {
                Id = $"sdk-{line}-{Suffix(arch)}",
                DisplayName = $"dotnet SDK {best}",
                Version = best,
                Kind = RuntimeKind.DotNetSdk,
                Architecture = arch,
                Status = RuntimeDetectionStatus.Installed,
                InstalledVersion = best,
                InstallLocation = sdkDir,
                Evidence = [$"目录: {sdkDir}\\{best}"],
            });
        }

        AppendListEvidence(ctx, root, arch, rows);
    }

    /// <summary>按主版本线(如 10.0)分组取最高补丁版本;无法解析的目录名忽略。</summary>
    private static IEnumerable<(string Line, string Best)> GroupLines(IReadOnlyList<string> dirs)
    {
        var byLine = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var full in dirs)
        {
            var name = Path.GetFileName(full.TrimEnd('\\', '/'));
            var line = VersionLine(name);
            if (line is null)
            {
                continue;
            }

            if (!byLine.TryGetValue(line, out var cur) || Semver.Compare(name, cur) > 0)
            {
                byLine[line] = name;
            }
        }

        return byLine.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => (kv.Key, kv.Value));
    }

    /// <summary>"10.0.1" / "10.0.100-preview.3" → "10.0";无效版本名返回 null。</summary>
    internal static string? VersionLine(string version)
    {
        var core = version;
        var cut = core.IndexOfAny(['-', '+']);
        if (cut >= 0)
        {
            core = core[..cut];
        }

        var parts = core.Split('.');
        if (parts.Length < 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out _)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            return null;
        }

        return $"{parts[0]}.{parts[1]}";
    }

    private static string Suffix(RuntimeArch arch) => arch == RuntimeArch.X64 ? "x64" : "x86";

    /// <summary>用 dotnet.exe 的列表命令补充证据;不存在或失败静默跳过。</summary>
    private static void AppendListEvidence(
        RuntimeDetectionContext ctx, string root, RuntimeArch arch, List<RuntimeProduct> rows)
    {
        var exe = Path.Combine(root, "dotnet.exe");
        if (!ctx.Fs.FileExists(exe))
        {
            return;
        }

        var evidence = new List<(string Source, string Product, string Version)>();
        foreach (var (arg, source) in new[]
                 {
                     ("--list-runtimes", "dotnet --list-runtimes"),
                     ("--list-sdks", "dotnet --list-sdks"),
                 })
        {
            var res = ctx.Runner.Run(exe, [arg], RuntimeDetectionContext.RunTimeoutMs);
            if (!res.Success)
            {
                continue;
            }

            foreach (var (product, version, _) in ParseListRuntimes(res.StdOut))
            {
                evidence.Add((source, product, version));
            }
        }

        if (evidence.Count == 0)
        {
            return;
        }

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Architecture != arch)
            {
                continue;
            }

            var line = VersionLine(row.Version);
            var hit = evidence.FirstOrDefault(e => Matches(e.Product, row.Kind)
                                                  && VersionLine(e.Version) == line);
            if (hit.Source is not null && !row.Evidence.Contains(hit.Source))
            {
                rows[i] = row with
                {
                    Evidence =
                    [
                        .. row.Evidence,
                        $"{hit.Source}: {hit.Product} {hit.Version}",
                    ],
                };
            }
        }
    }

    private static bool Matches(string listProduct, RuntimeKind kind) => kind switch
    {
        RuntimeKind.DotNetDesktop => listProduct.Equals("Microsoft.WindowsDesktop.App", StringComparison.OrdinalIgnoreCase),
        RuntimeKind.DotNetRuntime => listProduct.Equals("Microsoft.NETCore.App", StringComparison.OrdinalIgnoreCase),
        RuntimeKind.AspNetCore => listProduct.Equals("Microsoft.AspNetCore.App", StringComparison.OrdinalIgnoreCase),
        RuntimeKind.DotNetSdk => listProduct.Equals("SDK", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    /// <summary>
    /// 解析 --list-runtimes / --list-sdks 输出。
    /// 行格式:"Microsoft.WindowsDesktop.App 10.0.1 [C:\Program Files\dotnet\shared\...]" 或 "10.0.100 [C:\...\sdk]"
    /// (SDK 行的 product 归一为 "SDK")。
    /// </summary>
    public static List<(string product, string version, string path)> ParseListRuntimes(string output)
    {
        var result = new List<(string, string, string)>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return result;
        }

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            var m = ListLine.Match(line);
            if (m.Success)
            {
                result.Add((m.Groups["name"].Value, m.Groups["ver"].Value, m.Groups["path"].Value));
                continue;
            }

            var sdk = SdkLine.Match(line);
            if (sdk.Success)
            {
                result.Add(("SDK", sdk.Groups["ver"].Value, sdk.Groups["path"].Value));
            }
        }

        return result;
    }
}
