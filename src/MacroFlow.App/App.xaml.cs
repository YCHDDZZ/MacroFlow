using System.Windows;
using System.Windows.Threading;
using MacroFlow.App.Services;
using MacroFlow.App.ViewModels;
using MacroFlow.App.Views;
using MacroFlow.Core.Abstractions;
using MacroFlow.Core.Logging;
using MacroFlow.Core.Scheduling;
using MacroFlow.Core.Services;
using MacroFlow.Win32;
using Microsoft.Extensions.DependencyInjection;
using MessageBox = System.Windows.MessageBox;

namespace MacroFlow.App;

public partial class App : System.Windows.Application
{
    private ServiceProvider? _services;
    private IGlobalHotkeyService? _hotkeys;
    private MainViewModel? _viewModel;
    private MainWindow? _mainWindow;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private System.Drawing.Icon? _trayIconImage;
    private Mutex? _instanceMutex;
    private bool _balloonShown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 单实例：两个实例同时调度会让同一段宏被执行两遍。
        var mutex = new Mutex(true, @"Local\MacroFlow.SingleInstance", out var isFirstInstance);
        if (!isFirstInstance)
        {
            mutex.Dispose();
            MessageBox.Show(
                "MacroFlow 已在运行。\n\n请从系统托盘打开现有窗口，避免多个实例同时执行宏造成重复操作。",
                "MacroFlow",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        _instanceMutex = mutex;
        ScreenMetrics.EnablePerMonitorV2();
        _services = BuildServices();

        var logger = _services.GetRequiredService<IAppLogger>();
        DispatcherUnhandledException += (_, args) =>
        {
            logger.Error("UI 线程发生未处理异常。", args.Exception);
            MessageBox.Show(
                "MacroFlow 捕获到未处理异常，已写入内存日志（可导出）。\n\n" + args.Exception.Message,
                "MacroFlow",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                logger.Error("进程级未处理异常。", ex);
            }
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            logger.Error("未观察的后台任务异常。", args.Exception);
            args.SetObserved();
        };

        try
        {
            _hotkeys = _services.GetRequiredService<IGlobalHotkeyService>();
            _hotkeys.Start();

            _viewModel = _services.GetRequiredService<MainViewModel>();
            _mainWindow = _services.GetRequiredService<MainWindow>();
            _mainWindow.MinimizedToTray += OnMinimizedToTray;
            MainWindow = _mainWindow;
            _mainWindow.Show();
            SessionEnding += OnSessionEnding;

            _trayIcon = CreateTrayIcon();
        }
        catch (Exception ex)
        {
            logger.Error("程序启动失败。", ex);
            MessageBox.Show(
                "MacroFlow 启动失败：\n\n" + ex.Message,
                "MacroFlow",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static ServiceProvider BuildServices()
    {
        var services = new ServiceCollection();

        services.AddSingleton<IAppLogger>(_ => new InMemoryRingLogger(5000));
        services.AddSingleton<IInputRecorder>(sp => new LowLevelInputRecorder(sp.GetService<IAppLogger>()));
        services.AddSingleton<IInputPlayer>(sp => new HighPrecisionPlayer(sp.GetService<IAppLogger>()));
        services.AddSingleton<IGlobalHotkeyService>(sp => new GlobalHotkeyService(sp.GetService<IAppLogger>()));
        services.AddSingleton<IPowerManager>(sp => new PowerManager(sp.GetService<IAppLogger>()));
        services.AddSingleton<IStateStorage>(_ => new RegistryStateStorage());
        services.AddSingleton<IExternalMacroLoader, ExternalMacroFileLoader>();
        services.AddSingleton<IClock>(_ => SystemClock.Instance);

        services.AddSingleton<SchedulerEngine>();
        services.AddSingleton<PowerPolicyController>();
        services.AddSingleton<PlanStateService>();
        services.AddSingleton<FileExportService>();
        services.AddSingleton<PlanFileService>();
        services.AddSingleton<IDialogService, DialogService>();

        services.AddSingleton<LogViewModel>();
        services.AddSingleton<RecorderViewModel>();
        services.AddSingleton<BatchSchedulerViewModel>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider();
    }

    private static System.Drawing.Icon LoadAppIcon()
    {
        try
        {
            var resource = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/MacroFlow.ico"));
            if (resource?.Stream is { } stream)
            {
                using (stream)
                {
                    return new System.Drawing.Icon(stream, 32, 32);
                }
            }
        }
        catch
        {
            // 资源缺失时退回系统图标，不影响启动。
        }

        return new System.Drawing.Icon(System.Drawing.SystemIcons.Application, 32, 32);
    }

    private System.Windows.Forms.NotifyIcon CreateTrayIcon()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("显示主窗口", null, (_, _) => ShowMainWindow());
        menu.Items.Add("立即停止调度", null, (_, _) =>
        {
            if (_viewModel?.EmergencyStopCommand.CanExecute(null) == true)
            {
                _viewModel.EmergencyStopCommand.Execute(null);
            }
        });
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("退出 MacroFlow", null, (_, _) => ExitApplication());

        var icon = new System.Windows.Forms.NotifyIcon
        {
            Icon = _trayIconImage = LoadAppIcon(),
            Text = "MacroFlow · 夜间宏队列",
            Visible = true,
            ContextMenuStrip = menu
        };

        icon.DoubleClick += (_, _) => ShowMainWindow();
        icon.BalloonTipClicked += (_, _) => ShowMainWindow();
        return icon;
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        // 关机/注销时不要因为「关闭到托盘」而取消系统会话结束。
        _mainWindow?.AllowSystemShutdown();
    }

    private void OnMinimizedToTray(object? sender, EventArgs e)
    {
        if (_balloonShown || _trayIcon is null)
        {
            return;
        }

        _balloonShown = true;
        _trayIcon.ShowBalloonTip(
            2500,
            "MacroFlow 仍在后台运行",
            "窗口已最小化到托盘，定时队列不会中断。",
            System.Windows.Forms.ToolTipIcon.Info);
    }

    private void ShowMainWindow()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(ShowMainWindow), DispatcherPriority.Normal);
            return;
        }

        _mainWindow?.ShowFromTray();
    }

    private void ExitApplication()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(ExitApplication), DispatcherPriority.Normal);
            return;
        }

        _mainWindow?.RequestExit();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _viewModel?.SaveOnExit();
        }
        catch
        {
            // 退出路径不抛异常。
        }

        try
        {
            _hotkeys?.Dispose();
            _trayIcon?.Dispose();
            _trayIcon = null;
            _trayIconImage?.Dispose();
            _trayIconImage = null;
            _services?.Dispose();
        }
        catch
        {
            // 退出路径不抛异常。
        }

        try
        {
            _instanceMutex?.ReleaseMutex();
            _instanceMutex?.Dispose();
            _instanceMutex = null;
        }
        catch
        {
            // 非持有线程或已释放，忽略。
        }

        base.OnExit(e);
    }
}
