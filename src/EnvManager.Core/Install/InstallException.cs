using System;

namespace EnvManager.Core.Install;

/// <summary>安装流程失败(界面按派生类型给出对应提示)。</summary>
public class InstallException : Exception
{
    public InstallException(string message) : base(message)
    {
    }

    public InstallException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>目标版本目录已存在,不允许覆盖。</summary>
public sealed class TargetExistsException : InstallException
{
    public TargetExistsException(string dir) : base($"目标目录已存在:{dir}")
    {
    }
}

/// <summary>哈希与官方校验值不一致,临时包已删除。</summary>
public sealed class HashMismatchException : InstallException
{
    public HashMismatchException(string expected, string actual)
        : base($"哈希校验失败(期望 {expected[..Math.Min(12, expected.Length)]}…,实际 {actual[..Math.Min(12, actual.Length)]}…)")
    {
    }
}

/// <summary>磁盘空间不足。</summary>
public sealed class DiskSpaceException : InstallException
{
    public DiskSpaceException(long needBytes, long freeBytes)
        : base($"磁盘空间不足:约需 {needBytes / 1024 / 1024} MB,剩余 {freeBytes / 1024 / 1024} MB")
    {
    }
}

/// <summary>ZIP 结构异常(ZIP Slip、非单根目录、缺少预期可执行文件)。</summary>
public sealed class PackageStructureException : InstallException
{
    public PackageStructureException(string message) : base(message)
    {
    }
}

/// <summary>官方校验文件缺少目标条目。</summary>
public sealed class ChecksumMissingException : InstallException
{
    public ChecksumMissingException(string fileName) : base($"官方校验文件中未找到 {fileName} 的哈希")
    {
    }
}

/// <summary>某候选源连接超时或持续过慢,已中断并尝试下一候选;全部候选如此则整体失败。</summary>
public sealed class SlowDownloadException : InstallException
{
    public SlowDownloadException(string url, string reason)
        : base($"{reason}:{new Uri(url).Host}")
    {
    }
}
