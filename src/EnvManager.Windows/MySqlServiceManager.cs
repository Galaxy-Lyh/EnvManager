using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceProcess;
using EnvManager.Core.Services;
using Microsoft.Win32;

namespace EnvManager.Windows;

/// <summary>基于 Windows Service API 的 MySQL 服务管理:只发标准控制命令,超时后回读真实状态,不强杀进程。</summary>
public sealed class MySqlServiceManager : IWindowsServiceManager
{
    public IReadOnlyList<WindowsServiceInfo> ListMySqlServices()
    {
        var result = new List<WindowsServiceInfo>();
        foreach (var sc in ServiceController.GetServices())
        {
            if (!MySqlServiceFilter.IsMySql(sc.ServiceName, sc.DisplayName))
            {
                continue;
            }

            result.Add(new WindowsServiceInfo
            {
                Name = sc.ServiceName,
                DisplayName = sc.DisplayName,
                State = Map(sc.Status),
                StartType = QueryStartType(sc.ServiceName),
            });
        }

        result.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return result;
    }

    public ServiceState GetState(string name)
    {
        using var sc = Open(name);
        return sc is null ? ServiceState.NotFound : Map(sc.Status);
    }

    public ServiceState Start(string name, int timeoutMs)
    {
        using var sc = Open(name) ?? throw new InvalidOperationException($"服务不存在:{name}");
        if (sc.Status == ServiceControllerStatus.Running)
        {
            return ServiceState.Running;
        }

        if (sc.Status is not ServiceControllerStatus.Stopped and not ServiceControllerStatus.Paused)
        {
            return Map(sc.Status); // 正在过渡态,不重复发命令
        }

        sc.Start();
        return Wait(sc, ServiceControllerStatus.Running, timeoutMs);
    }

    public ServiceState Stop(string name, int timeoutMs)
    {
        using var sc = Open(name) ?? throw new InvalidOperationException($"服务不存在:{name}");
        if (sc.Status == ServiceControllerStatus.Stopped)
        {
            return ServiceState.Stopped;
        }

        if (sc.Status is not ServiceControllerStatus.Running and not ServiceControllerStatus.Paused)
        {
            return Map(sc.Status);
        }

        sc.Stop();
        return Wait(sc, ServiceControllerStatus.Stopped, timeoutMs);
    }

    public ServiceState Restart(string name, int timeoutMs)
    {
        var stopped = Stop(name, timeoutMs);
        if (stopped is not ServiceState.Stopped)
        {
            // 停止超时或本就不在运行:不再发启动命令,交由界面刷新真实状态
            return stopped;
        }

        return Start(name, timeoutMs);
    }

    private static ServiceController? Open(string name)
    {
        var sc = ServiceController.GetServices()
            .FirstOrDefault(s => string.Equals(s.ServiceName, name, StringComparison.OrdinalIgnoreCase));
        return sc;
    }

    private static ServiceState Wait(ServiceController sc, ServiceControllerStatus target, int timeoutMs)
    {
        try
        {
            sc.WaitForStatus(target, TimeSpan.FromMilliseconds(timeoutMs));
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // 等待期间服务状态查询失败,回读一次
        }
        catch (InvalidOperationException)
        {
            // 超时:回读当前真实状态返回
        }

        try
        {
            sc.Refresh();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // 忽略回读失败
        }

        return sc.Status == target ? Map(sc.Status)
            : sc.Status is ServiceControllerStatus.StartPending or ServiceControllerStatus.StopPending
                or ServiceControllerStatus.ContinuePending or ServiceControllerStatus.PausePending
                ? ServiceState.Pending
                : Map(sc.Status);
    }

    private static ServiceState Map(ServiceControllerStatus status) => status switch
    {
        ServiceControllerStatus.Running => ServiceState.Running,
        ServiceControllerStatus.Stopped => ServiceState.Stopped,
        ServiceControllerStatus.Paused => ServiceState.Paused,
        ServiceControllerStatus.StartPending or ServiceControllerStatus.StopPending
            or ServiceControllerStatus.ContinuePending or ServiceControllerStatus.PausePending => ServiceState.Pending,
        _ => ServiceState.Unknown,
    };

    private static ServiceStartType QueryStartType(string serviceName)
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Default);
            using var key = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + serviceName);
            var v = key?.GetValue("Start") as int?;
            return v switch
            {
                0 => ServiceStartType.Boot,
                1 => ServiceStartType.System,
                2 => ServiceStartType.Automatic,
                3 => ServiceStartType.Manual,
                4 => ServiceStartType.Disabled,
                _ => ServiceStartType.Unknown,
            };
        }
        catch (Exception)
        {
            return ServiceStartType.Unknown;
        }
    }
}
