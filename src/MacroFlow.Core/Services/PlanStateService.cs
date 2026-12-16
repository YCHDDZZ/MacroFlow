using MacroFlow.Core.Abstractions;
using MacroFlow.Core.Models;
using MacroFlow.Core.Serialization;

namespace MacroFlow.Core.Services;

/// <summary>方案保存结果。</summary>
public sealed record PlanSaveResult(long Bytes, bool MetadataOnly, bool Skipped);

/// <summary>
/// 方案状态服务：序列化 → GZip → 容量保护 → 注册表存储。
/// 超过 2 MB 时降级为仅结构元数据，绝不抛异常导致退出失败。
/// </summary>
public sealed class PlanStateService
{
    private readonly IStateStorage _storage;
    private readonly IAppLogger _logger;

    public PlanStateService(IStateStorage storage, IAppLogger logger)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public bool TryLoad(out SchedulePlan? plan)
    {
        plan = null;

        try
        {
            if (!_storage.HasValue)
            {
                _logger.Info("注册表中没有历史方案，使用默认方案。");
                return false;
            }

            var data = _storage.Load();
            if (data is null || data.Length == 0)
            {
                _logger.Warn("注册表状态为空，使用默认方案。");
                return false;
            }

            plan = PlanCodec.DeserializeCompressed(data);
            _logger.Info($"已从注册表恢复方案 [{plan.Name}]（压缩 {data.Length / 1024.0:0.0} KB，{plan.Batches.Count} 个批次）。");
            return true;
        }
        catch (Exception ex)
        {
            _logger.Warn("读取注册表方案失败，已回退默认方案：" + ex.Message);
            return false;
        }
    }

    public PlanSaveResult Save(SchedulePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        try
        {
            var payload = PlanCodec.SerializeCompressed(plan);
            var metadataOnly = false;

            if (payload.LongLength > PlanCodec.MaxRecommendedCompressedBytes)
            {
                _logger.Warn(
                    $"方案压缩后 {payload.LongLength / 1024.0 / 1024.0:0.00} MB，超过 2 MB 建议上限，" +
                    "将只保存批次结构与参数（内联宏事件不写入注册表），建议手动导出完整方案。");

                payload = PlanCodec.SerializeCompressed(PlanCodec.CreateMetadataOnlyCopy(plan));
                metadataOnly = true;

                if (payload.LongLength > PlanCodec.MaxRecommendedCompressedBytes)
                {
                    _logger.Warn("元数据仍然超过 2 MB，已跳过本次自动记忆（不影响当前运行）。");
                    return new PlanSaveResult(payload.LongLength, true, true);
                }
            }

            _storage.Save(payload);
            _logger.Info(
                $"方案已记忆到注册表（{(metadataOnly ? "仅元数据" : "完整")}，{payload.Length / 1024.0:0.0} KB）。");
            return new PlanSaveResult(payload.Length, metadataOnly, false);
        }
        catch (Exception ex)
        {
            _logger.Warn("写入注册表方案失败（不影响当前运行）：" + ex.Message);
            return new PlanSaveResult(0, false, true);
        }
    }

    public void Clear()
    {
        try
        {
            _storage.Clear();
            _logger.Info("已清除本机注册表记忆痕迹（HKCU\\Software\\MacroFlow）。");
        }
        catch (Exception ex)
        {
            _logger.Error("清除注册表记忆失败。", ex);
            throw;
        }
    }
}
