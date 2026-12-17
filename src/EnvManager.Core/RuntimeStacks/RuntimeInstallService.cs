using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using EnvManager.Core.Install;
using EnvManager.Core.Tools;

namespace EnvManager.Core.RuntimeStacks;

/// <summary>
/// 运行库安装(24.4/24.6):下载(.part → 改名)→ 哈希/签名校验 → 串行安装 → 结果映射。
/// 全程不并发安装、不强杀正在运行的安装器(超时上限 20 分钟仅用于卡死兜底)。
/// </summary>
public sealed class RuntimeInstallService
{
    /// <summary>安装包进程超时(毫秒)。文档要求给安装器留足时间,不做并发与强杀。</summary>
    public const int InstallTimeoutMs = 1200000;

    private const long MinFreeBytes = 512L * 1024 * 1024;
    private const int ReportIntervalMs = 400;
    private static readonly TimeSpan FirstByteTimeout = TimeSpan.FromSeconds(30);
    private const long StallWindowMs = 5000;
    private const long StallGraceMs = 10000;
    private const long MinBytesPerSec = 20 * 1024;

    private readonly HttpClient _http;
    private readonly IProcessRunner _runner;
    private readonly Func<string, (bool Valid, string? Subject)> _signatureVerifier;

    public RuntimeInstallService(
        HttpClient http,
        IProcessRunner runner,
        Func<string, (bool Valid, string? Subject)> signatureVerifier,
        string downloadDir,
        string logDir)
    {
        _http = http;
        _runner = runner;
        _signatureVerifier = signatureVerifier;
        DownloadDir = downloadDir;
        LogDir = logDir;
    }

    public string DownloadDir { get; }
    public string LogDir { get; }

    /// <summary>true 时候选源把国内镜像排到最前(仍保留官方回退)。</summary>
    public bool PreferCnMirror { get; set; }

    /// <summary>下载包到目录(.part → 完成改名);主源失败按候选源(官方/镜像)回退。失败删除临时文件并抛。</summary>
    public async Task<string> DownloadAsync(
        RuntimePackage pkg,
        IProgress<(long Done, long? Total, double? SpeedBps)> progress,
        CancellationToken ct)
    {
        CheckDisk(pkg.SizeBytes);
        Directory.CreateDirectory(DownloadDir);
        var final = Path.Combine(DownloadDir, pkg.FileName);
        Exception? last = null;
        var candidates = DownloadSources.Build(pkg.Url);
        if (PreferCnMirror)
        {
            candidates.Sort((a, b) => CnRank(a).CompareTo(CnRank(b)));
        }

        foreach (var candidate in candidates)
        {
            try
            {
                return await DownloadOnceAsync(candidate, final, pkg.SizeBytes, progress, ct).ConfigureAwait(false);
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
        string url, string final, long? sizeHint,
        IProgress<(long Done, long? Total, double? SpeedBps)> progress,
        CancellationToken ct)
    {
        var part = final + ".part";
        try
        {
            // 首字节超时:挂起的连接 30s 内切下一候选源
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
                    if (sw.ElapsedMilliseconds >= ReportIntervalMs)
                    {
                        progress.Report((done, total, done / Math.Max(sw.Elapsed.TotalSeconds, 0.001)));
                        sw.Restart();
                    }

                    // 低速熔断:5s 窗口均速低于阈值即换源,避免官方 CDN 被限速时界面卡死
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

    /// <summary>
    /// 校验:1) 预期哈希(sha512/sha256,base64 或 hex);2) Authenticode 主体须含
    /// "Microsoft Corporation"(官方包)。不通过删除文件并返回错误码。
    /// </summary>
    public async Task<(bool Ok, string? Error)> VerifyAsync(string filePath, RuntimePackage pkg)
    {
        try
        {
            var expectedHex = pkg.ExpectedHashHex;
            if (string.IsNullOrEmpty(expectedHex) && !string.IsNullOrEmpty(pkg.ExpectedHashBase64))
            {
                expectedHex = Convert.ToHexString(
                    Convert.FromBase64String(pkg.ExpectedHashBase64!.Trim())).ToLowerInvariant();
            }

            if (!string.IsNullOrEmpty(expectedHex))
            {
                var actual = pkg.HashAlgo.Equals("sha256", StringComparison.OrdinalIgnoreCase)
                    ? await HashUtil.Sha256FileAsync(filePath, CancellationToken.None).ConfigureAwait(false)
                    : await HashUtil.Sha512FileAsync(filePath, CancellationToken.None).ConfigureAwait(false);
                if (!HashUtil.HexEquals(expectedHex, actual))
                {
                    TryDelete(filePath);
                    return (false, "rtErrHashMismatch");
                }
            }

            var (valid, subject) = _signatureVerifier(filePath);
            if (!valid
                || subject is null
                || !subject.Contains("Microsoft Corporation", StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(filePath);
                return (false, "rtErrSignature");
            }

            return (true, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            TryDelete(filePath);
            return (false, "rtErrVerify");
        }
    }

    /// <summary>
    /// 同步阻塞安装(调用方 Task.Run)。日志写 logDir\{ProductId}-{时间戳}.log;
    /// ExtractThenRun 包先跑自解压(Arguments,{dir} 替换为临时目录),再跑内层 exe(InnerArguments);
    /// 安装后调用 redetect 确认。
    /// </summary>
    public RuntimeOperationResult Install(RuntimePackage pkg, string packagePath, Func<bool> redetect)
    {
        Directory.CreateDirectory(LogDir);
        var logPath = Path.Combine(
            LogDir, $"{pkg.ProductId}-{DateTime.Now:yyyyMMdd-HHmmss}.log");

        ProcessResult result;
        string? extractDir = null;
        try
        {
            if (pkg.ExtractThenRun is null)
            {
                result = _runner.Run(
                    packagePath, BuildArgs(pkg.Arguments, pkg.LogArgFormat, logPath, null), InstallTimeoutMs);
            }
            else
            {
                extractDir = Path.Combine(
                    Path.GetTempPath(), "em-rt-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(extractDir);
                result = _runner.Run(
                    packagePath,
                    BuildArgs(pkg.Arguments, pkg.LogArgFormat, logPath, extractDir),
                    InstallTimeoutMs);
                if (IsSuccess(result.ExitCode))
                {
                    var inner = Path.Combine(extractDir, pkg.ExtractThenRun);
                    result = File.Exists(inner)
                        ? _runner.Run(
                            inner, BuildArgs(pkg.InnerArguments, pkg.LogArgFormat, logPath, extractDir),
                            InstallTimeoutMs)
                        : new ProcessResult(false, null, "", "inner installer missing");
                }
            }
        }
        catch (Exception)
        {
            result = new ProcessResult(false, null, "", "install launch failed");
        }
        finally
        {
            TryDeleteDir(extractDir);
        }

        // 退出码 null:超时或无法启动,同码 rtErrTimeout
        var errorCode = ExplainExitCode(result.ExitCode);

        return new RuntimeOperationResult
        {
            ProductId = pkg.ProductId,
            ExitCode = result.ExitCode,
            RequiresReboot = result.ExitCode == 3010,
            DetectedAfterInstall = redetect(),
            LogPath = logPath,
            ErrorCode = errorCode,
        };
    }

    private static IReadOnlyList<string> BuildArgs(
        IReadOnlyList<string> template, string? logArgFormat, string logPath, string? extractDir)
    {
        var args = template
            .Select(a => a.Replace("{log}", logPath)
                .Replace("{dir}", extractDir ?? logPath))
            .ToList();
        if (logArgFormat is not null && !template.Any(a => a.Contains("{log}", StringComparison.Ordinal)))
        {
            args.Add(string.Format(logArgFormat, logPath));
        }

        return args;
    }

    /// <summary>Windows Installer 常用退出码 → 错误码;null=超时/无法启动;成功(0/3010)返回 null。</summary>
    public static string? ExplainExitCode(int? code) => code switch
    {
        null => "rtErrTimeout",
        0 => null,
        3010 => null,
        1618 => "rtErrInstallerBusy",
        1638 => "rtErrOtherVersion",
        1602 => "rtErrUserCancel",
        1603 => "rtErrFatal",
        _ => "rtErrCode" + code,
    };

    /// <summary>0=成功;3010=成功但需重启。</summary>
    public static bool IsSuccess(int? code) => code is 0 or 3010;

    /// <summary>国内镜像排 0,其余 1(Sort 稳定即可,同类保持原相对顺序)。</summary>
    private static int CnRank(string url) =>
        url.Contains("huaweicloud", StringComparison.OrdinalIgnoreCase)
        || url.Contains("tsinghua", StringComparison.OrdinalIgnoreCase)
        || url.Contains("npmmirror", StringComparison.OrdinalIgnoreCase)
        || url.Contains("aliyun", StringComparison.OrdinalIgnoreCase)
        || url.Contains("gh-proxy", StringComparison.OrdinalIgnoreCase)
            ? 0 : 1;

    private void CheckDisk(long? sizeBytes)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(DownloadDir));
            if (string.IsNullOrEmpty(root))
            {
                return;
            }

            var drive = new DriveInfo(root);
            if (!drive.IsReady)
            {
                return;
            }

            var need = sizeBytes.HasValue ? sizeBytes.Value + MinFreeBytes : MinFreeBytes * 2;
            if (drive.AvailableFreeSpace < need)
            {
                throw new DiskSpaceException(need, drive.AvailableFreeSpace);
            }
        }
        catch (DriveNotFoundException)
        {
            // 无法探测盘符时放行,由下载失败兜底
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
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

    private static void TryDeleteDir(string? dir)
    {
        if (dir is null)
        {
            return;
        }

        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (Exception)
        {
            // 尽力清理
        }
    }
}
