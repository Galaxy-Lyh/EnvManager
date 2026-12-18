using System;
using System.IO;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using EnvManager.App.Services;
using EnvManager.Core.Environment;
using EnvManager.Core.Settings;
using EnvManager.Windows;
using Serilog;

namespace EnvManager.App;

/// <summary>应用入口:单实例、设置与日志初始化、全局异常捕获。</summary>
public partial class App : Application
{
    /// <summary>日志目录(诊断包与设置页“打开日志目录”共用)。</summary>
    public static string LogDirectory { get; } = Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData),
        "EnvManager", "logs");

    /// <summary>审计日志目录(写入事务的独立记录,14.1-2)。</summary>
    public static string AuditDirectory { get; } = Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData),
        "EnvManager", "audit");

    /// <summary>交互用户(启动时解析,各页面共用)。</summary>
    public static InteractiveUserResult InteractiveUser { get; private set; } = null!;

    /// <summary>设置锚定目录(与 settings.json 同目录;adapters.json 等附属文件共用)。</summary>
    public static string SettingsDirectory { get; private set; } = Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "EnvManager");

    // 持有到进程退出,GC 回收会释放互斥体,故必须是静态字段
    private static Mutex? _singleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        // 先解析交互用户:单实例隔离与设置目录都依赖它
        var user = InteractiveUserResolver.Resolve();
        InteractiveUser = user;
        var sid = user.Success ? user.Sid : WindowsIdentity.GetCurrent().User?.Value;

        // 单实例:按交互用户 SID 隔离,同一用户重复启动直接退出,避免多窗口互相覆盖
        _singleInstanceMutex = new Mutex(
            initiallyOwned: true, name: $@"Global\EnvManager.SingleInstance.{sid ?? "unknown"}", createdNew: out var isFirst);
        if (!isFirst)
        {
            MessageBox.Show("EnvManager 已在运行,请勿重复启动。\n(同一交互用户的多个窗口会互相覆盖环境变量草稿)",
                "EnvManager", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        // 设置锚定到交互用户的 LocalAppData(跨账户 UAC 时不写进管理员账户)
        var profile = ProfilePathResolver.Resolve(sid);
        SettingsDirectory = profile is not null
            ? Path.Combine(profile, @"AppData\Local\EnvManager")
            : Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData),
                "EnvManager", $"user-{sid ?? "unknown"}");
        SettingsStore.Configure(SettingsDirectory);

        var settings = SettingsStore.Load();
        AuditLog.Configure(AuditDirectory);

        ReconfigureLogging(settings.LogLevel);

        // 全局异常捕获:记录日志并给出可理解的提示,避免静默崩溃
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        UiResources.Apply(settings.Theme, settings.Language);

        Log.Information("EnvManager 启动 v{Version};进程账户={ProcessAccount};交互用户={Account}(SID={Sid},会话={Session},同账户={Same})",
            typeof(App).Assembly.GetName().Version, user.ProcessAccount, user.Account, user.Sid, user.SessionId, user.IsSameAsProcessUser);
        if (user.Error is not null)
        {
            Log.Warning("用户识别备注:{Error}", user.Error);
        }

        // 静默预取全部工具的版本列表(下载安装对话框秒开)
        EnvManager.App.Services.ReleasePrefetch.StartAll();

        base.OnStartup(e);
    }

    /// <summary>按设置重建 Serilog 文件日志(设置页保存日志级别后立即生效)。</summary>
    public static void ReconfigureLogging(string? level)
    {
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Is(ParseLevel(level))
            .WriteTo.File(
                Path.Combine(LogDirectory, "envmanager-.log"),
                rollingInterval: RollingInterval.Day,
                rollOnFileSizeLimit: true,
                fileSizeLimitBytes: 10 * 1024 * 1024,
                retainedFileCountLimit: 5,
                outputTemplate: "[{Timestamp:yyyy-MM-dd HH:mm:ss.fff}] [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }

    private static Serilog.Events.LogEventLevel ParseLevel(string? level) => level switch
    {
        "Verbose" => Serilog.Events.LogEventLevel.Verbose,
        "Debug" => Serilog.Events.LogEventLevel.Debug,
        "Warning" => Serilog.Events.LogEventLevel.Warning,
        "Error" => Serilog.Events.LogEventLevel.Error,
        _ => Serilog.Events.LogEventLevel.Information,
    };

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error(e.Exception, "UI 线程未处理异常");
        MessageBox.Show($"发生未处理的界面异常:\n{e.Exception.Message}\n\n详情已写入日志。",
            "EnvManager", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        Log.Fatal(e.ExceptionObject as Exception, "运行时致命异常(IsTerminating={Terminating})", e.IsTerminating);
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Log.Error(e.Exception, "后台任务未观察异常");
        e.SetObserved();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Information("EnvManager 退出");
        Log.CloseAndFlush();
        base.OnExit(e);
    }
}
