using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EnvManager.Core.Environment;

namespace EnvManager.Windows;

/// <summary>
/// 事务快照文件存储:用户作用域存交互用户目录,系统作用域存 ProgramData。
/// 敏感变量名(PASS/TOKEN/KEY 等)的值用 DPAPI 加密后才落盘;
/// 每个作用域只保留最近 10 个事务文件。
/// </summary>
public sealed class FileSnapshotStore : ISnapshotStore
{
    private const int KeepPerScope = 10;
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly string _userDir;
    private readonly string _systemDir;

    /// <summary>快照目录(供“打开快照所在目录”入口使用)。</summary>
    public string UserDirectory => _userDir;
    public string SystemDirectory => _systemDir;

    /// <param name="restrictSystemAcl">生产环境必须为 true;单测在提权进程外运行时可关闭。</param>
    public FileSnapshotStore(string userDir, string systemDir, bool restrictSystemAcl = true)
    {
        _userDir = userDir;
        _systemDir = systemDir;
        Directory.CreateDirectory(userDir);
        Directory.CreateDirectory(systemDir);
        if (restrictSystemAcl)
        {
            RestrictToAdministrators(systemDir);
        }
    }

    public void Save(EnvTransaction tx)
    {
        var dir = tx.Scope == EnvVarScope.User ? _userDir : _systemDir;
        var dto = ToDto(tx);
        var path = Path.Combine(dir, $"{tx.Time.UtcTicks:D19}-{tx.Id}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(dto, JsonOpts), Encoding.UTF8);
        Prune(dir);
    }

    public IReadOnlyList<EnvTransaction> LoadAll()
    {
        var result = new List<EnvTransaction>();
        foreach (var dir in new[] { _userDir, _systemDir })
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            foreach (var file in Directory.GetFiles(dir, "*.json").OrderByDescending(static f => f, StringComparer.Ordinal))
            {
                try
                {
                    var dto = JsonSerializer.Deserialize<TxDto>(File.ReadAllText(file, Encoding.UTF8));
                    if (dto is not null)
                    {
                        result.Add(FromDto(dto));
                    }
                }
                catch (Exception)
                {
                    // 损坏的快照文件跳过,不影响其余记录
                }
            }
        }

        return result.OrderByDescending(static t => t.Time).ToList();
    }

    private static void Prune(string dir)
    {
        var files = Directory.GetFiles(dir, "*.json").OrderByDescending(static f => f, StringComparer.Ordinal);
        foreach (var old in files.Skip(KeepPerScope))
        {
            try
            {
                File.Delete(old);
            }
            catch (Exception)
            {
                // 清理失败不影响写入
            }
        }
    }

    /// <summary>ProgramData 默认允许普通用户读取,快照目录必须收紧到管理员+SYSTEM。</summary>
    private static void RestrictToAdministrators(string dir)
    {
        try
        {
            // 断开继承,仅授予 Administrators 与 SYSTEM 完全控制(经子对象继承)
            var psi = new System.Diagnostics.ProcessStartInfo(
                "icacls.exe",
                $"\"{dir}\" /inheritance:r /grant:r \"*S-1-5-32-544:(OI)(CI)F\" \"*S-1-5-18:(OI)(CI)F\" /Q")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            System.Diagnostics.Process.Start(psi)?.WaitForExit(5000);
        }
        catch (Exception)
        {
            // ACL 设置失败不阻断功能(DPAPI 仍是敏感值的第二道防线)
        }
    }

    // ---------- DTO 与 DPAPI ----------

    private sealed record SnapDto(int Kind, string? Value);

    private sealed record ChangeDto(string Name, int Scope, SnapDto? Old, SnapDto? New, bool Sensitive);

    private sealed record TxDto(string Id, string Time, string Title, int Scope, string? UndoOf, List<ChangeDto> Changes);

    private TxDto ToDto(EnvTransaction tx) => new(
        tx.Id,
        tx.Time.ToString("O"),
        tx.Title,
        (int)tx.Scope,
        tx.UndoOf,
        [
            .. tx.Changes.Select(c =>
            {
                var sensitive = EnvVarSecurity.IsSensitiveName(c.Name);
                return new ChangeDto(c.Name, (int)c.Scope, Snap(c.Old, sensitive), Snap(c.New, sensitive), sensitive);
            }),
        ]);

    private static SnapDto? Snap(EnvVarSnapshot? s, bool sensitive)
    {
        if (s is null)
        {
            return null;
        }

        var value = sensitive && s.Value is not null
            ? Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s.Value), null, DataProtectionScope.CurrentUser))
            : s.Value;
        return new SnapDto((int)s.Kind, value);
    }

    private static EnvTransaction FromDto(TxDto dto) => new()
    {
        Id = dto.Id,
        Time = DateTimeOffset.Parse(dto.Time),
        Title = dto.Title,
        Scope = (EnvVarScope)dto.Scope,
        UndoOf = dto.UndoOf,
        Changes = dto.Changes.Select(c => new EnvChange
        {
            Name = c.Name,
            Scope = (EnvVarScope)c.Scope,
            Old = UnSnap(c.Old, c.Sensitive),
            New = UnSnap(c.New, c.Sensitive),
        }).ToList(),
    };

    private static EnvVarSnapshot? UnSnap(SnapDto? s, bool sensitive)
    {
        if (s is null)
        {
            return null;
        }

        var value = sensitive && s.Value is not null
            ? Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s.Value), null, DataProtectionScope.CurrentUser))
            : s.Value ?? "";
        return new EnvVarSnapshot((EnvVarKind)s.Kind, value);
    }
}
