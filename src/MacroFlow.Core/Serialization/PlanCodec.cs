using System.IO.Compression;
using System.Text.Json;
using MacroFlow.Core.Models;

namespace MacroFlow.Core.Serialization;

/// <summary>
/// 方案编解码：UTF-8 JSON + GZip，全部使用内存流，适合写入注册表。
/// </summary>
public static class PlanCodec
{
    public const int MaxRecommendedCompressedBytes = 2 * 1024 * 1024;
    private const int MaxDecompressedBytes = 256 * 1024 * 1024;

    private static readonly JsonSerializerOptions Options = ModernMacroCodec.CreateOptions(false);
    private static readonly JsonSerializerOptions IndentedOptions = ModernMacroCodec.CreateOptions(true);

    public static byte[] Serialize(SchedulePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return JsonSerializer.SerializeToUtf8Bytes(plan, Options);
    }

    public static byte[] SerializeIndented(SchedulePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return JsonSerializer.SerializeToUtf8Bytes(plan, IndentedOptions);
    }

    public static SchedulePlan Deserialize(ReadOnlySpan<byte> utf8Json)
    {
        if (utf8Json.Length == 0)
        {
            throw new InvalidDataException("方案数据为空。");
        }

        SchedulePlan? plan;
        try
        {
            plan = JsonSerializer.Deserialize<SchedulePlan>(utf8Json, Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("方案 JSON 格式无效：" + ex.Message, ex);
        }

        if (plan is null)
        {
            throw new InvalidDataException("方案 JSON 内容为空。");
        }

        return Normalize(plan);
    }

    public static byte[] SerializeCompressed(SchedulePlan plan)
    {
        return Compress(Serialize(plan));
    }

    public static SchedulePlan DeserializeCompressed(ReadOnlySpan<byte> gzipData)
    {
        return Deserialize(Decompress(gzipData));
    }

    public static byte[] Compress(ReadOnlySpan<byte> data)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(data);
        }

        return output.ToArray();
    }

    public static byte[] Decompress(ReadOnlySpan<byte> gzipData)
    {
        if (gzipData.Length == 0)
        {
            throw new InvalidDataException("压缩数据为空。");
        }

        try
        {
            using var input = new MemoryStream(gzipData.ToArray(), writable: false);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = gzip.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, read);
                if (output.Length > MaxDecompressedBytes)
                {
                    throw new InvalidDataException("方案解压后超过 256 MB 上限，已拒绝载入。");
                }
            }

            return output.ToArray();
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidDataException("GZip 解压失败：" + ex.Message, ex);
        }
    }

    /// <summary>生成仅含结构元数据的轻量副本（剥离内联事件与宏库），用于超限降级保存。</summary>
    public static SchedulePlan CreateMetadataOnlyCopy(SchedulePlan source)
    {
        var copy = new SchedulePlan
        {
            SchemaVersion = source.SchemaVersion,
            Name = source.Name,
            CatchUpPolicy = source.CatchUpPolicy,
            GlobalSpeed = source.GlobalSpeed,
            GlobalStopTime = source.GlobalStopTime,
            KeepAwake = source.KeepAwake,
            AutoRemember = source.AutoRemember,
            MinimizeToTray = source.MinimizeToTray,
            Topmost = source.Topmost,
            MoveMinIntervalMs = source.MoveMinIntervalMs,
            MovePixelThreshold = source.MovePixelThreshold,
            StopHotkeyText = source.StopHotkeyText,
            UpdatedAt = source.UpdatedAt
        };

        foreach (var batch in source.Batches)
        {
            var batchCopy = new BatchSlot
            {
                Id = batch.Id,
                Name = batch.Name,
                IsEnabled = batch.IsEnabled,
                TriggerMode = batch.TriggerMode,
                OneTimeAt = batch.OneTimeAt,
                DailyTime = batch.DailyTime,
                DelayAfterPrevious = batch.DelayAfterPrevious,
                RepeatPolicy = batch.RepeatPolicy,
                RepeatCount = batch.RepeatCount,
                CooldownBetweenRounds = batch.CooldownBetweenRounds,
                Items = new System.Collections.ObjectModel.ObservableCollection<QueueItem>()
            };

            foreach (var item in batch.Items)
            {
                var itemCopy = item.Clone(newIdentity: false);
                itemCopy.InlineMacro = null;
                batchCopy.Items.Add(itemCopy);
            }

            copy.Batches.Add(batchCopy);
        }

        return copy;
    }

    private static SchedulePlan Normalize(SchedulePlan plan)
    {
        if (plan.SchemaVersion <= 0)
        {
            plan.SchemaVersion = SchedulePlan.CurrentSchemaVersion;
        }

        if (plan.SchemaVersion > SchedulePlan.CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"方案版本 {plan.SchemaVersion} 高于当前程序支持的 {SchedulePlan.CurrentSchemaVersion}，请升级 MacroFlow。");
        }

        plan.Batches ??= new System.Collections.ObjectModel.ObservableCollection<BatchSlot>();
        plan.MacroLibrary ??= new System.Collections.ObjectModel.ObservableCollection<MacroRecording>();

        foreach (var batch in plan.Batches)
        {
            batch.Items ??= new System.Collections.ObjectModel.ObservableCollection<QueueItem>();
            batch.Items = new System.Collections.ObjectModel.ObservableCollection<QueueItem>(
                batch.Items.Where(i => i is not null));
            batch.RepeatCount = Math.Clamp(batch.RepeatCount, 1, 100000);
            if (batch.CooldownBetweenRounds < TimeSpan.Zero)
            {
                batch.CooldownBetweenRounds = TimeSpan.Zero;
            }

            batch.DelayAfterPrevious = batch.DelayAfterPrevious < TimeSpan.Zero
                ? TimeSpan.Zero
                : batch.DelayAfterPrevious;
        }

        plan.GlobalSpeed = Math.Clamp(plan.GlobalSpeed, 0.1, 20.0);
        return plan;
    }
}
