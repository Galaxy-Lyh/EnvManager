namespace EnvManager.Core.Environment;

/// <summary>环境变量写入入口(第 7 步:普通字符串类变量的增删改)。</summary>
public interface IEnvironmentWriter
{
    /// <summary>写入/覆盖一个变量。kind 仅支持 String 与 ExpandString。</summary>
    void SetValue(EnvVarScope scope, string? sid, string name, EnvVarKind kind, string value);

    /// <summary>删除一个变量;不存在时抛出异常。</summary>
    void DeleteValue(EnvVarScope scope, string? sid, string name);

    /// <summary>广播 WM_SETTINGCHANGE("Environment"),通知新开的终端等进程刷新。</summary>
    void BroadcastEnvironmentChange();
}
