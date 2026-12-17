using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;

namespace EnvManager.Core.Install;

/// <summary>Adoptium(Temurin)feature_releases API 响应解析。JDK 直接携带 SHA256。</summary>
public static class AdoptiumFeed
{
    public const string ApiBase = "https://api.adoptium.net/";
    public static readonly int[] LtsFeatures = [25, 21, 17, 11, 8];

    public static string UrlFor(int feature) =>
        $"https://api.adoptium.net/v3/assets/feature_releases/{feature}/ga" +
        "?architecture=x64&image_type=jdk&os=windows&page=0&page_size=10&sort_order=DESC&vendor=eclipse";

    public static List<RemoteRelease> Parse(string toolKey, string json, bool cnMirror = false)
    {
        var list = new List<RemoteRelease>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            // feature_releases 响应为 binaries[] 数组,latest 响应为 binary 对象,两者都兼容
            JsonElement binary;
            if (item.TryGetProperty("binaries", out var bins) && bins.ValueKind == JsonValueKind.Array)
            {
                binary = bins.EnumerateArray().FirstOrDefault();
            }
            else
            {
                item.TryGetProperty("binary", out binary);
            }

            if (binary.ValueKind != JsonValueKind.Object
                || !binary.TryGetProperty("package", out var pkg))
            {
                continue;
            }

            var link = GetString(pkg, "link");
            var name = GetString(pkg, "name");
            if (link is null || name is null || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var semver = item.TryGetProperty("version", out var v) ? GetString(v, "semver") : null;
            if (semver is null)
            {
                semver = GetString(item, "release_name") ?? name;
            }

            long? size = pkg.TryGetProperty("size", out var s) && s.TryGetInt64(out var sv) ? sv : null;
            // Temurin 无官方国内镜像站(tuna/aliyun/huawei 均未收录),国内源走 GitHub 加速代理;
            // 校验哈希仍来自 Adoptium 官方元数据,代理只换传输地址。
            var url = cnMirror && System.Text.RegularExpressions.Regex.IsMatch(
                name, @"^(OpenJDK|Temurin)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                ? DownloadSources.GhProxyPrefix + link
                : link;

            list.Add(new RemoteRelease
            {
                ToolKey = toolKey,
                Version = semver,
                Url = url,
                FileName = name,
                SizeBytes = size,
                Sha256Hex = GetString(pkg, "checksum"),
            });
        }

        return list;
    }

    internal static string? GetString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>nodejs.org/dist/index.json 解析 + SHASUMS256.txt 行匹配。</summary>
public static class NodeFeed
{
    public const string OfficialBase = "https://nodejs.org/dist/";

    public static List<RemoteRelease> Parse(string json, string? mirrorBase = null)
    {
        var list = new List<RemoteRelease>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var tag = AdoptiumFeed.GetString(item, "version");
            // 排除 alpha/beta/rc 预发布:index.json 里它们的 files 字段虽标了 win-x64,
            // 实际 dist 目录不存在(404),选中即下载失败
            if (tag is null || !tag.StartsWith('v') || tag.Contains('-'))
            {
                continue;
            }

            if (!item.TryGetProperty("files", out var files)
                || files.ValueKind != JsonValueKind.Array
                // 新版 index.json 用 "win-x64-zip",旧版用 "win-x64"
                || !files.EnumerateArray().Any(f => f.ValueKind == JsonValueKind.String
                    && f.GetString() is "win-x64" or "win-x64-zip"))
            {
                continue;
            }

            var ver = tag[1..];
            var fileName = $"node-{tag}-win-x64.zip";
            list.Add(new RemoteRelease
            {
                ToolKey = "node",
                Version = ver,
                Url = MirrorPolicy.Apply($"{OfficialBase}{tag}/{fileName}", OfficialBase, mirrorBase),
                FileName = fileName,
                // index.json 不带每文件大小;校验文件仍走官方,镜像可整体替换 dist 基址
                ChecksumUrl = $"{OfficialBase}{tag}/SHASUMS256.txt",
                ChecksumFileName = fileName,
            });
        }

        return list;
    }

    /// <summary>SHASUMS256.txt 每行 "hash  filename",按文件名取哈希。</summary>
    public static string? ParseShasums(string text, string fileName)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && string.Equals(parts[1], fileName, StringComparison.OrdinalIgnoreCase))
            {
                return parts[0];
            }
        }

        return null;
    }
}

/// <summary>Apache Maven:maven-metadata.xml 版本列表 + dlcdn 下载与 .sha512。</summary>
public static class MavenFeed
{
    /// <summary>版本元数据主源(repo1 中央仓库;search.maven.org 在国内网络经常不可达)。</summary>
    public const string MetadataUrl =
        "https://repo.maven.apache.org/maven2/org/apache/maven/apache-maven/maven-metadata.xml";
    /// <summary>元数据国内回退源(阿里云 public)。</summary>
    public const string MetadataUrlCn =
        "https://maven.aliyun.com/repository/public/org/apache/maven/apache-maven/maven-metadata.xml";
    public const string OfficialBase = "https://dlcdn.apache.org/maven/maven-3/";

    public static List<RemoteRelease> ParseMetadata(string xml, string? mirrorBase = null)
    {
        var list = new List<RemoteRelease>();
        XDocument doc;
        try
        {
            doc = XDocument.Parse(xml);
        }
        catch (Exception)
        {
            return list;
        }

        var versions = new List<string>();
        foreach (var v in doc.Descendants("version").Select(e => e.Value.Trim()))
        {
            // V1 只管理 Maven 3.x(4 仍非稳定发行)
            if (v.StartsWith("3.", StringComparison.Ordinal) && Version.TryParse(
                    v.Contains('.') ? v : v + ".0", out _)
                && !versions.Contains(v, StringComparer.Ordinal))
            {
                versions.Add(v);
            }
        }

        versions.Sort((a, b) => CompareVer(b, a));
        foreach (var v in versions.Take(20))
        {
            var fileName = $"apache-maven-{v}-bin.zip";
            // Apache 发行版布局:{base}{version}/binaries/{file}
            var url = $"{OfficialBase}{v}/binaries/{fileName}";
            list.Add(new RemoteRelease
            {
                ToolKey = "maven",
                Version = v,
                Url = MirrorPolicy.Apply(url, OfficialBase, mirrorBase),
                FileName = fileName,
                // 校验文件保持官方地址:镜像只负责传输
                ChecksumUrl = $"{OfficialBase}{v}/binaries/{fileName}.sha512",
                ChecksumAlgo = "sha512",
            });
        }

        return list;
    }

    /// <summary>.sha512 文本:取第一个 128 位十六进制 token。</summary>
    public static string? ParseSha512(string text)
    {
        foreach (var token in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Length == 128 && token.All(Uri.IsHexDigit))
            {
                return token.ToLowerInvariant();
            }
        }

        return null;
    }

    private static int CompareVer(string a, string b)
    {
        var pa = a.Split('.');
        var pb = b.Split('.');
        for (var i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var ia = i < pa.Length && int.TryParse(pa[i], out var x) ? x : 0;
            var ib = i < pb.Length && int.TryParse(pb[i], out var y) ? y : 0;
            if (ia != ib)
            {
                return ia.CompareTo(ib);
            }
        }

        return string.CompareOrdinal(a, b);
    }
}
