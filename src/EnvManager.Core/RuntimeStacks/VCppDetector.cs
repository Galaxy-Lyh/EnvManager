using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using EnvManager.Core.Update;

namespace EnvManager.Core.RuntimeStacks;

/// <summary>
/// VC++ 运行库检测(24.3):主套件 2015-2022 以注册表卸载项为主、vcruntime140.dll 文件版本为辅;
/// x64 结果不能代表 x86。旧版 2005-2013 已装项从注册表识别,未装项提供微软下载中心安全更新版直链安装。
/// </summary>
public static class VCppDetector
{
    private const string MainDisplayName = "Microsoft Visual C++ 2015-2022 Redistributable";
    private static readonly string[] LegacyYears = ["2005", "2008", "2010", "2012", "2013"];

    /// <summary>把卸载条目分为 2015-2022 主套件与旧版套件(2005-2013)。</summary>
    public static (IReadOnlyList<VCppUninstallEntry> Current, IReadOnlyList<VCppUninstallEntry> Legacy)
        ParseUninstall(IReadOnlyList<VCppUninstallEntry> entries)
    {
        var current = new List<VCppUninstallEntry>();
        var legacy = new List<VCppUninstallEntry>();
        foreach (var e in entries)
        {
            if (!e.DisplayName.Contains("Visual C++", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (IsCurrent(e))
            {
                current.Add(e);
            }
            else if (LegacyYears.Any(y => e.DisplayName.Contains(y, StringComparison.Ordinal)))
            {
                legacy.Add(e);
            }
        }

        return (current, legacy);
    }

    /// <summary>名称含 2015-2022;或历史独立名称(2017/2019/2022)且 DisplayVersion 主版本 ≥ 14。</summary>
    private static bool IsCurrent(VCppUninstallEntry e)
    {
        if (e.DisplayName.Contains("2015-2022", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var historic = e.DisplayName.Contains("2017", StringComparison.Ordinal)
                       || e.DisplayName.Contains("2019", StringComparison.Ordinal)
                       || e.DisplayName.Contains("2022", StringComparison.Ordinal);
        return historic && MajorVersion(e.DisplayVersion) >= 14;
    }

    private static int MajorVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return -1;
        }

        var dot = version.IndexOf('.');
        var head = dot >= 0 ? version[..dot] : version;
        return int.TryParse(head, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : -1;
    }

    /// <summary>检测 VC++ 主套件(x64/x86)与已装旧版套件。</summary>
    public static List<RuntimeProduct> Detect(RuntimeDetectionContext ctx)
    {
        var entries = ctx.VcUninstallProbe?.Invoke() ?? [];
        var (current, legacy) = ParseUninstall(entries);
        var rows = new List<RuntimeProduct>();

        foreach (var (arch, sysDir) in new[]
                 {
                     (RuntimeArch.X64, ctx.System32),
                     (RuntimeArch.X86, ctx.SysWow64),
                 })
        {
            if (sysDir is null)
            {
                continue;
            }

            var archEntries = current.Where(e => e.Arch == arch).ToList();
            var evidence = archEntries
                .Select(e => $"注册表: {e.DisplayName}{(string.IsNullOrEmpty(e.DisplayVersion) ? "" : " " + e.DisplayVersion)}")
                .ToList();

            var registryVersion = MaxVersion(archEntries.Select(e => e.DisplayVersion));

            var dllPath = Path.Combine(sysDir, "vcruntime140.dll");
            var fileVersion = ctx.Fs.FileExists(dllPath) ? ctx.FileVersionProbe?.Invoke(dllPath) : null;
            if (fileVersion is not null)
            {
                evidence.Add($"vcruntime140.dll 文件版本: {fileVersion}");
            }

            var version = registryVersion ?? fileVersion;
            rows.Add(new RuntimeProduct
            {
                Id = $"vc2015-2022-{Suffix(arch)}",
                DisplayName = MainDisplayName,
                Version = version ?? "-",
                Kind = RuntimeKind.VCpp,
                Architecture = arch,
                Status = version is not null
                    ? RuntimeDetectionStatus.Installed
                    : RuntimeDetectionStatus.NotInstalled,
                InstalledVersion = version,
                InstallLocation = sysDir,
                Evidence = evidence,
            });
        }

        foreach (var year in LegacyYears)
        {
            foreach (var arch in new[] { RuntimeArch.X64, RuntimeArch.X86 })
            {
                var hits = legacy
                    .Where(e => e.Arch == arch && e.DisplayName.Contains(year, StringComparison.Ordinal))
                    .ToList();
                if (hits.Count == 0)
                {
                    continue;
                }

                var version = MaxVersion(hits.Select(e => e.DisplayVersion));

                rows.Add(new RuntimeProduct
                {
                    Id = $"vc{year}-{Suffix(arch)}",
                    DisplayName = $"Microsoft Visual C++ {year} Redistributable",
                    Version = version ?? "-",
                    Kind = RuntimeKind.VCppLegacy,
                    Architecture = arch,
                    Status = RuntimeDetectionStatus.Installed,
                    InstalledVersion = version,
                    Evidence = hits.Select(e => $"注册表: {e.DisplayName}").ToList(),
                });
            }
        }

        return rows;
    }

    private static string Suffix(RuntimeArch arch) => arch == RuntimeArch.X64 ? "x64" : "x86";

    /// <summary>取语义化版本最大者;全为空返回 null。</summary>
    private static string? MaxVersion(IEnumerable<string?> versions)
    {
        string? best = null;
        foreach (var v in versions)
        {
            if (string.IsNullOrWhiteSpace(v))
            {
                continue;
            }

            if (best is null || Semver.Compare(v, best) > 0)
            {
                best = v;
            }
        }

        return best;
    }

    /// <summary>
    /// 官方可再发行包固定链接(含 2005-2013 旧版 MFC 安全更新版,直链均经微软下载中心核实)。
    /// 文档 24.3:固定链接随版本更新,不得硬编码哈希——下载后记录实际哈希与签名。
    /// 旧版包文件名相同(vcredist_x86/x64),本地 FileName 按年份区分避免下载目录互相覆盖。
    /// </summary>
    public static IReadOnlyList<RuntimePackage> VCppPackages() =>
    [
        new RuntimePackage
        {
            ProductId = "vc2005-x64",
            DisplayName = "Microsoft Visual C++ 2005 Redistributable (x64)",
            Arch = RuntimeArch.X64,
            Kind = RuntimeKind.VCppLegacy,
            Url = "https://download.microsoft.com/download/8/b/4/8b42259f-5d70-43f4-ac2e-4b208fd8d66a/vcredist_x64.EXE",
            FileName = "vcredist2005_x64.exe",
            Arguments = ["/q"],
        },
        new RuntimePackage
        {
            ProductId = "vc2005-x86",
            DisplayName = "Microsoft Visual C++ 2005 Redistributable (x86)",
            Arch = RuntimeArch.X86,
            Kind = RuntimeKind.VCppLegacy,
            Url = "https://download.microsoft.com/download/8/b/4/8b42259f-5d70-43f4-ac2e-4b208fd8d66a/vcredist_x86.EXE",
            FileName = "vcredist2005_x86.exe",
            Arguments = ["/q"],
        },
        new RuntimePackage
        {
            ProductId = "vc2008-x64",
            DisplayName = "Microsoft Visual C++ 2008 Redistributable (x64)",
            Arch = RuntimeArch.X64,
            Kind = RuntimeKind.VCppLegacy,
            Url = "https://download.microsoft.com/download/5/d/8/5d8c65cb-c849-4025-8e95-c3966cafd8ae/vcredist_x64.exe",
            FileName = "vcredist2008_x64.exe",
            Arguments = ["/q"],
        },
        new RuntimePackage
        {
            ProductId = "vc2008-x86",
            DisplayName = "Microsoft Visual C++ 2008 Redistributable (x86)",
            Arch = RuntimeArch.X86,
            Kind = RuntimeKind.VCppLegacy,
            Url = "https://download.microsoft.com/download/5/d/8/5d8c65cb-c849-4025-8e95-c3966cafd8ae/vcredist_x86.exe",
            FileName = "vcredist2008_x86.exe",
            Arguments = ["/q"],
        },
        new RuntimePackage
        {
            ProductId = "vc2010-x64",
            DisplayName = "Microsoft Visual C++ 2010 Redistributable (x64)",
            Arch = RuntimeArch.X64,
            Kind = RuntimeKind.VCppLegacy,
            Url = "https://download.microsoft.com/download/1/6/b/16b06f60-3b20-4ff2-b699-5e9b7962f9ae/VSU_4/vcredist_x64.exe",
            FileName = "vcredist2010_x64.exe",
            Arguments = ["/quiet", "/norestart"],
        },
        new RuntimePackage
        {
            ProductId = "vc2010-x86",
            DisplayName = "Microsoft Visual C++ 2010 Redistributable (x86)",
            Arch = RuntimeArch.X86,
            Kind = RuntimeKind.VCppLegacy,
            Url = "https://download.microsoft.com/download/1/6/b/16b06f60-3b20-4ff2-b699-5e9b7962f9ae/VSU_4/vcredist_x86.exe",
            FileName = "vcredist2010_x86.exe",
            Arguments = ["/quiet", "/norestart"],
        },
        new RuntimePackage
        {
            ProductId = "vc2013-x64",
            DisplayName = "Microsoft Visual C++ 2013 Redistributable (x64)",
            Arch = RuntimeArch.X64,
            Kind = RuntimeKind.VCppLegacy,
            Url = "https://download.microsoft.com/download/2/e/6/2e61cfa4-993b-4dd4-91da-3737cd5cd6e3/vcredist_x64.exe",
            FileName = "vcredist2013_x64.exe",
            Arguments = ["/quiet", "/norestart"],
        },
        new RuntimePackage
        {
            ProductId = "vc2013-x86",
            DisplayName = "Microsoft Visual C++ 2013 Redistributable (x86)",
            Arch = RuntimeArch.X86,
            Kind = RuntimeKind.VCppLegacy,
            Url = "https://download.microsoft.com/download/2/e/6/2e61cfa4-993b-4dd4-91da-3737cd5cd6e3/vcredist_x86.exe",
            FileName = "vcredist2013_x86.exe",
            Arguments = ["/quiet", "/norestart"],
        },
        new RuntimePackage
        {
            ProductId = "vc2015-2022-x64",
            DisplayName = MainDisplayName + " (x64)",
            Arch = RuntimeArch.X64,
            Kind = RuntimeKind.VCpp,
            Url = "https://aka.ms/vc14/vc_redist.x64.exe",
            FileName = "vc_redist.x64.exe",
            Arguments = ["/install", "/quiet", "/norestart", "/log", "{log}"],
        },
        new RuntimePackage
        {
            ProductId = "vc2015-2022-x86",
            DisplayName = MainDisplayName + " (x86)",
            Arch = RuntimeArch.X86,
            Kind = RuntimeKind.VCpp,
            Url = "https://aka.ms/vc14/vc_redist.x86.exe",
            FileName = "vc_redist.x86.exe",
            Arguments = ["/install", "/quiet", "/norestart", "/log", "{log}"],
        },
    ];
}
