using System;
using System.Collections.Generic;

namespace EnvManager.Core.Settings;

/// <summary>应用偏好设置(JSON 持久化,不含敏感数据)。</summary>
public sealed class AppSettings
{
    /// <summary>主题:"dark"、"light" 或 "system"(跟随系统)。</summary>
    public string Theme { get; set; } = "dark";

    /// <summary>界面语言:"zh" 或 "en"。</summary>
    public string Language { get; set; } = "zh";

    /// <summary>Node 下载镜像基地址(替换 https://nodejs.org/dist/ 前缀;校验仍走官方)。</summary>
    public string? NodeMirrorBase { get; set; }

    /// <summary>Maven 下载镜像基地址(替换 https://dlcdn.apache.org/maven/maven-3/ 前缀)。</summary>
    public string? MavenMirrorBase { get; set; }

    /// <summary>Java(Temurin)优先使用 GitHub Release 加速代理(Temurin 无官方国内镜像)。</summary>
    public bool JavaCnMirror { get; set; }

    /// <summary>选择"国内镜像"作为下载源的工具 key 列表(go/gradle/python 等)。</summary>
    public List<string> CnMirrorTools { get; set; } = [];

    /// <summary>.NET 运行库下载优先使用华为云镜像。</summary>
    public bool DotNetCnMirror { get; set; }

    /// <summary>收藏的变量,格式 "user|NAME" / "system|NAME"。</summary>
    public List<string> Favorites { get; set; } = [];

    /// <summary>运行日志级别:"Verbose"/"Debug"/"Information"/"Warning"/"Error"。</summary>
    public string LogLevel { get; set; } = "Information";

    /// <summary>自动更新的 GitHub 仓库,格式 "owner/repo";留空则不检查更新。</summary>
    public string? UpdateRepo { get; set; } = "Galaxy-Lyh/EnvManager";

    /// <summary>更新通道:"stable"(仅正式版)或 "prerelease"(含预发布)。</summary>
    public string UpdateChannel { get; set; } = "stable";

    /// <summary>启动时自动检查更新(开关打开则每次启动都查,失败静默)。</summary>
    public bool CheckUpdateOnStart { get; set; } = true;

    /// <summary>安装包/工具下载的自定义目录;留空使用 %ProgramData%\EnvManager\downloads。</summary>
    public string? DownloadDirectory { get; set; }

    /// <summary>上次检查更新的时间(记录用,不再节流)。</summary>
    public DateTimeOffset? LastUpdateCheckAt { get; set; }
}
