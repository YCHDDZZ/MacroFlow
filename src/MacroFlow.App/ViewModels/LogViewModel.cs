using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MacroFlow.App.Services;
using MacroFlow.Core.Abstractions;
using MacroFlow.Core.Logging;
using Application = System.Windows.Application;

namespace MacroFlow.App.ViewModels;

public partial class LogViewModel : ObservableObject, IDisposable
{
    private readonly IAppLogger _logger;
    private readonly IDialogService _dialogs;
    private readonly FileExportService _export;
    private readonly Dispatcher _dispatcher;
    private bool _disposed;

    public LogViewModel(IAppLogger logger, IDialogService dialogs, FileExportService export)
    {
        _logger = logger;
        _dialogs = dialogs;
        _export = export;
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

        foreach (var entry in _logger.Snapshot())
        {
            Entries.Add(entry);
        }

        Count = Entries.Count;
        _logger.EntryAppended += OnEntryAppended;
    }

    public ObservableCollection<LogEntry> Entries { get; } = new();

    public event EventHandler? ScrollToEndRequested;

    [ObservableProperty]
    private bool _autoScroll = true;

    [ObservableProperty]
    private bool _isExpanded = true;

    [ObservableProperty]
    private int _count;

    private void OnEntryAppended(object? sender, LogEntry entry)
    {
        if (_dispatcher.CheckAccess())
        {
            Append(entry);
            return;
        }

        try
        {
            _dispatcher.BeginInvoke(new Action(() => Append(entry)), DispatcherPriority.Background);
        }
        catch (TaskCanceledException)
        {
            // 程序退出时调度器已关闭。
        }
    }

    private void Append(LogEntry entry)
    {
        Entries.Add(entry);
        while (Entries.Count > _logger.Capacity)
        {
            Entries.RemoveAt(0);
        }

        Count = Entries.Count;

        if (AutoScroll)
        {
            ScrollToEndRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand]
    private void Clear()
    {
        _logger.Clear();
        Entries.Clear();
        Count = 0;
    }

    [RelayCommand]
    private void Export()
    {
        if (Entries.Count == 0)
        {
            _dialogs.Info("导出日志", "当前没有日志可导出。");
            return;
        }

        var path = _dialogs.SaveFile(
            "导出日志",
            "日志文件 (*.log)|*.log|文本文件 (*.txt)|*.txt",
            $"MacroFlow_日志_{DateTime.Now:yyyyMMdd_HHmmss}.log",
            ".log");

        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            _export.SaveLog(path, _logger.ExportText());
            _logger.Info($"日志已导出到：{path}");
        }
        catch (Exception ex)
        {
            _dialogs.Error("导出失败", "日志写入失败：" + ex.Message);
            _logger.Error("导出日志失败。", ex);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _logger.EntryAppended -= OnEntryAppended;
    }
}
