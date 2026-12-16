using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MacroFlow.App.Services;
using MacroFlow.Core.Abstractions;
using MacroFlow.Core.Models;

namespace MacroFlow.App.ViewModels;

public partial class BatchSchedulerViewModel : ObservableObject, IDisposable
{
    private readonly IDialogService _dialogs;
    private readonly IAppLogger _logger;
    private SchedulePlan _plan = SchedulePlan.CreateDefault();
    private bool _disposed;
    private bool _suppressPlanChanged;

    /// <summary>方案发生任何实质变更时触发，供上层做节流持久化。</summary>
    public event EventHandler? PlanChanged;

    public BatchSchedulerViewModel(IDialogService dialogs, IAppLogger logger)
    {
        _dialogs = dialogs;
        _logger = logger;
        Attach(_plan);
    }

    public ObservableCollection<BatchSlot> Batches => _plan.Batches;

    [ObservableProperty]
    private BatchSlot? _selectedBatch;

    [ObservableProperty]
    private string _batchCountText = "0 个批次";

    [ObservableProperty]
    private string _totalItemsText = "0 项任务";

    public bool HasSelectedBatch => SelectedBatch is not null;

    public IReadOnlyList<BatchTriggerMode> TriggerModes { get; } = new[]
    {
        BatchTriggerMode.DailyTime,
        BatchTriggerMode.OneTime,
        BatchTriggerMode.DelayAfterPrevious
    };

    public IReadOnlyList<BatchRepeatPolicy> RepeatPolicies { get; } = new[]
    {
        BatchRepeatPolicy.Once,
        BatchRepeatPolicy.RepeatN,
        BatchRepeatPolicy.Loop
    };

    public void Initialize(SchedulePlan plan)
    {
        var target = plan ?? throw new ArgumentNullException(nameof(plan));
        _suppressPlanChanged = true;
        try
        {
            Detach(_plan);
            _plan = target;
            Attach(_plan);
            OnPropertyChanged(nameof(Batches));
            SelectedBatch = target.Batches.FirstOrDefault();
            RefreshCounts();
        }
        finally
        {
            _suppressPlanChanged = false;
        }
    }

    partial void OnSelectedBatchChanged(BatchSlot? value)
    {
        OnPropertyChanged(nameof(HasSelectedBatch));
    }

    [RelayCommand]
    private void AddBatch()
    {
        var index = _plan.Batches.Count + 1;
        var name = $"批次 {index}";
        while (_plan.Batches.Any(b => string.Equals(b.Name, name, StringComparison.Ordinal)))
        {
            name = $"批次 {++index}";
        }

        var batch = BatchSlot.CreateDefault(index);
        batch.Name = name;
        batch.OneTimeAt = DateTimeOffset.Now.Date.AddDays(1).AddHours(9);

        if (_plan.Batches.Count == 0)
        {
            batch.DailyTime = new TimeSpan(23, 30, 0);
        }
        else
        {
            var next = _plan.Batches[^1].DailyTime.Add(TimeSpan.FromMinutes(30));
            batch.DailyTime = next < TimeSpan.FromDays(1) ? next : new TimeSpan(23, 30, 0);
        }

        _plan.Batches.Add(batch);
        SelectedBatch = batch;
        _logger.Info($"已新增批次 [{batch.Name}]。");
        RefreshCounts();
        RaisePlanChanged();
    }

    [RelayCommand]
    private void RemoveBatch() => DeleteBatch(SelectedBatch);

    /// <summary>批次卡片上的删除按钮：删除该卡片对应的批次，不依赖当前选中项。</summary>
    [RelayCommand]
    private void RemoveBatchAt(BatchSlot batch) => DeleteBatch(batch);

    private void DeleteBatch(BatchSlot? batch)
    {
        if (batch is null || !_plan.Batches.Contains(batch))
        {
            return;
        }

        if (batch.Items.Count > 0 &&
            !_dialogs.Confirm("删除批次", $"批次 [{batch.Name}] 包含 {batch.Items.Count} 项宏任务，确定删除？"))
        {
            return;
        }

        var index = _plan.Batches.IndexOf(batch);
        _plan.Batches.Remove(batch);
        SelectedBatch = _plan.Batches.Count == 0
            ? null
            : _plan.Batches[Math.Clamp(index, 0, _plan.Batches.Count - 1)];
        _logger.Info($"已删除批次 [{batch.Name}]。");
        RefreshCounts();
        RaisePlanChanged();
    }

    [RelayCommand]
    private void MoveUp()
    {
        Move(-1);
    }

    [RelayCommand]
    private void MoveDown()
    {
        Move(1);
    }

    private void Move(int offset)
    {
        var batch = SelectedBatch;
        if (batch is null)
        {
            return;
        }

        var index = _plan.Batches.IndexOf(batch);
        var target = index + offset;
        if (index < 0 || target < 0 || target >= _plan.Batches.Count)
        {
            return;
        }

        _plan.Batches.Move(index, target);
        SelectedBatch = batch;
        _logger.Info($"批次 [{batch.Name}] 已{(offset < 0 ? "上移" : "下移")}到第 {target + 1} 位。");
        RefreshCounts();
        RaisePlanChanged();
    }

    private void Attach(SchedulePlan plan)
    {
        plan.Batches.CollectionChanged += OnBatchesChanged;
        foreach (var batch in plan.Batches)
        {
            AttachBatch(batch);
        }
    }

    private void Detach(SchedulePlan plan)
    {
        plan.Batches.CollectionChanged -= OnBatchesChanged;
        foreach (var batch in plan.Batches)
        {
            DetachBatch(batch);
        }
    }

    private void AttachBatch(BatchSlot batch)
    {
        batch.PropertyChanged += OnBatchPropertyChanged;
        batch.Items.CollectionChanged += OnItemsChanged;
        foreach (var item in batch.Items)
        {
            item.PropertyChanged += OnItemPropertyChanged;
        }
    }

    private void DetachBatch(BatchSlot batch)
    {
        batch.PropertyChanged -= OnBatchPropertyChanged;
        batch.Items.CollectionChanged -= OnItemsChanged;
        foreach (var item in batch.Items)
        {
            item.PropertyChanged -= OnItemPropertyChanged;
        }
    }

    private void OnBatchPropertyChanged(object? sender, PropertyChangedEventArgs e) => RaisePlanChanged();

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e) => RaisePlanChanged();

    private void OnBatchesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (BatchSlot batch in e.OldItems)
            {
                DetachBatch(batch);
            }
        }

        if (e.NewItems is not null)
        {
            foreach (BatchSlot batch in e.NewItems)
            {
                AttachBatch(batch);
            }
        }

        RefreshCounts();
        RaisePlanChanged();
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (QueueItem item in e.OldItems)
            {
                item.PropertyChanged -= OnItemPropertyChanged;
            }
        }

        if (e.NewItems is not null)
        {
            foreach (QueueItem item in e.NewItems)
            {
                item.PropertyChanged += OnItemPropertyChanged;
            }
        }

        RefreshCounts();
        RaisePlanChanged();
    }

    private void RaisePlanChanged()
    {
        if (!_suppressPlanChanged)
        {
            PlanChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void RefreshCounts()
    {
        BatchCountText = $"{_plan.Batches.Count} 个批次";
        TotalItemsText = $"{_plan.Batches.Sum(b => b.Items.Count)} 项任务";
        foreach (var batch in _plan.Batches)
        {
            batch.NotifyItemsChanged();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Detach(_plan);
    }
}
