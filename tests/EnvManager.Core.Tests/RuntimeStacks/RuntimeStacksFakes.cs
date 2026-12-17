using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EnvManager.Core.Tools;

namespace EnvManager.Core.Tests.RuntimeStacks;

/// <summary>目录/文件假探测:ListDirectories 返回完整路径(与 Windows 层 FileSystemProbe 一致)。</summary>
internal sealed class FakeFs : IFileSystemProbe
{
    private readonly HashSet<string> _files;
    private readonly HashSet<string> _dirs;

    public FakeFs(IEnumerable<string> files, IEnumerable<string> dirs)
    {
        _files = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
        _dirs = new HashSet<string>(dirs, StringComparer.OrdinalIgnoreCase);
    }

    public bool FileExists(string path) => _files.Contains(path);
    public bool DirectoryExists(string path) => _dirs.Contains(path);
    public DateTime LastWriteTime(string path) => DateTime.UtcNow;

    public IReadOnlyList<string> ListDirectories(string path) =>
        _dirs.Where(d => string.Equals(
                Path.GetDirectoryName(d!.TrimEnd('\\', '/')),
                path.TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase))
            .ToList();
}

/// <summary>按 "文件名 + 首个参数" 匹配的假进程执行器。</summary>
internal sealed class FakeRunner : IProcessRunner
{
    private readonly Dictionary<string, ProcessResult> _byKey;

    public FakeRunner(Dictionary<string, ProcessResult>? byKey = null) =>
        _byKey = byKey ?? [];

    /// <summary>注册一次调用:fileName 与 args[0] 组合为键(无参数时用 fileName)。</summary>
    public FakeRunner Register(string fileName, string? firstArg, ProcessResult result)
    {
        _byKey[Key(fileName, firstArg)] = result;
        return this;
    }

    public ProcessResult Run(string fileName, IReadOnlyList<string> args, int timeoutMs,
        IReadOnlyDictionary<string, string?>? env = null) =>
        _byKey.TryGetValue(
            Key(fileName, args.Count > 0 ? args[0] : null),
            out var r)
            ? r
            : new ProcessResult(false, 1, "", "no fake entry");

    private static string Key(string fileName, string? firstArg) =>
        firstArg is null ? fileName : fileName + " " + firstArg;
}

internal static class FakeResults
{
    public static ProcessResult Ok(string stdout = "", string stderr = "") =>
        new(false, 0, stdout, stderr);
}
