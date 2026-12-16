using System;
using EnvManager.Core.Environment;

namespace EnvManager.App.Services;

/// <summary>13.2 错误提示:结论 + 是否已回滚 + 错误码 + 技术详情,不得只显示"未知错误"。</summary>
public static class EnvErrorText
{
    public static string For(Exception ex) => ex switch
    {
        EnvConflictException cf => string.Format(UiResources.T("errConflict"), cf.Change.Name),
        EnvWriteException we => string.Format(UiResources.T("errWriteDetail"),
            we.Code, we.AppliedCount,
            we.RollbackFailures == 0
                ? UiResources.T("errAllRolledBack")
                : string.Format(UiResources.T("errRollbackErrors"), we.RollbackFailures),
            we.Message),
        _ => ex.Message,
    };
}
