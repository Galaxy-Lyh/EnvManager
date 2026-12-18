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
        bool javaCnMirror = false, bool cnMirror = false)
    {
        switch (toolKey)
        {
            case "java":
            {
                // 5 条 LTS 线并发拉取,单线失败不影响其余(Adoptium API 偶发超时)
                var tasks = AdoptiumFeed.LtsFeatures.Select(async feature =>
                {
                    try
                    {
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        linked.CancelAfter(MetaTimeout);
                        var json = await _http.GetStringAsync(AdoptiumFeed.UrlFor(feature), linked.Token).ConfigureAwait(false);
                        return AdoptiumFeed.Parse("java", json, javaCnMirror);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        return [];
                    }
                });
                IReadOnlyList<RemoteRelease>[] results;
                try
                {
                    results = await Task.WhenAll(tasks);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }

                // 每条 LTS 线各保留前 6 个(API 已按新→旧排序),再全局排序;
                // 不能先合并再截断,否则 8/11 等老 LTS 线会被 25/21/17 挤掉
                var all = results.SelectMany(r => r.Take(6)).ToList();
                if (all.Count == 0)
                {
                    throw new HttpRequestException("Adoptium 版本源暂不可达");
                }

                all.Sort((a, b) => CompareSemverDesc(a.Version, b.Version));
                return all;
            }
            case "node":
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                linked.CancelAfter(MetaTimeout);
                var json = await _http.GetStringAsync(NodeFeed.OfficialBase + "index.json", linked.Token).ConfigureAwait(false);
                var list = NodeFeed.Parse(json, nodeMirrorBase);
                // 只保留近期版本,避免列表过长(索引本身按新→旧排列)
                return list.Take(40).ToList();
            }
            case "maven":
            {
                // search.maven.org 在国内网络基本不可达,改用中央仓库 maven-metadata.xml,阿里云回退
                string? xml = null;
                foreach (var meta in new[] { MavenFeed.MetadataUrl, MavenFeed.MetadataUrlCn })
                {
                    try
                    {
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        linked.CancelAfter(MetaTimeout);
                        xml = await _http.GetStringAsync(meta, linked.Token).ConfigureAwait(false);
                        break;
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        // 尝试下一个元数据源
                    }
                }

                if (xml is null)
                {
                    throw new HttpRequestException("Maven 版本元数据暂不可达");
                }

                return MavenFeed.ParseMetadata(xml, mavenMirrorBase);
            }
            case "git":
            {
                // 国内常访问不到 api.github.com/github.com(浏览器能开多是代理/安全DNS):
                // 官方 API → npmmirror(阿里)镜像直链 → github.com releases.atom,全失败才报错
                var pf = System.Environment.GetFolderPath(
                    System.Environment.SpecialFolder.ProgramFiles);
                var gitRoot = string.IsNullOrEmpty(pf) ? @"C:\Program Files\Git" : pf + @"\Git";
                List<RemoteRelease> gitList = [];
                foreach (var source in new Func<Task<List<RemoteRelease>>>[]
                {
                    async () =>
                    {
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        linked.CancelAfter(MetaTimeout);
                        var json = await _http.GetStringAsync(GitFeed.ReleasesUrl, linked.Token).ConfigureAwait(false);
                        return GitFeed.Parse(json, gitRoot);
                    },
                    async () =>
                    {
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        linked.CancelAfter(MetaTimeout);
                        var json = await _http.GetStringAsync(GitFeed.NpmmirrorListUrl, linked.Token).ConfigureAwait(false);
                        return GitFeed.ParseNpmmirror(json, gitRoot);
                    },
                    async () =>
                    {
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        linked.CancelAfter(MetaTimeout);
                        var atom = await _http.GetStringAsync(GitFeed.ReleasesAtomUrl, linked.Token).ConfigureAwait(false);
                        return GitFeed.ParseAtom(atom, gitRoot);
                    },
                })
                {
                    try
                    {
                        gitList = await source();
                        if (gitList.Count > 0)
                        {
                            break;
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        // 尝试下一个源
                    }
                }

                if (gitList.Count == 0)
                {
                    throw new HttpRequestException("Git 版本源暂不可达(官方与国内镜像均超时,可检查代理后重试)");
                }

                return gitList;
            }
            case "ffmpeg":
            {
                try
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    linked.CancelAfter(MetaTimeout);
                    var json = await _http.GetStringAsync(FfmpegFeed.ReleasesUrl, linked.Token).ConfigureAwait(false);
                    var list = FfmpegFeed.Parse(json);
                    if (list.Count > 0)
                    {
                        return list;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception)
                {
                    // 换回退源
                }

                // API 不可达:/releases/latest/download 固定资产名直接构造(无 digest,跳过哈希)
                return [FfmpegFeed.BuildLatestFallback()];
            }
            case "mysql":
            {
                // CDN 只保留每系列当前版本,HEAD 探测候选矩阵拿真实存在列表(并行,单个失败忽略)
                var tasks = MySqlFeed.Candidates().Select(async v =>
                {
                    try
                    {
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        linked.CancelAfter(MetaTimeout);
                        using var req = new HttpRequestMessage(HttpMethod.Head, MySqlFeed.UrlFor(v));
                        using var resp = await _http.SendAsync(req, linked.Token).ConfigureAwait(false);
                        return resp.IsSuccessStatusCode
                            ? MySqlFeed.Build(v, resp.Content.Headers.ContentLength)
                            : null;
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        return null;
                    }
                });
                RemoteRelease?[] results;
                try
                {
                    results = await Task.WhenAll(tasks);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }

                var found = results.Where(r => r is not null).Select(r => r!).ToList();
                if (found.Count == 0)
                {
                    throw new HttpRequestException("MySQL 版本源暂不可达");
                }

                found.Sort((a, b) => CompareSemverDesc(a.Version, b.Version));
                return found;
            }
            case "go":
            {
                // go.dev 元数据(含 sha256)→ 国内 golang.google.cn 回退;cnMirror 时下载也走国内基址
                foreach (var meta in new[] { GoFeed.OfficialListUrl, GoFeed.CnListUrl })
                {
                    try
                    {
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        linked.CancelAfter(MetaTimeout);
                        var json = await _http.GetStringAsync(meta, linked.Token).ConfigureAwait(false);
                        var list = GoFeed.Parse(json, cnMirror);
                        if (list.Count > 0)
                        {
                            return list;
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        // 尝试下一个源
                    }
                }

                throw new HttpRequestException("Go 版本源暂不可达(官方与国内镜像均超时)");
            }
            case "gradle":
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                linked.CancelAfter(MetaTimeout);
                var json = await _http.GetStringAsync(GradleFeed.AllUrl, linked.Token).ConfigureAwait(false);
                var list = GradleFeed.Parse(json, cnMirror);
                if (list.Count == 0)
                {
                    throw new HttpRequestException("Gradle 版本源返回空列表");
                }

                return list;
            }
            case "nginx":
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                linked.CancelAfter(MetaTimeout);
                var html = await _http.GetStringAsync(NginxFeed.ListUrl, linked.Token).ConfigureAwait(false);
                var list = NginxFeed.Parse(html);
                if (list.Count == 0)
                {
                    throw new HttpRequestException("Nginx 下载页解析为空");
                }

                return list;
            }
            case "python":
            {
                // 官方 FTP 目录列表 → 华为云镜像回退;安装器 exe 静默装到 %ProgramFiles%\Python\{ver}(与 ToolSpec.InstallBase 一致)
                var pythonBase = System.IO.Path.Combine(
                    System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles), "Python");
                foreach (var meta in new[] { PythonFeed.OfficialListUrl, PythonFeed.CnListUrl })
                {
                    try
                    {
                        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        linked.CancelAfter(MetaTimeout);
                        var html = await _http.GetStringAsync(meta, linked.Token).ConfigureAwait(false);
                        var list = PythonFeed.Parse(html, cnMirror, pythonBase);
                        if (list.Count > 0)
                        {
                            return list;
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        // 尝试下一个源
                    }
                }

                throw new HttpRequestException("Python 版本源暂不可达(官方与华为云镜像均超时)");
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
        return await _http.GetStringAsync(url, linked.Token).ConfigureAwait(false);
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
