using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EnvManager.Core.RuntimeStacks;
using Xunit;

namespace EnvManager.Core.Tests.RuntimeStacks;

/// <summary>24.3 方式 B:适配器清单读写与哈希确认。</summary>
public class RuntimeAdaptersTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "em-rt-adapters-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
            {
                Directory.Delete(_dir, recursive: true);
            }
        }
        catch (Exception)
        {
            // 尽力清理
        }
    }

    [Fact]
    public void Load_MissingFile_Empty() =>
        Assert.Empty(RuntimeAdapters.Load(Path.Combine(_dir, "nope.json")));

    [Theory]
    [InlineData("{ corrupt")]
    [InlineData("[ 1, 2, 3 ]")]
    public void Load_Corrupt_EmptyNotThrow(string content)
    {
        var path = Path.Combine(_dir, "bad.json");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(path, content);
        Assert.Empty(RuntimeAdapters.Load(path));
    }

    [Fact]
    public void SaveThenLoad_RoundTrip()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "adapters.json");
        var items = new List<RuntimeAdapterConfig>
        {
            new()
            {
                Id = "vendor-tool",
                DisplayName = "Vendor Tool Runtime",
                ExecutablePath = @"C:\temp\vendor.exe",
                Sha256 = "ab12",
                Arguments = ["/quiet", "/log", "{log}"],
                SuccessExitCodes = [0, 3010, 1638],
                RequiresRebootExitCodes = [3010],
                VerifiedBy = "张三",
            },
        };
        RuntimeAdapters.Save(path, items);
        var loaded = Assert.Single(RuntimeAdapters.Load(path));
        Assert.Equal("vendor-tool", loaded.Id);
        Assert.Equal(@"C:\temp\vendor.exe", loaded.ExecutablePath);
        Assert.Equal("ab12", loaded.Sha256);
        Assert.Contains("{log}", loaded.Arguments);
        Assert.Contains(1638, loaded.SuccessExitCodes);
        Assert.Equal("张三", loaded.VerifiedBy);
    }

    [Fact]
    public void HashMatches()
    {
        var cfg = new RuntimeAdapterConfig
        {
            Id = "a", DisplayName = "A", ExecutablePath = @"C:\x\a.exe", Sha256 = "ABCD",
        };
        Assert.False(RuntimeAdapters.HashMatches(cfg, null));
        Assert.False(RuntimeAdapters.HashMatches(cfg with { Sha256 = null }, _ => "abcd"));
        Assert.True(RuntimeAdapters.HashMatches(cfg, _ => "abcd"));
        Assert.False(RuntimeAdapters.HashMatches(cfg, _ => "ffff"));
        Assert.False(RuntimeAdapters.HashMatches(cfg, _ => null));
    }
}
