using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MacroFlow.App.ViewModels;
using MacroFlow.Core.Models;

namespace MacroFlow.App.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private bool _forceClose;
    private double? _batchScrollOffset;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        Icon = LoadWindowIcon();
        _viewModel.Log.ScrollToEndRequested += OnScrollToEndRequested;
        Loaded += (_, _) => Topmost = _viewModel.IsTopmost;
    }

    private static BitmapFrame? LoadWindowIcon()
    {
        try
        {
            var resource = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/MacroFlow.ico"));
            if (resource?.Stream is { } stream)
            {
                using (stream)
                {
                    var decoder = new IconBitmapDecoder(
                        stream,
                        BitmapCreateOptions.PreservePixelFormat,
                        BitmapCacheOption.OnLoad);
                    return decoder.Frames[0];
                }
            }
        }
        catch
        {
            // 图标资源缺失时保留系统默认图标。
        }

        return null;
    }

    public event EventHandler? MinimizedToTray;

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_forceClose && _viewModel.MinimizeToTray)
        {
            e.Cancel = true;
            // 关闭窗口只是隐藏到托盘，不等于退出；此处必须落盘，否则强杀进程会丢失编辑。
            _viewModel.SaveOnHide();
            Hide();
            MinimizedToTray?.Invoke(this, EventArgs.Empty);
            return;
        }

        _viewModel.SaveOnExit();
        _viewModel.Log.ScrollToEndRequested -= OnScrollToEndRequested;
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && _viewModel.MinimizeToTray)
        {
            _viewModel.SaveOnHide();
            Hide();
            MinimizedToTray?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>系统关机/注销时放行关闭，避免「最小化到托盘」取消系统会话结束。</summary>
    public void AllowSystemShutdown()
    {
        _forceClose = true;
    }

    public void RequestExit()
    {
        _forceClose = true;

        if (!IsVisible)
        {
            Show();
        }

        WindowState = WindowState.Normal;
        Close();
    }

    public void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        Topmost = _viewModel.IsTopmost;
    }

    private void BatchList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 点击批次卡片时 WPF 会把选中项滚动到顶部；记下原滚动位置，选完恢复，避免列表跳位。
        var viewer = FindVisualChild<ScrollViewer>(BatchList);
        _batchScrollOffset = viewer?.VerticalOffset;
    }

    private void BatchList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_batchScrollOffset is not double offset)
        {
            return;
        }

        _batchScrollOffset = null;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            var viewer = FindVisualChild<ScrollViewer>(BatchList);
            viewer?.ScrollToVerticalOffset(offset);
        }), DispatcherPriority.Loaded);
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : Visual
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found)
            {
                return found;
            }

            var nested = FindVisualChild<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private void LibraryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _viewModel.SyncSelectedLibraryMacros(
            LibraryList.SelectedItems.OfType<MacroRecording>());
    }

    private void SelectAllLibrary_Click(object sender, RoutedEventArgs e)
    {
        LibraryList.SelectAll();
    }

    private void ClearLibrarySelection_Click(object sender, RoutedEventArgs e)
    {
        LibraryList.SelectedItems.Clear();
    }

    private void OnScrollToEndRequested(object? sender, EventArgs e)
    {
        if (LogList.Items.Count > 0)
        {
            LogList.ScrollIntoView(LogList.Items[^1]);
        }
    }

    private void QueueGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindRow(source) is null)
        {
            return;
        }

        if (_viewModel.PreviewItemCommand.CanExecute(null))
        {
            _viewModel.PreviewItemCommand.Execute(null);
        }
    }

    private static DataGridRow? FindRow(DependencyObject source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is DataGridRow row)
            {
                return row;
            }

            current = current switch
            {
                System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D =>
                    System.Windows.Media.VisualTreeHelper.GetParent(current),
                _ => LogicalTreeHelper.GetParent(current)
            };
        }

        return null;
    }
}
