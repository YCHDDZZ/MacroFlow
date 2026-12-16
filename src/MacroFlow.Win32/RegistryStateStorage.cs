using MacroFlow.Core.Abstractions;
using Microsoft.Win32;

namespace MacroFlow.Win32;

/// <summary>
/// 仅使用 HKCU\Software\MacroFlow 的无文件状态存储。
/// 数据由上层以 UTF-8 JSON + GZip 压缩后写入 REG_BINARY。
/// </summary>
public sealed class RegistryStateStorage : IStateStorage
{
    public const string DefaultSubKey = @"Software\MacroFlow";
    public const string ValueName = "State";
    private const string RequiredPrefix = @"Software\MacroFlow";

    private readonly string _subKey;

    public RegistryStateStorage(string subKey = DefaultSubKey)
    {
        if (string.IsNullOrWhiteSpace(subKey) ||
            !subKey.StartsWith(RequiredPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"注册表子键必须位于 {RequiredPrefix} 之下。", nameof(subKey));
        }

        _subKey = subKey;
    }

    public string SubKey => _subKey;

    public bool HasValue
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(_subKey, writable: false);
                return key?.GetValue(ValueName) is byte[] { Length: > 0 };
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                return false;
            }
        }
    }

    public byte[]? Load()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_subKey, writable: false);
            return key?.GetValue(ValueName) is byte[] data && data.Length > 0 ? data.ToArray() : null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    public void Save(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length == 0)
        {
            throw new ArgumentException("状态数据不能为空。", nameof(data));
        }

        using var key = Registry.CurrentUser.CreateSubKey(_subKey, writable: true)
            ?? throw new InvalidOperationException($"无法创建注册表项 HKCU\\{_subKey}。");
        key.SetValue(ValueName, data, RegistryValueKind.Binary);
    }

    public void Clear()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(_subKey, throwOnMissingSubKey: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new InvalidOperationException($"无法清除注册表项 HKCU\\{_subKey}，可能被安全软件锁定。", ex);
        }
    }
}
