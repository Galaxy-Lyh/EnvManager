using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using Xunit;

namespace EnvManager.UITests;

/// <summary>只读冒烟测试:验证启动、七个页面导航、本轮新功能(系统级勾选框、更新卡片、
/// 下载目录/日志级别、主题三态、单实例保护)。不做任何写入环境变量的操作。</summary>
[Collection("UI 冒烟")]
public class SmokeTests
{
    private readonly AppFixture _fx;

    public SmokeTests(AppFixture fx) => _fx = fx;

    [Fact]
    public void T01_主窗口启动并显示标题()
    {
        // 标题随界面语言变化:zh=系统环境管理器 / en=EnvManager
        Assert.True(
            _fx.Window.Title.Contains("EnvManager") || _fx.Window.Title.Contains("系统环境管理器"),
            $"窗口标题异常: {_fx.Window.Title}");
        Assert.False(_fx.Window.IsOffscreen);
    }

    [Theory]
    [InlineData("概览")]
    [InlineData("环境检测")]
    [InlineData("Path 管理")]
    [InlineData("版本管理")]
    [InlineData("变量管理")]
    [InlineData("操作历史")]
    [InlineData("设置")]
    public void T02_七个导航页均可切换且不弹异常(string page)
    {
        _fx.NavigateTo(page);
        Assert.False(_fx.HasErrorDialog(), $"切换到「{page}」后出现异常弹窗");
    }

    [Fact]
    public void T03_版本页每组有系统级切换勾选框()
    {
        _fx.NavigateTo("版本管理");
        // 扫描是异步的:复选框在扫描完成后才建卡
        var cb = _fx.WaitUntil(() => _fx.FindCheckBox("系统级(所有用户)"), 60000);
        Assert.NotNull(cb);
        var all = _fx.Window.FindAllDescendants(cf => cf.ByControlType(ControlType.CheckBox))
            .Where(c => c.Name == "系统级(所有用户)").ToList();
        Assert.True(all.Count >= 3, $"预期 Java/Maven/Node 三组各有勾选框,实际 {all.Count} 个");
    }

    [Fact]
    public void T04_版本页显示遮蔽告警_nvm提示()
    {
        _fx.NavigateTo("版本管理");
        // 注意:此用例依赖本机装有 nvm-windows(用户环境),换机需调整
        var hint = _fx.WaitUntil(() => _fx.FindTextContaining("nvm-windows"), 60000);
        Assert.NotNull(hint);
        Assert.Contains("PATH", hint!.Name);
    }

    [Fact]
    public void T05_设置页含自动更新卡片与镜像新字段()
    {
        _fx.NavigateTo("设置");
        Assert.NotNull(_fx.WaitUntil(() => _fx.FindByName("自动更新"), 10000));
        Assert.NotNull(_fx.FindByName("检查更新"));
        Assert.NotNull(_fx.FindByName("修改位置"));
        Assert.NotNull(_fx.FindByName("每次启动时检查新版本"));
    }

    [Fact]
    public void T06_Path页正常加载()
    {
        _fx.NavigateTo("Path 管理");
        Assert.NotNull(_fx.WaitUntil(() => _fx.FindByName("智能清理"), 15000));
        Assert.NotNull(_fx.FindByName("编辑原始文本"));
    }

    [Fact]
    public void T07_主题按钮三态循环不崩溃()
    {
        var btn = _fx.Window.FindFirstDescendant(cf => cf.ByAutomationId("ThemeToggleBtn"));
        Assert.NotNull(btn);
        for (var i = 0; i < 3; i++)
        {
            _fx.Click(btn!);
            Thread.Sleep(700);
        }

        // 循环三态后回到原主题;窗口应仍然可用且无异常弹窗
        Assert.False(_fx.HasErrorDialog());
        Assert.NotNull(_fx.Window.FindFirstDescendant(cf => cf.ByAutomationId("NavList")));
    }

    [Fact]
    public void T08_单实例_第二实例弹提示且退出()    {
        using var p2 = Process.Start(new ProcessStartInfo(AppFixture.LocateExe())
        {
            UseShellExecute = true,
        })!;

        try
        {
            // 第二实例应只弹提示框(标题恰为 EnvManager),不创建主窗口。
            // 用 Win32 枚举找窗口并 PostMessage 关闭,避免 UIA 对模态弹窗查询挂死。
            var sw = Stopwatch.StartNew();
            nint dialog = IntPtr.Zero;
            while (sw.ElapsedMilliseconds < 25000 && dialog == IntPtr.Zero)
            {
                dialog = Win32.FindVisibleWindow((uint)p2.Id, "EnvManager");
                if (dialog == IntPtr.Zero)
                {
                    Thread.Sleep(300);
                }
            }

            Assert.True(dialog != IntPtr.Zero, "第二实例未弹出单实例提示框");
            Assert.True(Win32.CloseWindow(dialog), "关闭提示框失败(第二实例可能无响应)");

            var swExit = Stopwatch.StartNew();
            while (swExit.ElapsedMilliseconds < 8000 && !p2.HasExited)
            {
                p2.Refresh();
                Thread.Sleep(200);
            }

            Assert.True(p2.HasExited, "关闭提示后第二实例应自动退出");
        }
        finally
        {
            if (!p2.HasExited)
            {
                p2.Kill(entireProcessTree: true);
            }
        }
    }

    [Fact]
    public void T09_运行库页卡片列表()
    {
        _fx.NavigateTo("运行库");
        // 页面要联网拉 .NET 官方元数据,卡片渲染可能偏慢;只断言关键卡片,不断言状态内容
        Assert.NotNull(_fx.WaitUntil(() => _fx.FindByName("Microsoft Visual C++ 2015-2022 Redistributable"), 60000));
        Assert.NotNull(_fx.FindByName(".NET Framework 4.8"));
        Assert.NotNull(_fx.FindByName("全部安装"));
    }
}
