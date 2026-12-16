using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace EnvManager.Core.Install;

/// <summary>从官方源拉取可下载版本列表(元数据永远走官方,不受镜像影响)。</summary>
public sealed class ReleaseService
{
    private static readonly TimeSpan MetaTimeout = TimeSpan.FromSeconds(20);

    private readonly HttpClient _http;

    public ReleaseService(HttpClient http) => _http = http;

    public async Task<IReadOnlyList<RemoteRelease>> GetReleasesAsync(
        string toolKey, string? nodeMirrorBase, string? mavenMirrorBase, CancellationToken ct,
        bool javaCnMirror = false)
    {
        switch (toolKey)
        {
            case "java":
            {
                var all = new List<RemoteRelease>();
                foreach (var feature in AdoptiumFeed.LtsFeatures)
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    linked.CancelAfter(MetaTimeout);
                    var json = await _http.GetStringAsync(AdoptiumFeed.UrlFor(feature), linked.Token);
                    all.AddRange(AdoptiumFeed.Parse("java", json, javaCnMirror));
                }

                all.Sort((a, b) => CompareSemverDesc(a.Version, b.Version));
                return all.Take(30).ToList();
            }
            case "node":
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                linked.CancelAfter(MetaTimeout);
                var json = await _http.GetStringAsync(NodeFeed.OfficialBase + "index.json", linked.Token);
                var list = NodeFeed.Parse(json, nodeMirrorBase);
                // 只保留近期版本,避免列表过长(索引本身按新→旧排列)
                return list.Take(40).ToList();
            }
            case "maven":
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                linked.CancelAfter(MetaTimeout);
                var json = await _http.GetStringAsync(MavenFeed.SearchUrl, linked.Token);
                return MavenFeed.Parse(json, mavenMirrorBase);
            }
            default:
                return [];
        }
    }

    /// <summary>下载小文本(官方校验文件),失败抛 HttpRequestException。</summary>
    public async Task<string> GetChecksumTextAsync(string url, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(MetaTimeout);
        return await _http.GetStringAsync(url, linked.Token);
    }

    /// <summary>semver 降序比较(主.次.安…,含 +build 时按数值段比较)。</summary>
    public static int CompareSemverDesc(string a, string b)
    {
        var pa = a.Split(['.', '+', '-']);
        var pb = b.Split(['.', '+', '-']);
        for (var i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var ia = i < pa.Length && int.TryParse(pa[i], out var x) ? x : 0;
            var ib = i < pb.Length && int.TryParse(pb[i], out var y) ? y : 0;
            if (ia != ib)
            {
                return ib.CompareTo(ia);
            }
        }

        return string.CompareOrdinal(b, a);
    }
}
