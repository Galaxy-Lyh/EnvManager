using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;

namespace EnvManager.Core.RuntimeStacks;

/// <summary>dxdiag XML 中的一块显卡信息。</summary>
public sealed record GpuInfo(
    string? Name,
    string? DriverVersion,
    string? DriverDate,
    string? WddmVersion);

/// <summary>dxdiag XML 报告的摘要。</summary>
public sealed record DxdiagInfo(
    string? OsVersion,
    string? DxDiagVersion,
    string? DirectXVersion,
    IReadOnlyList<GpuInfo> Gpus);

/// <summary>
/// DirectX 旧版运行库检测(24.5):以已知 DLL 在 System32/SysWOW64 的存在性为准;
/// "文件已发现"不等于完整可用。dxdiag XML 提供系统/显卡上下文。
/// </summary>
public static class DirectXDetector
{
    /// <summary>旧版 D3DX/XAudio/XInput 关键 DLL。</summary>
    public static readonly string[] KnownLegacyDlls =
    [
        "D3DX9_43.dll",
        "D3DX10_43.dll",
        "D3DX11_43.dll",
        "XAudio2_7.dll",
        "XInput1_3.dll",
        "XACTEngine3_7.dll",
    ];

    /// <summary>逐 DLL × 架构探测;存在→Installed(附文件版本证据),缺失→NotInstalled。</summary>
    public static List<RuntimeProduct> DetectLegacy(RuntimeDetectionContext ctx)
    {
        var rows = new List<RuntimeProduct>();
        foreach (var dll in KnownLegacyDlls)
        {
            foreach (var (arch, sysDir) in new[]
                     {
                         (RuntimeArch.X64, ctx.System32),
                         (RuntimeArch.X86, ctx.SysWow64),
                     })
            {
                if (sysDir is null)
                {
                    continue;
                }

                var path = Path.Combine(sysDir, dll);
                var stem = Path.GetFileNameWithoutExtension(dll).ToLowerInvariant();
                var exists = ctx.Fs.FileExists(path);
                var fileVersion = exists ? ctx.FileVersionProbe?.Invoke(path) : null;
                var evidence = new List<string>();
                if (exists)
                {
                    evidence.Add($"文件已发现: {path}");
                    evidence.Add(fileVersion is not null
                        ? $"文件版本: {fileVersion}"
                        : "文件版本未知(文件已发现不等于完整可用)");
                }

                rows.Add(new RuntimeProduct
                {
                    Id = $"dx-{stem}-{(arch == RuntimeArch.X64 ? "x64" : "x86")}",
                    DisplayName = dll,
                    Version = fileVersion ?? "-",
                    Kind = RuntimeKind.DirectXLegacy,
                    Architecture = arch,
                    Status = exists ? RuntimeDetectionStatus.Installed : RuntimeDetectionStatus.NotInstalled,
                    InstalledVersion = fileVersion,
                    InstallLocation = exists ? sysDir : null,
                    Evidence = evidence,
                });
            }
        }

        return rows;
    }

    /// <summary>
    /// DirectX End-User Runtimes(June 2010)自解压包:外层参数 {dir} 为解压目录占位,
    /// 内层 DXSETUP.exe 用 /silent。
    /// </summary>
    public static RuntimePackage DxdiagPackage() => new()
    {
        ProductId = "directx-legacy-enduser",
        DisplayName = "DirectX End-User Runtimes (June 2010)",
        Arch = RuntimeArch.X64,
        Kind = RuntimeKind.DirectXLegacy,
        Url = "https://download.microsoft.com/download/8/4/B/84B9EFFD-0EF1-4A82-8EA1-6C837D5AE12F/directx_redist.exe",
        FileName = "directx_redist.exe",
        ExtractThenRun = "DXSETUP.exe",
        Arguments = ["/Q", "/T:\"{dir}\""],
        InnerArguments = ["/silent"],
    };
}

/// <summary>dxdiag /x XML 报告宽松解析;损坏返回 null。</summary>
public static class DxdiagReport
{
    /// <summary>
    /// 收集所有 SystemItem Name/Value:Operating System / DxDiag Version / DirectX Version;
    /// 遇到 Card Name 开新 GPU,后续 Driver Version / Driver Date / WDDM Version / Chip Type 归入当前 GPU。
    /// </summary>
    public static DxdiagInfo? Parse(string xmlContent)
    {
        if (string.IsNullOrWhiteSpace(xmlContent))
        {
            return null;
        }

        try
        {
            string? os = null;
            string? dxdiagVersion = null;
            string? directXVersion = null;
            var gpus = new List<GpuInfo>();
            GpuInfo? current = null;

            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                IgnoreComments = true,
            };

            using var reader = XmlReader.Create(new StringReader(xmlContent), settings);
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                switch (reader.LocalName)
                {
                    case "SystemItem":
                    {
                        var name = reader.GetAttribute("Name");
                        var value = reader.GetAttribute("Value");
                        if (name is null)
                        {
                            break;
                        }

                        switch (name)
                        {
                            case "Operating System":
                                os = value;
                                break;
                            case "DxDiag Version":
                                dxdiagVersion = value;
                                break;
                            case "DirectX Version":
                                directXVersion = value;
                                break;
                            case "Card Name":
                            case "Display Adapter Name":
                                gpus.Add(new GpuInfo(value, null, null, null));
                                current = gpus[^1];
                                break;
                            case "Driver Version" when current is not null:
                                gpus[^1] = current with { DriverVersion = value };
                                current = gpus[^1];
                                break;
                            case "Driver Date" when current is not null:
                                gpus[^1] = current with { DriverDate = value };
                                current = gpus[^1];
                                break;
                            case "WDDM Version" when current is not null:
                                gpus[^1] = current with { WddmVersion = value };
                                current = gpus[^1];
                                break;
                        }

                        break;
                    }
                    case "DxDiagVersion" when dxdiagVersion is null:
                        dxdiagVersion = reader.ReadElementContentAsString();
                        break;
                    case "DirectXVersion" when directXVersion is null:
                        directXVersion = reader.ReadElementContentAsString();
                        break;
                }
            }

            if (os is null && dxdiagVersion is null && directXVersion is null && gpus.Count == 0)
            {
                return null;
            }

            return new DxdiagInfo(os, dxdiagVersion, directXVersion, gpus);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
