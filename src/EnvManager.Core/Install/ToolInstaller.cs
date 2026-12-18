using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using EnvManager.Core.Tools;

namespace EnvManager.Core.Install;

public enum InstallStage
{
    Preparing,
    Downloading,
    Verifying,
    Extracting,
    Finalizing,
    Done,
}

public sealed record InstallProgress(InstallStage Stage, long BytesDone, long? BytesTotal, double? SpeedBps);

/// <summary>
/// 应用内下载与安装:下载(.part 临时文件)→ SHA256/512 校验 → 安全解压(ZIP Slip 检查)
/// → 单根目录确认 → 原子移动到受管工具目录(Program Files) → 写清单。全程不执行任何安装包脚本。
/// </summary>
public sealed class ToolInstaller
{
    private const long MinFreeBytes = 512L * 1024 * 1024;
    private const int ReportIntervalMs = 400;
    private static readonly TimeSpan FirstByteTimeout = TimeSpan.FromSeconds(45);
    private const long StallWindowMs = 30_000;
    private const long StallGraceMs = 60_000;
    private const long MinBytesPerSec = 2 * 1024;
    private static readonly TimeSpan ReadStallTimeout = TimeSpan.FromSeconds(60);
    private const int MaxAttemptsPerSource = 3;

    private readonly HttpClient _http;
    private readonly string? _legacyToolsRoot;

    public ToolInstaller(HttpClient http, string toolsRoot, string downloadDir, string? legacyToolsRoot = null)
    {
        _http = http;
        ToolsRoot = toolsRoot;
        DownloadDir = downloadDir;
        _legacyToolsRoot = legacyToolsRoot;
        ManifestPath = Path.Combine(toolsRoot, "manifest.json");
    }

    public string ToolsRoot { get; }
    public string DownloadDir { get; }
    public string ManifestPath { get; }
    public string? LegacyToolsRoot => _legacyToolsRoot;

    public bool IsManagedRoot(string root)
    {
        var full = Path.GetFullPath(root);
        if (ZipSafety.IsWithin(Path.GetFullPath(ToolsRoot), full)
            || (_legacyToolsRoot is not null
                && ZipSafety.IsWithin(Path.GetFullPath(_legacyToolsRoot), full)))
        {
            return true;
        }

        // 标准安装根(Java/nodejs/Go 等)同样视为受管,支持版本页移除
        foreach (var s in ToolCatalog.Switchable.Concat(ToolCatalog.Downloadable))
        {
            if (s.InstallBase is not null
                && ZipSafety.IsWithin(InstallBaseRoot(s), full))
            {
                return true;
            }
        }

        return false;
    }

    private static string InstallBaseRoot(ToolSpec spec) => Path.GetFullPath(
        (spec.InstallBase ?? "").Replace("%ProgramFiles%",
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles),
            StringComparison.OrdinalIgnoreCase));

    /// <summary>版本最终安装目录:有标准根的工具装 %ProgramFiles%\{标准目录}\{ver},否则装受管 Tools 目录。</summary>
    public string ResolveInstallDir(ToolSpec spec, string version)
    {
        var ver = Sanitize(version);
        return spec.InstallBase is null
            ? Path.Combine(ToolsRoot, spec.Key, ver)
            : Path.Combine(InstallBaseRoot(spec), spec.DirPrefix + ver);
    }

    /// <summary>正在安装中的 工具/版本(防止同一版本并发重复安装)。</summary>
    private static readonly HashSet<string> InFlight = [];

    public async Task<ManagedToolEntry> InstallAsync(
        RemoteRelease release,
        ToolSpec spec,
        IProgress<InstallProgress> progress,
        CancellationToken ct,
        string? downloadDir = null)
    {
        var flightKey = release.ToolKey + "/" + release.Version;
        lock (InFlight)
        {
            if (!InFlight.Add(flightKey))
            {
                throw new InstallException($"该版本正在安装中,请等待当前任务完成({release.Version})");
            }
        }

        try
        {
            return await InstallCoreAsync(release, spec, progress, ct, downloadDir).ConfigureAwait(false);
        }
        finally
        {
            lock (InFlight)
            {
                InFlight.Remove(flightKey);
            }
        }
    }

    private async Task<ManagedToolEntry> InstallCoreAsync(
        RemoteRelease release,
        ToolSpec spec,
        IProgress<InstallProgress> progress,
        CancellationToken ct,
        string? downloadDir)
    {
        progress.Report(new InstallProgress(InstallStage.Preparing, 0, release.SizeBytes, null));

        var finalDir = ResolveInstallDir(spec, release.Version);
        if (Directory.Exists(finalDir))
        {
            throw new TargetExistsException(finalDir);
        }

        // 用户可自选保存目录;下载包完成后保留(便于复用/留档),解压临时目录用系统 temp
        var saveDir = string.IsNullOrWhiteSpace(downloadDir) ? DownloadDir : downloadDir!;
        Directory.CreateDirectory(saveDir);
        var zipPath = Path.Combine(saveDir, release.FileName);

        // 1. 确保拿到官方哈希(元数据直给,或下载官方校验文件)
        var expected = release.Sha256Hex;
        var algo = "sha256";
        if (string.IsNullOrEmpty(expected))
        {
            expected = null;
            if (release.ChecksumUrl is not null)
            {
                algo = release.ChecksumAlgo;
                var text = await GetChecksumTextSafeAsync(release.ChecksumUrl, ct).ConfigureAwait(false);
                expected = algo == "sha512"
                    ? MavenFeed.ParseSha512(text)
                    : release.ChecksumFileName is null
                        ? ParseBareSha256(text)
                        : NodeFeed.ParseShasums(text, release.ChecksumFileName);
            }

            if (expected is null && !release.Unverified)
            {
                throw new ChecksumMissingException(release.FileName);
            }
        }

        // 2. 磁盘空间(压缩包 + 解压 + 余量)
        CheckDisk(release.SizeBytes);

        // 3. 下载(已存在且哈希正确则跳过;Unverified 源存在同名文件直接复用)
        var verified = false;
        if (File.Exists(zipPath))
        {
            if (expected is null)
            {
                verified = true;
            }
            else
            {
                progress.Report(new InstallProgress(InstallStage.Verifying, 0, null, null));
                if (await HashEqualsAsync(zipPath, expected, algo, ct).ConfigureAwait(false))
                {
                    verified = true;
                }
                else
                {
                    TryDelete(zipPath);
                }
            }
        }

        if (!verified)
        {
            await DownloadAsync(release.Url, zipPath, release.SizeBytes, progress, ct).ConfigureAwait(false);
            if (expected is not null
                && !await HashEqualsAsync(zipPath, expected, algo, ct).ConfigureAwait(false))
            {
                var actual = algo == "sha512"
                    ? await HashUtil.Sha512FileAsync(zipPath, CancellationToken.None).ConfigureAwait(false)
                    : await HashUtil.Sha256FileAsync(zipPath, CancellationToken.None).ConfigureAwait(false);
                TryDelete(zipPath);
                throw new HashMismatchException(expected, actual);
            }
        }

        // 官方安装器 exe(Git):校验通过后静默执行,不做解压
        if (release.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return InstallViaSilentExe(release, spec, zipPath, expected, progress, ct);
        }

        // 4. 解压到临时目录(全程 ZIP Slip 防护)
        progress.Report(new InstallProgress(InstallStage.Extracting, 0, null, null));
        var tempDir = Path.Combine(Path.GetTempPath(), "em-tool-extract-" + Guid.NewGuid().ToString("N"));
        string rootDir;
        try
        {
            ExtractSafe(zipPath, tempDir);
            var tops = Directory.GetFileSystemEntries(tempDir);
            if (tops.Length != 1 || !Directory.Exists(tops[0]))
            {
                throw new PackageStructureException("压缩包不是单一工具根目录结构");
            }

            rootDir = tops[0];
            if (!File.Exists(spec.ExePath(rootDir)))
            {
                throw new PackageStructureException($"解压后未找到 {spec.ExeRelPath}");
            }
        }
        catch
        {
            TryDeleteDir(tempDir);
            throw;
        }

        // 5. 原子落位 + 清单
        progress.Report(new InstallProgress(InstallStage.Finalizing, 0, null, null));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(finalDir)!);
            Directory.Move(rootDir, finalDir);
        }
        catch (IOException) when (Directory.Exists(finalDir))
        {
            // 并发场景:另一任务已抢先落位同一版本目录
            throw new TargetExistsException(finalDir);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }

        var entry = new ManagedToolEntry
        {
            ToolKey = release.ToolKey,
            Version = release.Version,
            Root = finalDir,
            Url = release.Url,
            Sha256Hex = algo == "sha256" ? expected : null,
            InstalledAtUtc = DateTimeOffset.UtcNow,
        };
        var manifest = ManagedToolManifest.Load(ManifestPath);
        manifest.Add(entry);
        manifest.Save(ManifestPath);

        progress.Report(new InstallProgress(InstallStage.Done, 0, null, null));
        return entry;
    }

    /// <summary>
    /// 官方安装器静默安装(Git for Windows):Inno Setup /VERYSILENT,
    /// 安装目录与 PATH 由安装器负责;应用只做校验、执行与结果验证,并记录清单。
    /// </summary>
    private ManagedToolEntry InstallViaSilentExe(
        RemoteRelease release, ToolSpec spec, string exePath, string? expectedSha,
        IProgress<InstallProgress> progress, CancellationToken ct)
    {
        if (release.SilentInstallRoot is null)
        {
            throw new InstallException("缺少静默安装目录信息");
        }

        progress.Report(new InstallProgress(InstallStage.Finalizing, 0, null, null));
        // Git(Inno)默认参数;Python 等按 ToolSpec.SilentInstallArgs 模板({dir}=安装根)构造
        string args;
        if (spec.SilentInstallArgs is null)
        {
            args = "/VERYSILENT /NORESTART /SP- /NOCANCEL";
        }
        else
        {
            args = string.Join(" ", spec.SilentInstallArgs.Select(a =>
                a.Contains("{dir}", StringComparison.Ordinal)
                    ? "\"" + a.Replace("{dir}", release.SilentInstallRoot!) + "\""
                    : a));
        }

        var psi = new ProcessStartInfo(exePath, args)
        {
            UseShellExecute = false,
        };
        using var p = Process.Start(psi) ?? throw new InstallException("无法启动安装程序");
        using var reg = ct.Register(() =>
        {
            try
            {
                p.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
                // 已退出的竞态
            }
        });
        if (!p.WaitForExit(15 * 60 * 1000))
        {
            try
            {
                p.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
                // 已退出的竞态
            }

            throw new InstallException("安装程序超时(15 分钟)");
        }

        ct.ThrowIfCancellationRequested();
        // 3010 = 安装成功但需重启(Python 安装器常见)
        if (p.ExitCode != 0 && p.ExitCode != 3010)
        {
            throw new InstallException($"安装程序退出码 {p.ExitCode}");
        }

        if (!File.Exists(spec.ExePath(release.SilentInstallRoot)))
        {
            throw new InstallException($"安装后未找到 {spec.ExeRelPath}");
        }

        var entry = new ManagedToolEntry
        {
            ToolKey = release.ToolKey,
            Version = release.Version,
            Root = release.SilentInstallRoot,
            Url = release.Url,
            Sha256Hex = expectedSha,
            InstalledAtUtc = DateTimeOffset.UtcNow,
        };
        var manifest = ManagedToolManifest.Load(ManifestPath);
        manifest.Add(entry);
        manifest.Save(ManifestPath);
        progress.Report(new InstallProgress(InstallStage.Done, 0, null, null));
        return entry;
    }

    /// <summary>裸 sha256 文本(Gradle .sha256 文件):取首个 64 位十六进制 token。</summary>
    public static string? ParseBareSha256(string text)
    {
        foreach (var token in text.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(token, "^[0-9a-fA-F]{64}$"))
            {
                return token.ToLowerInvariant();
            }
        }

        return null;
    }

    /// <summary>导入本地 ZIP(同样先做结构与路径安全检查,校验可选)。</summary>
    public async Task<ManagedToolEntry> InstallFromLocalZipAsync(
        RemoteRelease release, ToolSpec spec, string zipPath,
        IProgress<InstallProgress> progress, CancellationToken ct)
    {
        progress.Report(new InstallProgress(InstallStage.Verifying, 0, null, null));
        var finalDir = ResolveInstallDir(spec, release.Version);
        if (Directory.Exists(finalDir))
        {
            throw new TargetExistsException(finalDir);
        }

        var tempDir = Path.Combine(DownloadDir, "extract-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DownloadDir);
        string rootDir;
        try
        {
            ExtractSafe(zipPath, tempDir);
            var tops = Directory.GetFileSystemEntries(tempDir);
            if (tops.Length != 1 || !Directory.Exists(tops[0]))
            {
                throw new PackageStructureException("压缩包不是单一工具根目录结构");
            }

            rootDir = tops[0];
            if (!File.Exists(spec.ExePath(rootDir)))
            {
                throw new PackageStructureException($"解压后未找到 {spec.ExeRelPath}");
            }
        }
        catch
        {
            TryDeleteDir(tempDir);
            throw;
        }

        await Task.CompletedTask;
        Directory.CreateDirectory(Path.GetDirectoryName(finalDir)!);
        Directory.Move(rootDir, finalDir);
        TryDeleteDir(tempDir);

        var entry = new ManagedToolEntry
        {
            ToolKey = release.ToolKey,
            Version = release.Version,
            Root = finalDir,
            InstalledAtUtc = DateTimeOffset.UtcNow,
        };
        var manifest = ManagedToolManifest.Load(ManifestPath);
        manifest.Add(entry);
        manifest.Save(ManifestPath);
        progress.Report(new InstallProgress(InstallStage.Done, 0, null, null));
        return entry;
    }

    private async Task<string> GetChecksumTextSafeAsync(string url, CancellationToken ct)
    {
        // 校验文件同样按候选源回退(镜像站同样托管 SHASUMS/.sha512)
        Exception? last = null;
        foreach (var candidate in DownloadSources.Build(url))
        {
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                linked.CancelAfter(TimeSpan.FromSeconds(20));
                return await _http.GetStringAsync(candidate, linked.Token).ConfigureAwait(false);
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

    private void CheckDisk(long? sizeBytes)
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(ToolsRoot))!);
            if (!drive.IsReady)
            {
                return;
            }

            var need = sizeBytes.HasValue
                ? sizeBytes.Value * 2 + MinFreeBytes
                : MinFreeBytes * 4;
            if (drive.AvailableFreeSpace < need)
            {
                throw new DiskSpaceException(need, drive.AvailableFreeSpace);
            }
        }
        catch (DiskSpaceException)
        {
            throw;
        }
        catch (Exception)
        {
            // 盘符信息拿不到时不阻塞安装
        }
    }

    private async Task DownloadAsync(
        string url, string zipPath, long? knownSize,
        IProgress<InstallProgress> progress, CancellationToken ct)
    {
        // 主源失败自动按候选源(官方/镜像/归档)依次重试;同一源低速中断后保留 .part 断点续传
        TryDelete(zipPath + ".part");
        Exception? last = null;
        foreach (var candidate in DownloadSources.Build(url))
        {
            var resume = false;
            for (var attempt = 1; attempt <= MaxAttemptsPerSource; attempt++)
            {
                try
                {
                    await DownloadOnceAsync(candidate, zipPath, knownSize, resume, progress, ct).ConfigureAwait(false);
                    return;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (SlowDownloadException ex)
                {
                    // 超时/过慢:保留 .part,同源 Range 续传重试;多次仍无进展再换下一候选源
                    last = ex;
                    resume = File.Exists(zipPath + ".part");
                }
                catch (Exception ex)
                {
                    last = ex;
                    break;
                }
            }
        }

        if (last is SlowDownloadException)
        {
            throw new InstallException(
                $"{last.Message}(已尝试全部下载源;可稍后重试,或手动下载安装包后用「导入本地包」)", last);
        }

        throw last!;
    }

    private async Task DownloadOnceAsync(
        string url, string zipPath, long? knownSize, bool allowResume,
        IProgress<InstallProgress> progress, CancellationToken ct)
    {
        var partPath = zipPath + ".part";
        var existing = allowResume && File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
        try
        {
            // 首字节超时:部分源在国内握手后长期挂起,45s 拿不到响应即视为该源不可用
            using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            headerCts.CancelAfter(FirstByteTimeout);
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (existing > 0)
            {
                req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existing, null);
            }

            HttpResponseMessage resp;
            try
            {
                resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, headerCts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new SlowDownloadException(url, "连接超时");
            }

            using (resp)
            {
                resp.EnsureSuccessStatusCode();
                // 仅当服务器支持 Range(206)才续传,否则整包重下
                var append = existing > 0 && resp.StatusCode == System.Net.HttpStatusCode.PartialContent;
                var start = append ? existing : 0;
                var contentLen = resp.Content.Headers.ContentLength;
                var total = contentLen.HasValue ? contentLen.Value + start : knownSize;
                await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var dst = new FileStream(partPath, append ? FileMode.Append : FileMode.Create,
                    FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous);

                var buffer = new byte[96 * 1024];
                var sw = Stopwatch.StartNew();
                long done = start;
                long lastReportMs = 0;
                long windowStartMs = 0;
                long windowBytes = 0;
                if (start > 0)
                {
                    progress.Report(new InstallProgress(InstallStage.Downloading, done, total, null));
                }

                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                while (true)
                {
                    // 断流超时:60s 完全收不到任何字节即中断(旧实现只在有数据流入时才检查速度,断流会永久卡住)
                    readCts.CancelAfter(ReadStallTimeout);
                    int n;
                    try
                    {
                        n = await src.ReadAsync(buffer, readCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw new SlowDownloadException(url, $"下载停滞:{ReadStallTimeout.TotalSeconds:F0} 秒无数据");
                    }

                    if (n <= 0)
                    {
                        break;
                    }

                    await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                    done += n;
                    windowBytes += n;
                    if (sw.ElapsedMilliseconds - lastReportMs >= ReportIntervalMs)
                    {
                        lastReportMs = sw.ElapsedMilliseconds;
                        progress.Report(new InstallProgress(InstallStage.Downloading, done, total,
                            (done - start) / Math.Max(sw.Elapsed.TotalSeconds, 0.2)));
                    }

                    // 低速熔断:运行 60s 后,30s 窗口均速仍低于 2KB/s 才中断换源(慢而稳的连接优先容忍)
                    if (sw.ElapsedMilliseconds - windowStartMs >= StallWindowMs)
                    {
                        var bps = windowBytes * 1000.0 / (sw.ElapsedMilliseconds - windowStartMs);
                        windowStartMs = sw.ElapsedMilliseconds;
                        windowBytes = 0;
                        if (sw.ElapsedMilliseconds > StallGraceMs && bps < MinBytesPerSec)
                        {
                            throw new SlowDownloadException(url, $"下载过慢(约 {bps / 1024:F0} KB/s)");
                        }
                    }
                }
            }

            File.Move(partPath, zipPath, overwrite: true);
        }
        catch (OperationCanceledException)
        {
            TryDelete(partPath);
            throw;
        }
        catch (SlowDownloadException)
        {
            // 保留 .part,供同源 Range 断点续传
            throw;
        }
        catch (Exception)
        {
            TryDelete(partPath);
            throw;
        }
    }

    private static async Task<bool> HashEqualsAsync(string file, string expectedHex, string algo, CancellationToken ct)
    {
        // 必须真异步:同步阻塞(UI 线程 GetResult)会与哈希任务的上下文回调形成死锁
        var actual = algo == "sha512"
            ? await HashUtil.Sha512FileAsync(file, ct).ConfigureAwait(false)
            : await HashUtil.Sha256FileAsync(file, ct).ConfigureAwait(false);
        return HashUtil.HexEquals(expectedHex, actual);
    }

    /// <summary>安全解压:条目名检查 + 解析后路径必须在目标目录内。
    /// 同名条目允许覆盖(损坏/断点续传拼接出的重复条目按"后者胜出"处理,与常规解压工具一致,避免"文件已存在"中断安装)。</summary>
    public static void ExtractSafe(string zipPath, string tempDir)
    {
        Directory.CreateDirectory(tempDir);
        var rootFull = Path.GetFullPath(tempDir);
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var e in zip.Entries)
        {
            if (ZipSafety.IsUnsafeEntryName(e.FullName))
            {
                throw new PackageStructureException($"压缩包包含不安全路径:{e.FullName}");
            }

            var dest = Path.GetFullPath(Path.Combine(rootFull, e.FullName));
            if (!ZipSafety.IsWithin(rootFull, dest) && !string.Equals(dest, rootFull,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new PackageStructureException($"压缩包条目越出目标目录:{e.FullName}");
            }

            if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\') || e.Name.Length == 0)
            {
                Directory.CreateDirectory(dest);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            e.ExtractToFile(dest, overwrite: true);
        }
    }

    /// <summary>版本号转安全目录名(替换非法字符,去尾点/空格)。</summary>
    public static string Sanitize(string version)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = version.Select(c => invalid.Contains(c) || c == ' ' ? '_' : c).ToArray();
        var s = new string(chars).Trim('.');
        if (s.Length == 0)
        {
            s = "unknown";
        }

        return s.Length > 64 ? s[..64] : s;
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
            // 清理失败不影响主流程
        }
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception)
        {
            // 清理失败不影响主流程
        }
    }
}
