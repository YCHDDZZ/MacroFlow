using MacroFlow.Core.Models;

namespace MacroFlow.Core.Scheduling;

/// <summary>批次及其绝对触发时刻。</summary>
public sealed record ScheduledBatch(BatchSlot Batch, DateTimeOffset DueAt, int Order);

/// <summary>
/// 批次时间链计算器。严格按批次顺序推算绝对时间；
/// 每日定时若早于前序时刻则自动顺延至次日，跨零点形成单调递增时间轴。
/// </summary>
public static class BatchScheduleCalculator
{
    /// <summary>允许的调度抖动容差，超过后才判定为“过期”。</summary>
    public static TimeSpan CatchUpTolerance { get; } = TimeSpan.FromSeconds(2);

    public static IReadOnlyList<ScheduledBatch> Calculate(SchedulePlan plan, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var result = new List<ScheduledBatch>(plan.Batches.Count);
        DateTimeOffset? previousDue = null;
        var order = 0;

        foreach (var batch in plan.Batches.Where(b => b.IsEnabled))
        {
            var due = ComputeDue(batch, previousDue, now);
            result.Add(new ScheduledBatch(batch, due, order++));
            previousDue = due;
        }

        return result;
    }

    public static DateTimeOffset ComputeDue(BatchSlot batch, DateTimeOffset? previousDue, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(batch);

        switch (batch.TriggerMode)
        {
            case BatchTriggerMode.OneTime:
                return batch.OneTimeAt;

            case BatchTriggerMode.DailyTime:
            {
                var reference = previousDue ?? now;
                var candidate = new DateTimeOffset(reference.Date.Add(batch.DailyTime), now.Offset);

                if (previousDue is null)
                {
                    while (candidate <= now)
                    {
                        candidate = candidate.AddDays(1);
                    }
                }
                else
                {
                    while (candidate <= previousDue.Value)
                    {
                        candidate = candidate.AddDays(1);
                    }
                }

                return candidate;
            }

            case BatchTriggerMode.DelayAfterPrevious:
            {
                var baseTime = previousDue ?? now;
                return baseTime + (batch.DelayAfterPrevious < TimeSpan.Zero ? TimeSpan.Zero : batch.DelayAfterPrevious);
            }

            default:
                return now;
        }
    }

    /// <summary>判断预定时刻是否已明显过期（超出容差）。</summary>
    public static bool IsExpired(DateTimeOffset dueAt, DateTimeOffset now)
    {
        return now - dueAt > CatchUpTolerance;
    }
}
