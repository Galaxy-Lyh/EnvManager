using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using EnvManager.Core.Update;

namespace EnvManager.Core.RuntimeStacks;

/// <summary>某 .NET 主版本线(release metadata)的最新发布信息。</summary>
public sealed record DotNetChannelRelease(
    string Channel,
    string LatestVersion,
    RuntimeSupportPhase Phase,
    string? EolDate,
    RuntimePackage? DesktopX64,
    RuntimePackage? DesktopX86,
    RuntimePackage? AspNetX64,
    RuntimePackage? RuntimeX64,
    RuntimePackage? SdkX64);

/// <summary>
/// 官方 release metadata 解析(24.4):纯解析不联网,损坏返回 null 不抛。
/// 主源 https://builds.dotnet.microsoft.com/dotnet/release-metadata/{channel}/releases.json;
/// azureedge 为旧 CDN(可能返回过期缓存),仅作回退。
/// </summary>
public static class DotNetCatalog
{
    /// <summary>纳入检测的 .NET 主版本线,按新→旧排列。</summary>
    public static readonly string[] Channels = ["10.0", "9.0", "8.0", "7.0", "6.0", "5.0"];

    /// <summary>元数据拉不到时的兜底生命周期(24.4)。</summary>
    public static readonly IReadOnlyDictionary<string, (RuntimeSupportPhase Phase, string? EolDate)> FallbackLifecycle =
        new Dictionary<string, (RuntimeSupportPhase, string?)>(StringComparer.OrdinalIgnoreCase)
        {
            ["10.0"] = (RuntimeSupportPhase.Supported, "2028-11-14"),
            ["9.0"] = (RuntimeSupportPhase.Eol, "2026-11-10"),
            ["8.0"] = (RuntimeSupportPhase.Eol, "2026-11-10"),
            ["7.0"] = (RuntimeSupportPhase.Eol, "2024-05-14"),
            ["6.0"] = (RuntimeSupportPhase.Eol, "2024-11-12"),
            ["5.0"] = (RuntimeSupportPhase.Eol, "2022-05-10"),
        };

    public static string MetadataUrl(string channel) =>
        $"https://builds.dotnet.microsoft.com/dotnet/release-metadata/{channel.Trim().Trim('/')}/releases.json";

    /// <summary>旧 CDN 回退源(主源不可达时尝试;数据可能滞后)。</summary>
    public static string MetadataUrlFallback(string channel) =>
        $"https://dotnetcli.azureedge.net/dotnet/release-metadata/{channel.Trim().Trim('/')}/releases.json";

    /// <summary>解析 releases.json 的指定 channel;JSON 损坏/结构不符返回 null。</summary>
    public static DotNetChannelRelease? Parse(string channel, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!root.TryGetProperty("releases", out var releases)
                || releases.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var latest = releases.EnumerateArray()
                .FirstOrDefault(r => r.ValueKind == JsonValueKind.Object);
            if (latest.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var version = GetString(latest, "version") ?? GetString(root, "latest-release");
            if (string.IsNullOrWhiteSpace(version))
            {
                return null;
            }

            var (phase, eolDate) = ParseLifecycle(channel, latest);
            return new DotNetChannelRelease(
                channel,
                version!,
                phase,
                eolDate,
                BuildPackage(channel, "dotnet-desktop", RuntimeKind.DotNetDesktop, RuntimeArch.X64,
                    latest, "desktop", "windowsdesktop"),
                BuildPackage(channel, "dotnet-desktop", RuntimeKind.DotNetDesktop, RuntimeArch.X86,
                    latest, "desktop", "windowsdesktop"),
                BuildPackage(channel, "aspnetcore", RuntimeKind.AspNetCore, RuntimeArch.X64,
                    latest, "aspnetcore_runtime", "aspnetcore-runtime", "aspnetcore"),
                BuildPackage(channel, "dotnet-runtime", RuntimeKind.DotNetRuntime, RuntimeArch.X64,
                    latest, "runtime", "dotnet-runtime"),
                BuildPackage(channel, "sdk", RuntimeKind.DotNetSdk, RuntimeArch.X64,
                    latest, "sdk", "dotnet-sdk"));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static (RuntimeSupportPhase, string?) ParseLifecycle(string channel, JsonElement release)
    {
        if (release.TryGetProperty("lifecycle", out var lc) && lc.ValueKind == JsonValueKind.Object)
        {
            var phaseRaw = GetString(lc, "support-phase");
            var eol = GetString(lc, "eol-date");
            var phase = phaseRaw?.ToLowerInvariant() switch
            {
                "lts" or "sts" => RuntimeSupportPhase.Supported,
                "eol" => RuntimeSupportPhase.Eol,
                _ => RuntimeSupportPhase.Unknown,
            };
            if (phase != RuntimeSupportPhase.Unknown)
            {
                return (phase, eol);
            }
        }

        return FallbackLifecycle.TryGetValue(channel, out var fb)
            ? fb
            : (RuntimeSupportPhase.Unknown, null);
    }

    /// <summary>从 release 的某组件节里挑 win 安装器文件,按文件名判断架构。</summary>
    private static RuntimePackage? BuildPackage(
        string channel, string idPrefix, RuntimeKind kind, RuntimeArch arch,
        JsonElement release, params string[] componentKeys)
    {
        JsonElement comp = default;
        var found = false;
        foreach (var key in componentKeys)
        {
            if (release.TryGetProperty(key, out var candidate) && candidate.ValueKind == JsonValueKind.Object)
            {
                comp = candidate;
                found = true;
                break;
            }
        }

        if (!found)
        {
            return null;
        }

        var archToken = arch == RuntimeArch.X64 ? "-x64" : "-x86";
        if (comp.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in files.EnumerateArray())
            {
                if (f.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var name = GetString(f, "name");
                var url = GetString(f, "url");
                if (name is null || url is null
                    || !name.Contains("win", StringComparison.OrdinalIgnoreCase)
                    || !name.Contains(archToken, StringComparison.OrdinalIgnoreCase)
                    || !IsInstaller(name, f))
                {
                    continue;
                }

                long? size = f.TryGetProperty("size", out var s) && s.TryGetInt64(out var sv) && sv > 0 ? sv : null;
                return new RuntimePackage
                {
                    ProductId = $"{idPrefix}-{channel}-{(arch == RuntimeArch.X64 ? "x64" : "x86")}",
                    DisplayName = name,
                    Arch = arch,
                    Kind = kind,
                    Url = url,
                    FileName = name,
                    ExpectedHashBase64 = GetString(f, "hash"),
                    HashAlgo = "sha512",
                    SizeBytes = size,
                    Arguments = ["/install", "/quiet", "/norestart", "/log", "{log}"],
                };
            }
        }

        return null;
    }

    private static bool IsInstaller(string name, JsonElement file)
    {
        var type = GetString(file, "type");
        if (!string.IsNullOrEmpty(type))
        {
            return type!.Equals("exe", StringComparison.OrdinalIgnoreCase)
                   || type!.Equals("msi", StringComparison.OrdinalIgnoreCase)
                   || type!.Equals("burn", StringComparison.OrdinalIgnoreCase);
        }

        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase);
    }

    private static string? GetString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>
    /// 合并检测结果与目录信息(24.2 状态机):
    /// 已装且最新→Installed;已装落后→UpdateAvailable(带包);未装→NotInstalled(带包);
    /// EOL 未装→EndOfSupport(不带包);已装 EOL→Installed 且 SupportPhase=Eol。
    /// </summary>
    public static List<(RuntimeProduct Product, RuntimePackage? Package)> BuildDotNetRows(
        IReadOnlyList<RuntimeProduct> detected,
        IReadOnlyDictionary<string, DotNetChannelRelease?> catalogByChannel)
    {
        var rows = new List<(RuntimeProduct, RuntimePackage?)>();
        var consumed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var channel in Channels)
        {
            catalogByChannel.TryGetValue(channel, out var catalog);
            foreach (var slot in Slots)
            {
                var id = $"{slot.IdPrefix}-{channel}-{(slot.Arch == RuntimeArch.X64 ? "x64" : "x86")}";
                var det = detected.FirstOrDefault(d => d.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (det is not null)
                {
                    consumed.Add(id);
                    var phase = catalog?.Phase ?? det.SupportPhase;
                    var pkg = (RuntimePackage?)null;
                    var status = det.Status;
                    // 已装 EOL 保持 Installed(官方不再发新版,不提示可更新)
                    if (catalog is not null
                        && catalog.Phase != RuntimeSupportPhase.Eol
                        && Semver.Compare(det.InstalledVersion ?? det.Version, catalog.LatestVersion) < 0)
                    {
                        status = RuntimeDetectionStatus.UpdateAvailable;
                        pkg = slot.Select(catalog);
                    }

                    rows.Add((det with { SupportPhase = phase, Status = status }, pkg));
                    continue;
                }

                if (catalog is null)
                {
                    continue;
                }

                var eol = catalog.Phase == RuntimeSupportPhase.Eol;
                var product = new RuntimeProduct
                {
                    Id = id,
                    DisplayName = $"{slot.Manifest} {catalog.LatestVersion}",
                    Version = catalog.LatestVersion,
                    Kind = slot.Kind,
                    Architecture = slot.Arch,
                    SupportPhase = catalog.Phase,
                    Status = eol ? RuntimeDetectionStatus.EndOfSupport : RuntimeDetectionStatus.NotInstalled,
                    Evidence = ["release-metadata"],
                };
                rows.Add((product, eol ? null : slot.Select(catalog)));
            }
        }

        // 目录未覆盖到的检测行(如 x86 SDK)原样保留
        foreach (var det in detected)
        {
            if (!consumed.Contains(det.Id))
            {
                rows.Add((det, null));
            }
        }

        return rows;
    }

    private sealed record Slot(
        string IdPrefix,
        RuntimeKind Kind,
        RuntimeArch Arch,
        string Manifest,
        Func<DotNetChannelRelease, RuntimePackage?> Select);

    private static readonly Slot[] Slots =
    [
        new("dotnet-desktop", RuntimeKind.DotNetDesktop, RuntimeArch.X64, "Microsoft.WindowsDesktop.App", r => r.DesktopX64),
        new("dotnet-desktop", RuntimeKind.DotNetDesktop, RuntimeArch.X86, "Microsoft.WindowsDesktop.App", r => r.DesktopX86),
        new("aspnetcore", RuntimeKind.AspNetCore, RuntimeArch.X64, "Microsoft.AspNetCore.App", r => r.AspNetX64),
        new("dotnet-runtime", RuntimeKind.DotNetRuntime, RuntimeArch.X64, "Microsoft.NETCore.App", r => r.RuntimeX64),
        new("sdk", RuntimeKind.DotNetSdk, RuntimeArch.X64, "dotnet SDK", r => r.SdkX64),
    ];
}
