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

/// <summary>GitHub Releases API 公共解析辅助(资产自带 digest=sha256)。</summary>
internal static class GitHubAssetUtil
{
    /// <summary>"sha256:hex…" → "hex…";其它算法或缺失返回 null。</summary>
    public static string? DigestSha256(JsonElement asset)
    {
        var d = AdoptiumFeed.GetString(asset, "digest");
        return d is not null && d.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
            ? d["sha256:".Length..].ToLowerInvariant()
            : null;
    }
}

/// <summary>Git for Windows:官方安装器 exe(静默安装),GitHub API 资产 digest 提供 SHA256。</summary>
public static class GitFeed
{
    public const string ReleasesUrl =
        "https://api.github.com/repos/git-for-windows/git/releases?per_page=30";

    /// <summary>api.github.com 被墙/超时时的回退源:releases.atom 订阅源(github.com 域名,无 digest)。</summary>
    public const string ReleasesAtomUrl =
        "https://github.com/git-for-windows/git/releases.atom";

    /// <summary>国内可直接访问的 npmmirror(阿里)git-for-windows 二进制镜像目录列表。</summary>
    public const string NpmmirrorListUrl =
        "https://registry.npmmirror.com/-/binary/git-for-windows/";

    private const string RepoSlug = "git-for-windows/git";

    private static readonly System.Text.RegularExpressions.Regex AssetRx = new(
        @"^Git-(\d+\.\d+\.\d+(?:\.\d+)?)(?:\(\d+\))?-64-bit\.exe$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex VerRx = new(
        @"^\d+\.\d+\.\d+(?:\.\d+)?", System.Text.RegularExpressions.RegexOptions.Compiled);

    public static List<RemoteRelease> Parse(string json, string gitInstallRoot)
    {
        var list = new List<RemoteRelease>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            if (rel.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True
                || rel.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True)
            {
                continue;
            }

            if (!rel.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var asset in assets.EnumerateArray())
            {
                var name = AdoptiumFeed.GetString(asset, "name");
                var m = name is null ? System.Text.RegularExpressions.Match.Empty : AssetRx.Match(name);
                if (!m.Success || !seen.Add(m.Groups[1].Value))
                {
                    continue;
                }

                var url = AdoptiumFeed.GetString(asset, "browser_download_url");
                if (url is null)
                {
                    continue;
                }

                long? size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var sv) ? sv : null;
                list.Add(new RemoteRelease
                {
                    ToolKey = "git",
                    Version = m.Groups[1].Value,
                    Url = url,
                    FileName = name!,
                    SizeBytes = size,
                    Sha256Hex = GitHubAssetUtil.DigestSha256(asset),
                    SilentInstallRoot = gitInstallRoot,
                });
            }
        }

        list.Sort((a, b) => ReleaseService.CompareSemverDesc(a.Version, b.Version));
        return list.Take(15).ToList();
    }

    /// <summary>releases.atom 回退解析:tag→资产名规则 v2.56.1.windows.2 → Git-2.56.1.2-64-bit.exe、
    /// v2.47.1(2) → Git-2.47.1(2)-64-bit.exe;rc/预览版剔除;无 digest 标记 Unverified。</summary>
    public static List<RemoteRelease> ParseAtom(string xml, string gitInstallRoot)    {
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

        var ns = doc.Root!.GetDefaultNamespace();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in doc.Descendants(ns + "entry"))
        {
            var href = entry.Elements(ns + "link")
                .Select(l => (string?)l.Attribute("href"))
                .FirstOrDefault(h => h is not null && h.Contains("/releases/tag/", StringComparison.OrdinalIgnoreCase));
            if (href is null)
            {
                continue;
            }

            var rawTag = href[(href.LastIndexOf("/tag/", StringComparison.Ordinal) + 5)..];
            if (!rawTag.StartsWith("v", StringComparison.Ordinal))
            {
                continue;
            }

            var verFull = Uri.UnescapeDataString(rawTag)[1..].Replace(".windows", "", StringComparison.Ordinal);
            if (verFull.Contains("-rc", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var m = VerRx.Match(verFull);
            if (!m.Success || !seen.Add(m.Value))
            {
                continue;
            }

            var asset = $"Git-{verFull}-64-bit.exe";
            list.Add(new RemoteRelease
            {
                ToolKey = "git",
                Version = m.Value,
                Url = $"https://github.com/{RepoSlug}/releases/download/{rawTag}/"
                      + asset.Replace("(", "%28").Replace(")", "%29"),
                FileName = asset,
                Unverified = true,
                SilentInstallRoot = gitInstallRoot,
            });
        }

        list.Sort((a, b) => ReleaseService.CompareSemverDesc(a.Version, b.Version));
        return list.Take(15).ToList();
    }

    /// <summary>npmmirror 目录列表(JSON 数组,name 形如 "v2.56.1.windows.2/")→ 直链安装器;
    /// tag→资产名规则与 atom 相同;无官方 digest,标记 Unverified。</summary>
    public static List<RemoteRelease> ParseNpmmirror(string json, string gitInstallRoot)
    {
        var list = new List<RemoteRelease>();
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (Exception)
        {
            return list;
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return list;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var name = AdoptiumFeed.GetString(item, "name");
                if (name is null)
                {
                    continue;
                }

                var tag = name.TrimEnd('/');
                if (!tag.StartsWith("v", StringComparison.Ordinal)
                    || tag.Contains("-rc", StringComparison.OrdinalIgnoreCase)
                    || tag.Contains("mingit", StringComparison.OrdinalIgnoreCase)
                    || tag.Contains("preview", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var verFull = tag[1..].Replace(".windows", "", StringComparison.Ordinal);
                var m = VerRx.Match(verFull);
                if (!m.Success)
                {
                    continue;
                }

                // 版本后只允许空或 (n) 后缀,其余(如 -rc2.1)剔除
                var suffix = verFull[m.Value.Length..];
                if (suffix.Length > 0 && !(suffix.StartsWith('(') && suffix.EndsWith(')')))
                {
                    continue;
                }

                if (!seen.Add(m.Value))
                {
                    continue;
                }

                var asset = $"Git-{verFull}-64-bit.exe";
                list.Add(new RemoteRelease
                {
                    ToolKey = "git",
                    Version = m.Value,
                    Url = NpmmirrorListUrl + Uri.EscapeDataString(tag).Replace("%28", "(").Replace("%29", ")")
                          + "/" + asset.Replace("(", "%28").Replace(")", "%29"),
                    FileName = asset,
                    Unverified = true,
                    SilentInstallRoot = gitInstallRoot,
                });
            }
        }

        list.Sort((a, b) => ReleaseService.CompareSemverDesc(a.Version, b.Version));
        return list.Take(15).ToList();
    }
}

/// <summary>FFmpeg(BtbN/FFmpeg-Builds):滚动 latest 发行,win64 GPL zip,digest 提供 SHA256。</summary>
public static class FfmpegFeed
{
    public const string ReleasesUrl =
        "https://api.github.com/repos/BtbN/FFmpeg-Builds/releases?per_page=5";

    private const string AssetName = "ffmpeg-master-latest-win64-gpl.zip";

    /// <summary>api.github.com 不可达时的回退:/releases/latest/download 固定资产名(无 digest,Unverified)。</summary>
    public static RemoteRelease BuildLatestFallback() => new()
    {
        ToolKey = "ffmpeg",
        Version = "master-latest",
        Url = "https://github.com/BtbN/FFmpeg-Builds/releases/latest/download/" + AssetName,
        FileName = AssetName,
        Unverified = true,
    };

    public static List<RemoteRelease> Parse(string json)
    {
        var list = new List<RemoteRelease>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            if (!rel.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var asset in assets.EnumerateArray())
            {
                if (!string.Equals(AdoptiumFeed.GetString(asset, "name"), AssetName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var url = AdoptiumFeed.GetString(asset, "browser_download_url");
                if (url is null)
                {
                    continue;
                }

                long? size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var sv) ? sv : null;
                list.Add(new RemoteRelease
                {
                    ToolKey = "ffmpeg",
                    Version = "master-latest",
                    Url = url,
                    FileName = AssetName,
                    SizeBytes = size,
                    Sha256Hex = GitHubAssetUtil.DigestSha256(asset),
                });
                return list;
            }
        }

        return list;
    }
}

/// <summary>
/// MySQL Community Server:官方 ZIP(解压即用)。dev.mysql.com 页面无稳定 API 且对数据中心
/// IP 有反爬,改用 CDN 候选矩阵 HEAD 探测;官方无可机读校验文件 → Unverified 跳过哈希。
/// </summary>
public static class MySqlFeed
{
    public const string CdnBase = "https://cdn.mysql.com/Downloads/MySQL-";

    /// <summary>候选版本矩阵(8.0 线只保留最新补丁;8.4 LTS 逐补丁;9.x 创新版每系列一个)。</summary>
    public static List<string> Candidates()
    {
        var list = new List<string>();
        for (var p = 42; p <= 49; p++)
        {
            list.Add($"8.0.{p}");
        }

        for (var p = 0; p <= 9; p++)
        {
            list.Add($"8.4.{p}");
        }

        for (var m = 0; m <= 9; m++)
        {
            list.Add($"9.{m}.0");
        }

        return list;
    }

    public static string UrlFor(string version)
    {
        var parts = version.Split('.');
        var series = parts.Length >= 2 ? parts[0] + "." + parts[1] : parts[0];
        return $"{CdnBase}{series}/mysql-{version}-winx64.zip";
    }

    public static RemoteRelease Build(string version, long? size) => new()
    {
        ToolKey = "mysql",
        Version = version,
        Url = UrlFor(version),
        FileName = $"mysql-{version}-winx64.zip",
        SizeBytes = size,
        Unverified = true,
    };
}

/// <summary>Go:go.dev 官方 JSON 元数据(含每文件 sha256);国内回退 golang.google.cn。</summary>
public static class GoFeed
{
    public const string OfficialListUrl = "https://go.dev/dl/?mode=json";
    public const string CnListUrl = "https://golang.google.cn/dl/?mode=json";
    public const string OfficialBase = "https://dl.google.com/go/";
    public const string CnBase = "https://golang.google.cn/dl/";

    public static List<RemoteRelease> Parse(string json, bool cnMirror = false)
    {
        var list = new List<RemoteRelease>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            // stable 缺省视为 false(rc/beta 不带 stable:true)
            if (rel.TryGetProperty("stable", out var st) && st.ValueKind != JsonValueKind.True)
            {
                continue;
            }

            var version = AdoptiumFeed.GetString(rel, "version");
            if (version is null || !version.StartsWith("go", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!rel.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var f in files.EnumerateArray())
            {
                var name = AdoptiumFeed.GetString(f, "filename");
                if (name is null || !name.EndsWith(".windows-amd64.zip", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                list.Add(new RemoteRelease
                {
                    ToolKey = "go",
                    Version = version[2..],
                    Url = (cnMirror ? CnBase : OfficialBase) + name,
                    FileName = name,
                    SizeBytes = f.TryGetProperty("size", out var s) && s.TryGetInt64(out var sv) ? sv : null,
                    Sha256Hex = AdoptiumFeed.GetString(f, "sha256")?.ToLowerInvariant(),
                });
            }
        }

        list.Sort((a, b) => ReleaseService.CompareSemverDesc(a.Version, b.Version));
        return list.Take(15).ToList();
    }
}

/// <summary>Gradle:services.gradle.org/versions/all JSON;checksumUrl 为裸 sha256 文本;国内镜像腾讯云。</summary>
public static class GradleFeed
{
    public const string AllUrl = "https://services.gradle.org/versions/all";
    public const string OfficialBase = "https://services.gradle.org/distributions/";
    public const string CnBase = "https://mirrors.cloud.tencent.com/gradle/";

    private static readonly System.Text.RegularExpressions.Regex VerRx = new(
        @"^\d+\.\d+(\.\d+)?$", System.Text.RegularExpressions.RegexOptions.Compiled);

    public static List<RemoteRelease> Parse(string json, bool cnMirror = false)
    {
        var list = new List<RemoteRelease>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in doc.RootElement.EnumerateArray())
        {
            // 正式版:rcFor/milestoneFor 为空字符串(非缺失),snapshot/broken 为 false
            if (IsTrue(v, "snapshot") || IsTrue(v, "broken")
                || !string.IsNullOrEmpty(AdoptiumFeed.GetString(v, "rcFor"))
                || !string.IsNullOrEmpty(AdoptiumFeed.GetString(v, "milestoneFor")))
            {
                continue;
            }

            var version = AdoptiumFeed.GetString(v, "version");
            if (version is null || !VerRx.IsMatch(version) || !seen.Add(version))
            {
                continue;
            }

            var name = $"gradle-{version}-bin.zip";
            list.Add(new RemoteRelease
            {
                ToolKey = "gradle",
                Version = version,
                Url = (cnMirror ? CnBase : OfficialBase) + name,
                FileName = name,
                SizeBytes = v.TryGetProperty("downloadSize", out var s) && s.TryGetInt64(out var sv) ? sv : null,
                ChecksumUrl = $"{OfficialBase}{name}.sha256",
                ChecksumFileName = null,
                ChecksumAlgo = "sha256",
            });
        }

        list.Sort((a, b) => ReleaseService.CompareSemverDesc(a.Version, b.Version));
        return list.Take(25).ToList();

        static bool IsTrue(JsonElement e, string prop) =>
            e.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.True;
    }
}

/// <summary>Nginx:官方下载页 HTML 里的 nginx-X.Y.Z.zip 链接(无机器可读哈希,跳过校验)。</summary>
public static class NginxFeed
{
    public const string ListUrl = "https://nginx.org/en/download.html";
    public const string Base = "https://nginx.org/download/";

    private static readonly System.Text.RegularExpressions.Regex ZipRx = new(
        @"href=""[^""]*nginx-(\d+\.\d+\.\d+)\.zip""",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    public static List<RemoteRelease> Parse(string html)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<RemoteRelease>();
        foreach (System.Text.RegularExpressions.Match m in ZipRx.Matches(html))
        {
            var version = m.Groups[1].Value;
            if (!seen.Add(version))
            {
                continue;
            }

            list.Add(new RemoteRelease
            {
                ToolKey = "nginx",
                Version = version,
                Url = $"{Base}nginx-{version}.zip",
                FileName = $"nginx-{version}.zip",
                Unverified = true,
            });
        }

        list.Sort((a, b) => ReleaseService.CompareSemverDesc(a.Version, b.Version));
        return list.Take(12).ToList();
    }
}

/// <summary>Python:官方 FTP 目录列表(HTML)取正式版目录,安装器 exe 静默装到受管目录;国内镜像华为云。</summary>
public static class PythonFeed
{
    public const string OfficialListUrl = "https://www.python.org/ftp/python/";
    public const string CnListUrl = "https://mirrors.huaweicloud.com/python/";
    public const string OfficialBase = "https://www.python.org/ftp/python/";
    public const string CnBase = "https://mirrors.huaweicloud.com/python/";

    private static readonly System.Text.RegularExpressions.Regex DirRx = new(
        @"href=""(\d+\.\d+\.\d+)/""",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    public static List<RemoteRelease> Parse(string html, bool cnMirror, string pythonToolsRoot)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<RemoteRelease>();
        foreach (System.Text.RegularExpressions.Match m in DirRx.Matches(html))
        {
            var version = m.Groups[1].Value;
            var parts = version.Split('.');
            // 3.8 以前的无 amd64 安装器约定差异大;3.14+ 未发布时也不误收
            if (!seen.Add(version)
                || parts.Length != 3
                || int.TryParse(parts[0], out var major) is false || major < 3
                || int.TryParse(parts[1], out var minor) is false || minor < 8)
            {
                continue;
            }

            var name = $"python-{version}-amd64.exe";
            list.Add(new RemoteRelease
            {
                ToolKey = "python",
                Version = version,
                Url = $"{(cnMirror ? CnBase : OfficialBase)}{version}/{name}",
                FileName = name,
                Unverified = true,
                SilentInstallRoot = System.IO.Path.Combine(pythonToolsRoot, version),
            });
        }

        list.Sort((a, b) => ReleaseService.CompareSemverDesc(a.Version, b.Version));
        return list.Take(20).ToList();
    }
}
