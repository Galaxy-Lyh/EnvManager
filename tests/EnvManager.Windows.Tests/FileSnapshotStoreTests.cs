using System;
using System.IO;
using System.Linq;
using System.Text;
using EnvManager.Core.Environment;
using EnvManager.Windows;
using Xunit;

namespace EnvManager.Windows.Tests;

public class FileSnapshotStoreTests : IDisposable
{
    private readonly string _userDir = Path.Combine(Path.GetTempPath(), "envm-user-" + Guid.NewGuid().ToString("N"));
    private readonly string _sysDir = Path.Combine(Path.GetTempPath(), "envm-sys-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_userDir, true); Directory.Delete(_sysDir, true); } catch { }
    }

    private static EnvTransaction Tx(EnvVarScope scope, string name, string oldV, string newV, DateTimeOffset time) => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Time = time,
        Title = $"修改变量 {name}",
        Scope = scope,
        Changes = [new EnvChange { Scope = scope, Name = name, Old = new(EnvVarKind.String, oldV), New = new(EnvVarKind.String, newV) }],
    };

    [Fact]
    public void Roundtrip_PreservesValues()
    {
        var store = new FileSnapshotStore(_userDir, _sysDir, restrictSystemAcl: false);
        store.Save(Tx(EnvVarScope.User, "A", "1", "2", DateTimeOffset.Now));
        store.Save(Tx(EnvVarScope.System, "Path", "%SystemRoot%\\a", "%SystemRoot%\\b", DateTimeOffset.Now));

        var all = store.LoadAll();
        Assert.Equal(2, all.Count);
        Assert.Contains(all, t => t.Scope == EnvVarScope.System
            && t.Changes[0].New!.Value == "%SystemRoot%\\b");
    }

    [Fact]
    public void Sensitive_Value_Not_PlainText_On_Disk()
    {
        var store = new FileSnapshotStore(_userDir, _sysDir, restrictSystemAcl: false);
        const string secret = "Sup3rS3cret!";
        store.Save(Tx(EnvVarScope.User, "API_TOKEN", "a", secret, DateTimeOffset.Now));

        var file = Directory.GetFiles(_userDir, "*.json").Single();
        Assert.DoesNotContain(secret, File.ReadAllText(file, Encoding.UTF8));

        // 但本进程能解回原值
        var loaded = store.LoadAll().Single();
        Assert.Equal(secret, loaded.Changes[0].New!.Value);
    }

    [Fact]
    public void Retention_Keeps_Ten_Per_Scope()
    {
        var store = new FileSnapshotStore(_userDir, _sysDir, restrictSystemAcl: false);
        var t0 = DateTimeOffset.Now.AddMinutes(-100);
        for (var i = 0; i < 13; i++)
        {
            store.Save(Tx(EnvVarScope.User, "V", "a", $"b{i}", t0.AddMinutes(i)));
        }

        Assert.Equal(10, Directory.GetFiles(_userDir, "*.json").Length);
        var all = store.LoadAll();
        Assert.Equal(10, all.Count);
        Assert.Equal("b12", all[0].Changes[0].New!.Value); // 最新在前,旧的 3 份被清理
    }
}
