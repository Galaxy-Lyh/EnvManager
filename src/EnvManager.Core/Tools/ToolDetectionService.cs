using System;
using System.Collections.Generic;
using System.Linq;

namespace EnvManager.Core.Tools;

/// <summary>顺序运行所有检测器;单个检测器异常不影响其余。</summary>
public sealed class ToolDetectionService
{
    public ToolDetectionService(IEnumerable<IToolDetector>? detectors = null)
    {
        Detectors = (detectors ?? ToolDetectors.CreateDefault()).ToList();
    }

    public IReadOnlyList<IToolDetector> Detectors { get; }

    public List<ToolInfo> DetectAll(ToolDetectionContext ctx)
    {
        var result = new List<ToolInfo>();
        foreach (var d in Detectors)
        {
            ToolInfo info;
            try
            {
                info = d.Detect(ctx);
            }
            catch (Exception ex)
            {
                info = new ToolInfo
                {
                    Key = d.Key, Name = d.Key, Status = ToolStatus.CommandFailed, Detail = ex.Message,
                };
            }

            result.Add(info);
        }

        return result;
    }
}
