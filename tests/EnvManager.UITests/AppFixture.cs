using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.UIA3;

namespace EnvManager.UITests;

/// <summary>启动真实应用并共享一个窗口实例给全部冒烟用例(同集合内 xUnit 串行执行)。</summary>
public sealed class AppFixture : IDisposable
{
    public Application App { get; }
    public UIA3Automation Automation { get; }
    public Window Window { get; }
    public int ProcessId => App.ProcessId;

    public AppFixture()
    {
        App = Application.Launch(LocateExe());
        Automation = new UIA3Automation();
        // 首次冷启动要等设置加载 + 首页扫描,给足时间
        Window = App.GetMainWindow(Automation, TimeSpan.FromSeconds(90));
        Window.SetForeground();
    }

    /// <summary>定位被测 exe:优先环境变量 ENVMANAGER_EXE,否则从测试输出目录向上找构建产物。</summary>
    public static string LocateExe()
    {
        var env = Environment.GetEnvironmentVariable("ENVMANAGER_EXE");
        if (!string.IsNullOrEmpty(env) && File.Exists(env))
        {
            return Path.GetFullPath(env);
        }

        var dir = AppContext.BaseDirectory;
        for (var i = 0; i < 8 && dir is not null; i++)
        {
            var candidate = Path.Combine(dir,
                @"src\EnvManager.App\bin\x64\Debug\net10.0-windows\EnvManager.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new FileNotFoundException(
            "找不到 EnvManager.App.exe,请先构建 Debug|x64,或设置环境变量 ENVMANAGER_EXE");
    }

    /// <summary>轮询等待元素出现(容忍异步扫描/渲染)。</summary>
    public AutomationElement? WaitUntil(Func<AutomationElement?> probe, int timeoutMs = 15000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            var el = probe();
            if (el is { IsAvailable: true })
            {
                return el;
            }

            Thread.Sleep(250);
        }

        return probe();
    }

    public AutomationElement? FindByName(string name) =>
        Window.FindFirstDescendant(cf => cf.ByName(name));

    public AutomationElement? FindCheckBox(string name) =>
        Window.FindFirstDescendant(cf => cf.ByControlType(ControlType.CheckBox).And(cf.ByName(name)));

    /// <summary>按子串查找文本元素(用于动态告警文案)。</summary>
    public AutomationElement? FindTextContaining(string part) =>
        Window.FindAllDescendants(cf => cf.ByControlType(ControlType.Text))
            .FirstOrDefault(t => t.Name is not null && t.Name.Contains(part, StringComparison.OrdinalIgnoreCase));

    /// <summary>按钮优先 Invoke 模式,纯文本元素退回"窗口置前 + 鼠标坐标"点击(避免被其他窗口遮挡)。</summary>
    public void Click(AutomationElement el)
    {
        var invoke = el.Patterns.Invoke.PatternOrDefault;
        if (invoke is not null)
        {
            invoke.Invoke();
            return;
        }

        Window.SetForeground();
        Thread.Sleep(120);
        Mouse.Click(el.GetClickablePoint());
    }

    /// <summary>点击左侧导航并等页面切换稳定。优先 SelectionItem 模式(不依赖鼠标坐标与窗口层级)。</summary>
    public void NavigateTo(string navTitle)
    {
        var list = Window.FindFirstDescendant(cf => cf.ByAutomationId("NavList"));
        if (list is not null)
        {
            var items = list.FindAllChildren(cf => cf.ByControlType(ControlType.ListItem));
            foreach (var it in items)
            {
                var hit = it.FindAllDescendants(cf => cf.ByControlType(ControlType.Text))
                    .Any(t => t.Name == navTitle);
                if (!hit)
                {
                    continue;
                }

                var sel = it.Patterns.SelectionItem.PatternOrDefault;
                if (sel is not null)
                {
                    sel.Select();
                }
                else
                {
                    Click(it);
                }

                Thread.Sleep(800);
                return;
            }
        }

        var el = WaitUntil(() => FindByName(navTitle), 10000)
                 ?? throw new InvalidOperationException($"导航项未找到: {navTitle}");
        Click(el);
        Thread.Sleep(800);
    }

    /// <summary>应用进程是否弹出了异常对话框(标题恰为 "EnvManager" 的可见窗口)。
    /// 用 Win32 枚举而非 UIA:后者在目标线程有模态循环时可能阻塞。</summary>
    public bool HasErrorDialog() =>
        Win32.FindVisibleWindow((uint)ProcessId, "EnvManager") != IntPtr.Zero;

    public void Dispose()
    {
        try
        {
            if (!App.HasExited)
            {
                App.Close();
                App.WaitWhileMainHandleIsMissing(TimeSpan.FromSeconds(3));
            }
        }
        catch
        {
            // 关闭失败直接强杀
        }

        try
        {
            if (!App.HasExited)
            {
                App.Kill();
            }
        }
        catch
        {
            // 进程可能已自然退出
        }

        App.Dispose();
        Automation.Dispose();
    }
}

[CollectionDefinition("UI 冒烟")]
public class UiCollection : ICollectionFixture<AppFixture>;
