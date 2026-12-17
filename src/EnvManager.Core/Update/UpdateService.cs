using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using EnvManager.Core.Install;

namespace EnvManager.Core.Update;

public sealed record ReleaseAsset(string Name, string Url, long Size);

/// <summary>GitHub Release 的更新视图(15.1)。</summary>
public sealed record ReleaseInfo(
    string Tag,
    string Version,
    bool Prerelease,
    string? Notes,
    DateTimeOffset? PublishedAt,
    IReadOnlyList<ReleaseAsset> Assets)
{
    public ReleaseAsset? Installer => Assets.FirstOrDefault(
        a => a.Name.Contains("Setup", StringComparison.OrdinalIgnoreCase));

    public ReleaseAsset? Portable => Assets.FirstOrDefault(
        a => a.Name.Contains("Portable", StringComparison.OrdinalIgnoreCase));

    public ReleaseAsset? Sha256Sums => Assets.FirstOrDefault(
        a => a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));
}

public sealed record UpdateCheckResult(ReleaseInfo? Latest, bool IsNewer, string? Error);

/// <summary>语义化版本比较(15.2:不得用字符串比较)。返回 &gt;0 表示 a 新。</summary>
public static class Semver
{
    public static int Compare(string? a, string? b)
    {
        var (na, pa) = Parse(a);
        var (nb, pb) = Parse(b);
        var len = Math.Max(na.Length, nb.Length);
        for (var i = 0; i < len; i++)
        {
            var x = i < na.Length ? na[i] : 0;
            var y = i < nb.Length ? nb[i] : 0;
            if (x != y)
            {
                return x > y ? 1 : -1;
            }
        }

        // 同号时:正式版 > 预发布版;预发布版按标识符逐段比较
        if (pa.Length == 0 && pb.Length == 0)
        {
            return 0;
        }

        if (pa.Length == 0)
        {
            return 1;
        }

        if (pb.Length == 0)
        {
            return -1;
        }

        for (var i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var x = i < pa.Length ? pa[i] : "";
            var y = i < pb.Length ? pb[i] : "";
            var cmp = string.CompareOrdinal(x, y);
            if (cmp != 0)
            {
                return cmp;
            }
        }

        return 0;
    }

    private static (int[] Numbers, string[] PreRelease) Parse(string? v)
    {
        if (string.IsNullOrWhiteSpace(v))
        {
            return ([], []);
        }

        var s = v!.Trim().TrimStart('v', 'V');
        var dash = s.IndexOf('-');
        var pre = dash >= 0 ? s[(dash + 1)..].Split('.') : [];
        if (dash >= 0)
        {
            s = s[..dash];
        }

        var plus = s.IndexOf('+');
        if (plus >= 0)
        {
            s = s[..plus];
        }

        var nums = s.Split('.')
            .Select(p => int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0)
            .ToArray();
        return (nums, pre);
    }
}

/// <summary>GitHub Releases 更新检查与下载(15 章)。仓库地址由设置提供,公开仓库、无 Token。</summary>
public sealed class UpdateService
{
    private static readonly TimeSpan FirstByteTimeout = TimeSpan.FromSeconds(30);
    private const long StallWindowMs = 5000;
    private const long StallGraceMs = 10000;
    private const long MinBytesPerSec = 20 * 1024;

    private readonly HttpClient _http;

    public UpdateService(HttpClient http) => _http = http;

    /// <summary>检查最新可用版本;channel=prerelease 时允许预发布版。网络/解析失败返回 Error,不抛。</summary>
    public async Task<UpdateCheckResult> CheckAsync(
        string repo, string channel, string currentVersion, CancellationToken ct)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(repo) || !repo.Contains('/'))
            {
                return new UpdateCheckResult(null, false, "repo_empty");
            }

            var url = channel == "prerelease"
                ? $"https://api.github.com/repos/{repo.Trim().Trim('/')}/releases?per_page=15"
                : $"https://api.github.com/repos/{repo.Trim().Trim('/')}/releases/latest";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd("EnvManager/update-check");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(null, false, $"http_{(int)resp.StatusCode}");
            }

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var releases = ParseReleases(json);
            var latest = channel == "prerelease"
                ? releases.FirstOrDefault()
                : releases.FirstOrDefault(r => !r.Prerelease) ?? releases.FirstOrDefault();
            if (latest is null)
            {
                return new UpdateCheckResult(null, false, "no_releases");
            }

            var newer = Semver.Compare(latest.Version, currentVersion) > 0;
            return new UpdateCheckResult(latest, newer, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(null, false, ex.Message);
        }
    }

    /// <summary>解析 releases JSON(单个对象或数组;draft 排除)。损坏 JSON 抛异常由 CheckAsync 捕获。</summary>
    public static List<ReleaseInfo> ParseReleases(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<ReleaseInfo>();
        var items = doc.RootElement.ValueKind == JsonValueKind.Array
            ? doc.RootElement.EnumerateArray()
            : new[] { doc.RootElement }.AsEnumerable();
        foreach (var el in items)
        {
            if (el.ValueKind != JsonValueKind.Object ||
                el.TryGetProperty("draft", out var draft) && draft.GetBoolean())
            {
                continue;
            }

            var tag = GetString(el, "tag_name");
            var prerelease = el.TryGetProperty("prerelease", out var pre) && pre.GetBoolean();
            var assets = new List<ReleaseAsset>();
            if (el.TryGetProperty("assets", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in arr.EnumerateArray())
                {
                    var name = GetString(a, "name");
                    var dl = GetString(a, "browser_download_url");
                    var size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var sv) ? sv : 0;
                    if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(dl))
                    {
                        assets.Add(new ReleaseAsset(name!, dl!, size));
                    }
                }
            }

            DateTimeOffset? published = el.TryGetProperty("published_at", out var pub)
                                        && DateTime.TryParse(pub.GetString(), CultureInfo.InvariantCulture,
                                            DateTimeStyles.RoundtripKind, out var dt)
                ? new DateTimeOffset(dt)
                : null;
            list.Add(new ReleaseInfo(tag ?? "", NormalizeVersion(tag), prerelease,
                GetString(el, "body"), published, assets));
        }

        return list;
    }

    private static string NormalizeVersion(string? tag)
    {
        var v = (tag ?? "").Trim().TrimStart('v', 'V');
        return v.Length == 0 ? "0.0.0" : v;
    }

    private static string? GetString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>
    /// 下载更新包到目录(.part → 完成改名)。GitHub 直连超时/过慢时自动改走 gh-proxy 加速代理
    /// (哈希仍按官方 SHA256SUMS 校验)。返回最终路径;哈希校验由调用方用
    /// <see cref="FetchSha256Async"/> + <see cref="HashUtil"/> 完成(15.3:失败必须删除文件)。
    /// </summary>
    public async Task<string> DownloadAssetAsync(
        ReleaseAsset asset, string targetDir,
        IProgress<(long Done, long? Total, double? SpeedBps)> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(targetDir);
        var final = Path.Combine(targetDir, asset.Name);
        var candidates = new List<string> { asset.Url };
        if (asset.Url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
        {
            candidates.Add(Install.DownloadSources.GhProxyPrefix + asset.Url);
        }

        Exception? last = null;
        foreach (var url in candidates)
        {
            try
            {
                return await DownloadOnceAsync(url, asset.Name, final, asset.Size, progress, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
            }
        }

        throw last!;
    }

    private async Task<string> DownloadOnceAsync(
        string url, string name, string final, long sizeHint,
        IProgress<(long Done, long? Total, double? SpeedBps)> progress, CancellationToken ct)
    {
        var part = final + ".part";
        try
        {
            // 首字节超时 + 低速熔断:避免 GitHub 被限速时更新下载无限卡住
            using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            headerCts.CancelAfter(FirstByteTimeout);
            HttpResponseMessage resp;
            try
            {
                resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, headerCts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new SlowDownloadException(url, "连接超时");
            }

            using (resp)
            {
                resp.EnsureSuccessStatusCode();
                long? total = resp.Content.Headers.ContentLength is > 0 and var t ? t : sizeHint;

                await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None);
                var buf = new byte[81920];
                long done = 0;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var stallSw = System.Diagnostics.Stopwatch.StartNew();
                long windowStartMs = 0;
                long windowBytes = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    done += n;
                    windowBytes += n;
                    if (sw.ElapsedMilliseconds >= 500)
                    {
                        progress.Report((done, total, done / Math.Max(sw.Elapsed.TotalSeconds, 0.001)));
                        sw.Restart();
                    }

                    if (stallSw.ElapsedMilliseconds - windowStartMs >= StallWindowMs)
                    {
                        var bps = windowBytes * 1000.0 / (stallSw.ElapsedMilliseconds - windowStartMs);
                        windowStartMs = stallSw.ElapsedMilliseconds;
                        windowBytes = 0;
                        if (stallSw.ElapsedMilliseconds > StallGraceMs && bps < MinBytesPerSec)
                        {
                            throw new SlowDownloadException(url, $"下载过慢(约 {bps / 1024:F0} KB/s)");
                        }
                    }
                }

                progress.Report((done, total, null));
            }

            File.Move(part, final, overwrite: true);
            return final;
        }
        catch (Exception)
        {
            TryDelete(part);
            throw;
        }
    }

    /// <summary>读取 release 的 SHA256SUMS.txt,取指定文件的期望哈希;没有该资产时返回 null。</summary>
    public async Task<string?> FetchSha256Async(ReleaseInfo release, string assetName, CancellationToken ct)
    {
        var sums = release.Sha256Sums;
        if (sums is null)
        {
            return null;
        }

        try
        {
            using var resp = await _http.GetAsync(sums.Url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            foreach (var line in text.Split('\n'))
            {
                var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && parts[1].Replace("*", "").Equals(assetName, StringComparison.OrdinalIgnoreCase))
                {
                    return parts[0];
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // 校验文件不可得,由上层决定
        }

        return null;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception)
        {
            // 尽力清理
        }
    }
}
