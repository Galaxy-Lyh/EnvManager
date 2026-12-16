using System;

namespace EnvManager.Core.Install;

/// <summary>官方源上的一个可下载安装版本(仅 ZIP 归档,V1 不执行任何安装脚本)。</summary>
public sealed record RemoteRelease
{
    public required string ToolKey { get; init; }
    /// <summary>展示用版本号(如 17.0.13+11、22.11.0、3.9.9)。</summary>
    public required string Version { get; init; }
    /// <summary>ZIP 下载地址(官方源;镜像替换见 MirrorPolicy)。</summary>
    public required string Url { get; init; }
    /// <summary>下载保存的文件名。</summary>
    public required string FileName { get; init; }
    public long? SizeBytes { get; init; }
    /// <summary>官方元数据直接给出的 SHA256(十六进制);为 null 时下载期从 ChecksumUrl 获取。</summary>
    public string? Sha256Hex { get; init; }
    /// <summary>校验文件地址(SHASUMS256.txt 或 .sha512)。</summary>
    public string? ChecksumUrl { get; init; }
    /// <summary>在合并校验文件里要匹配的行文件名;null 表示校验文件只含裸哈希。</summary>
    public string? ChecksumFileName { get; init; }
    /// <summary>校验算法:"sha256" 或 "sha512"(ChecksumUrl 对应)。</summary>
    public string ChecksumAlgo { get; init; } = "sha256";

    public string SourceHost => Uri.TryCreate(Url, UriKind.Absolute, out var u) ? u.Host : "";
}
