using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace EnvManager.Core.Install;

/// <summary>
/// 下载候选源:用户选的主源失败后按序回退(官方 ↔ 国内镜像 ↔ 归档),
/// 全部候选仅替换传输地址,校验哈希仍来自官方元数据。
/// </summary>
public static class DownloadSources
{
    public const string NodeOfficialBase = "https://nodejs.org/dist/";
    public const string NodeCnBase = "https://cdn.npmmirror.com/binaries/node/";
    public const string MavenOfficialBase = "https://dlcdn.apache.org/maven/maven-3/";
    public const string MavenCnBase = "https://mirrors.tuna.tsinghua.edu.cn/apache/maven/maven-3/";
    public const string MavenArchiveBase = "https://archive.apache.org/dist/maven/maven-3/";
    public const string DotNetBuildsBase = "https://builds.dotnet.microsoft.com/dotnet/";
    public const string DotNetHwBase = "https://mirrors.huaweicloud.com/dotnet/";

    private static readonly Regex AdoptiumGithub = new(
        @"^https://github\.com/adoptium/temurin(\d+)-binaries/releases/download/[^/]+/(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>主源 URL → 去重后的候选下载 URL 列表(主源在最前)。</summary>
    public static List<string> Build(string primaryUrl)
    {
        var list = new List<string>();
        void Add(string? u)
        {
            if (!string.IsNullOrEmpty(u) && !list.Contains(u, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(u);
            }
        }

        Add(primaryUrl);
        if (string.IsNullOrEmpty(primaryUrl))
        {
            return list;
        }

        // Temurin GitHub 发行 → 清华 Adoptium 镜像(目录布局按主版本号)
        var m = AdoptiumGithub.Match(primaryUrl);
        if (m.Success)
        {
            Add($"https://mirrors.tuna.tsinghua.edu.cn/Adoptium/{m.Groups[1].Value}/jdk/x64/windows/{m.Groups[2].Value}");
        }

        // node / maven:官方基址 ↔ 国内镜像基址前缀互换
        foreach (var (official, alternates) in new (string, string[])[]
        {
            (NodeOfficialBase, [NodeCnBase]),
            (NodeCnBase, [NodeOfficialBase]),
            (MavenOfficialBase, [MavenCnBase, MavenArchiveBase]),
            (MavenCnBase, [MavenOfficialBase, MavenArchiveBase]),
            (MavenArchiveBase, [MavenOfficialBase, MavenCnBase]),
        })
        {
            if (primaryUrl.StartsWith(official, StringComparison.OrdinalIgnoreCase))
            {
                var rest = primaryUrl[official.Length..];
                foreach (var alt in alternates)
                {
                    Add(alt + rest);
                }
            }
        }

        // .NET 安装包:从文件名推导确定性路径(builds 官方新 CDN / 华为云镜像)
        var fileName = PrimaryFileName(primaryUrl);
        if (fileName is not null && TryDotNetCategory(fileName, out var category, out var version))
        {
            Add($"{DotNetBuildsBase}{category}/{version}/{fileName}");
            Add($"{DotNetHwBase}{category}/{version}/{fileName}");
        }

        return list;
    }

    private static string? PrimaryFileName(string url)
    {
        var slash = url.LastIndexOf('/');
        return slash >= 0 && slash < url.Length - 1 ? url[(slash + 1)..] : null;
    }

    private static readonly (string Prefix, string Category)[] DotNetNames =
    [
        ("windowsdesktop-runtime-", "WindowsDesktop"),
        ("dotnet-runtime-", "Runtime"),
        ("aspnetcore-runtime-", "ASPNetCore"),
        ("dotnet-sdk-", "SDK"),
    ];

    /// <summary>windowsdesktop-runtime-8.0.29-win-x64.exe → (WindowsDesktop, 8.0.29)。</summary>
    internal static bool TryDotNetCategory(string fileName, out string category, out string version)
    {
        category = "";
        version = "";
        foreach (var (prefix, cat) in DotNetNames)
        {
            if (fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var rest = fileName[prefix.Length..];
                var winIdx = rest.IndexOf("-win", StringComparison.OrdinalIgnoreCase);
                if (winIdx <= 0)
                {
                    return false;
                }

                category = cat;
                version = rest[..winIdx];
                return true;
            }
        }

        return false;
    }
}
