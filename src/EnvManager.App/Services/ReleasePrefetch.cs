using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using EnvManager.Core.Install;
using EnvManager.Core.Settings;
using Serilog;

namespace EnvManager.App.Services;

/// <summary>进程级版本列表缓存:软件启动即静默预取全部工具的发行列表,
/// 下载安装对话框打开时直接吃缓存秒开;缓存 30 分钟,过期或换源后后台重取。</summary>
public static class ReleasePrefetch
{
    public static readonly string[] AllTools =
        ["java", "maven", "node", "go", "python", "gradle", "nginx", "git", "mysql", "ffmpeg"];

    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(30);
    private static readonly HttpClient Http = CreateHttp();
    private static readonly ReleaseService Service = new(Http);
    private static readonly object Gate = new();
    private static readonly Dictionary<string, (List<RemoteRelease> List, DateTimeOffset At)> Cache = new();
    private static readonly Dictionary<string, Task<List<RemoteRelease>>> Running = new();

    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        // search.maven.org 等源会拒绝空 UA,统一浏览器风格标识
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) EnvManager/0.1");
        return c;
    }

    /// <summary>启动时静默预取全部工具版本列表(串行,失败只记日志,打开对话框时再重试)。</summary>
    public static void StartAll()
    {
        _ = Task.Run(async () =>
        {
            foreach (var key in AllTools)
            {
                try
                {
                    await GetAsync(key, force: true).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "预取 {Tool} 版本列表失败", key);
                }
            }
        });
    }

    /// <summary>有 TTL 内的缓存则返回 true(对话框秒开)。</summary>
    public static bool TryGetFresh(string key, out IReadOnlyList<RemoteRelease> list)
    {
        lock (Gate)
        {
            if (Cache.TryGetValue(key, out var e) && DateTimeOffset.UtcNow - e.At < Ttl)
            {
                list = e.List;
                return true;
            }
        }

        list = [];
        return false;
    }

    /// <summary>取版本列表:同工具的进行中请求共享;结果写缓存。force=true 忽略缓存重取(换下载源时用)。</summary>
    public static Task<List<RemoteRelease>> GetAsync(string key, bool force = false)
    {
        lock (Gate)
        {
            if (!force && Cache.TryGetValue(key, out var e) && DateTimeOffset.UtcNow - e.At < Ttl)
            {
                return Task.FromResult(e.List);
            }

            if (Running.TryGetValue(key, out var run))
            {
                return run;
            }

            var t = FetchAsync(key);
            Running[key] = t;
            return t;
        }
    }

    private static async Task<List<RemoteRelease>> FetchAsync(string key)
    {
        try
        {
            var s = SettingsStore.Load();
            var list = (await Service.GetReleasesAsync(
                key, s.NodeMirrorBase, s.MavenMirrorBase,
                CancellationToken.None, s.JavaCnMirror,
                s.CnMirrorTools.Contains(key)).ConfigureAwait(false)).ToList();
            lock (Gate)
            {
                Cache[key] = (list, DateTimeOffset.UtcNow);
            }

            return list;
        }
        finally
        {
            lock (Gate)
            {
                Running.Remove(key);
            }
        }
    }
}
