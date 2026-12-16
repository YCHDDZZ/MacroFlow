using System.IO;
using System.Text;
using MacroFlow.Core.Abstractions;
using MacroFlow.Core.Models;
using MacroFlow.Core.Serialization;
using MacroFlow.Win32;

namespace MacroFlow.App.Services;

/// <summary>只读加载外部宏文件（.mflow.json / .json / .rec）。</summary>
public sealed class ExternalMacroFileLoader : IExternalMacroLoader
{
    public MacroRecording Load(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new FileNotFoundException("未指定宏文件路径。");
        }

        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("宏文件不存在。", filePath);
        }

        var bytes = File.ReadAllBytes(filePath);
        if (bytes.Length == 0)
        {
            throw new InvalidDataException("宏文件为空。");
        }

        var fallbackName = Path.GetFileNameWithoutExtension(filePath);
        if (filePath.EndsWith(".rec", StringComparison.OrdinalIgnoreCase))
        {
            return LegacyRecImporter.Import(bytes, fallbackName, ScreenMetrics.GetVirtualScreenBounds());
        }

        return ModernMacroCodec.Deserialize(bytes);
    }
}

/// <summary>用户显式选择路径后的安全写盘：先内存序列化并回读校验，再一次性写入。</summary>
public sealed class FileExportService
{
    public void SaveMacro(string path, MacroRecording macro)
    {
        ArgumentNullException.ThrowIfNull(macro);
        var bytes = ModernMacroCodec.Serialize(macro, indented: true);
        var verify = ModernMacroCodec.Deserialize(bytes);

        if (verify.EventCount != macro.EventCount || verify.Id != macro.Id)
        {
            throw new InvalidOperationException("宏序列化回读校验失败，已取消写入。");
        }

        File.WriteAllBytes(path, bytes);
    }

    public void SavePlan(string path, SchedulePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var bytes = PlanCodec.SerializeIndented(plan);
        var verify = PlanCodec.Deserialize(bytes);

        if (verify.Batches.Count != plan.Batches.Count)
        {
            throw new InvalidOperationException("方案序列化回读校验失败，已取消写入。");
        }

        File.WriteAllBytes(path, bytes);
    }

    public void SaveLog(string path, string text)
    {
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        var bytes = encoding.GetBytes(text ?? string.Empty);
        File.WriteAllBytes(path, bytes);
    }
}

/// <summary>方案文件（.mflowplan.json 或 GZip 二进制）读取。</summary>
public sealed class PlanFileService
{
    public SchedulePlan LoadPlan(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length == 0)
        {
            throw new InvalidDataException("方案文件为空。");
        }

        if (bytes.Length >= 2 && bytes[0] == 0x1F && bytes[1] == 0x8B)
        {
            return PlanCodec.DeserializeCompressed(bytes);
        }

        return PlanCodec.Deserialize(bytes);
    }
}
