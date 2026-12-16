using System;

namespace EnvManager.Core.Install;

/// <summary>
/// 镜像只负责传输:把官方基地址前缀替换为镜像基地址,路径后缀保持不变;
/// 哈希仍来自官方元数据,镜像不改变校验逻辑。
/// </summary>
public static class MirrorPolicy
{
    /// <summary>url 以 officialBase 开头且 mirrorBase 非空时替换前缀,否则原样返回。</summary>
    public static string Apply(string url, string? officialBase, string? mirrorBase)
    {
        if (string.IsNullOrWhiteSpace(mirrorBase) || string.IsNullOrEmpty(url)
            || string.IsNullOrEmpty(officialBase))
        {
            return url;
        }

        if (!url.StartsWith(officialBase, StringComparison.OrdinalIgnoreCase))
        {
            return url;
        }

        var mb = mirrorBase.TrimEnd('/');
        return mb + "/" + url[officialBase.Length..];
    }
}
