using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using SteamCompanion.Core;
using Forms = System.Windows.Forms;

namespace SteamCompanion;

public partial class App : Application
{
    private const string MutexName = @"Local\SteamCompanion.SingleInstance";
    private const string ShowEventName = @"Local\SteamCompanion.ShowWindow";
    private Mutex? _mutex;
    private bool _ownsMutex;
    private EventWaitHandle? _showEvent;
    private RegisteredWaitHandle? _showRegistration;
    private MainWindow? _mainWindow;
    private Forms.NotifyIcon? _notifyIcon;
    private Forms.ContextMenuStrip? _trayMenu;
    private Forms.ToolStripMenuItem? _autoStartMenuItem;
    private Icon? _trayIconImage;

    public static App Instance => (App)Application.Current;

    public bool IsExiting { get; private set; }

    public SmartHttpClient Http { get; private set; } = null!;
    public PriceService Price { get; private set; } = null!;
    internal SteamInjectorService Injector { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        var autoStart = e.Args.Any(arg => string.Equals(arg, "--autostart", StringComparison.OrdinalIgnoreCase));

        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (!createdNew)
        {
            _mutex.Dispose();
            _mutex = null;
            SignalExistingInstance();
            Shutdown(0);
            return;
        }

        _ownsMutex = true;
        try
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            _showRegistration = ThreadPool.RegisterWaitForSingleObject(
                _showEvent,
                (_, _) => Dispatcher.BeginInvoke(new Action(ShowMainWindow), DispatcherPriority.Send),
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);

            Http = new SmartHttpClient();
            Price = new PriceService(Http);
            Injector = new SteamInjectorService(Price);
            Injector.Start();
            _mainWindow = new MainWindow();
            MainWindow = _mainWindow;
            CreateTrayIcon();

            if (autoStart)
            {
                AppLog.Info("Application started hidden (--autostart).");
                NotifyHiddenStartup();
            }
            else
            {
                AppLog.Info("Application started normally.");
                _mainWindow.Show();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Startup failed.", ex);
            System.Windows.MessageBox.Show(
                $"Steam 网页增强启动失败：\n{ex.Message}",
                "Steam 网页增强",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        CleanupTray();
        if (_showRegistration is not null)
        {
            _showRegistration.Unregister(null);
            _showRegistration = null;
        }

        _showEvent?.Dispose();
        _showEvent = null;

        if (_ownsMutex && _mutex is not null)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
                // The mutex might already have been abandoned.
            }
        }

        _mutex?.Dispose();
        _mutex = null;
        Injector?.Dispose();
        Http?.Dispose();
        base.OnExit(e);
    }

    private static void SignalExistingInstance()
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            try
            {
                using var showEvent = EventWaitHandle.OpenExisting(ShowEventName);
                showEvent.Set();
                return;
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                Thread.Sleep(50);
            }
            catch (Exception ex)
            {
                AppLog.Error("Could not signal the existing instance.", ex);
                return;
            }
        }
    }

    private void CreateTrayIcon()
    {
        try
        {
            _trayIconImage = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not extract tray icon.", ex);
        }

        _trayIconImage ??= new Icon(SystemIcons.Application, 32, 32);

        _trayMenu = new Forms.ContextMenuStrip
        {
            BackColor = Color.FromArgb(19, 33, 44),
            ForeColor = Color.FromArgb(234, 245, 251),
            Renderer = new Forms.ToolStripProfessionalRenderer(new DarkMenuColorTable()),
        };

        var openItem = new Forms.ToolStripMenuItem("打开控制面板")
        {
            Font = new Font(_trayMenu.Font, System.Drawing.FontStyle.Bold),
            ForeColor = Color.FromArgb(240, 250, 255),
        };
        openItem.Click += (_, _) => ShowMainWindow();

        _autoStartMenuItem = new Forms.ToolStripMenuItem("开机自动启动")
        {
            ForeColor = Color.FromArgb(234, 245, 251),
        };
        _autoStartMenuItem.Click += (_, _) => ToggleAutoStartFromTray();

        var exitItem = new Forms.ToolStripMenuItem("退出程序")
        {
            ForeColor = Color.FromArgb(255, 170, 170),
        };
        exitItem.Click += (_, _) => ExitApplication();

        _trayMenu.Items.Add(openItem);
        _trayMenu.Items.Add(new Forms.ToolStripSeparator());
        _trayMenu.Items.Add(_autoStartMenuItem);
        _trayMenu.Items.Add(new Forms.ToolStripSeparator());
        _trayMenu.Items.Add(exitItem);
        _trayMenu.Opening += (_, _) => RefreshTrayMenuState();

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _trayIconImage,
            Text = "Steam 网页增强",
            ContextMenuStrip = _trayMenu,
            Visible = true,
        };
        _notifyIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(new Action(ShowMainWindow));
        RefreshTrayMenuState();
    }

    public void RefreshTrayMenuState()
    {
        if (_autoStartMenuItem is null)
        {
            return;
        }

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(RefreshTrayMenuState));
            return;
        }

        _autoStartMenuItem.Checked = StartupService.IsEnabled();
    }

    private void ToggleAutoStartFromTray()
    {
        try
        {
            var enabled = !StartupService.IsEnabled();
            StartupService.SetEnabled(enabled);
            AppLog.Info(enabled ? "Auto-start enabled from tray." : "Auto-start disabled from tray.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Changing auto-start from tray failed.", ex);
            System.Windows.MessageBox.Show(
                $"无法修改开机自启设置：\n{ex.Message}",
                "Steam 网页增强",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        RefreshTrayMenuState();
        _mainWindow?.RefreshAutoStartState();
    }

    public void ShowMainWindow()
    {
        if (_mainWindow is null)
        {
            return;
        }

        if (!_mainWindow.IsVisible)
        {
            _mainWindow.Show();
        }

        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }

        _mainWindow.Activate();
        _mainWindow.Topmost = true;
        _mainWindow.Topmost = false;
        _mainWindow.Focus();
    }

    public void NotifyMinimizedToTray()
    {
        try
        {
                _notifyIcon?.ShowBalloonTip(
                    2200,
                    "Steam 网页增强",
                "程序仍在后台运行。双击托盘图标可重新打开，右键托盘图标可退出。",
                Forms.ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            AppLog.Error("Tray balloon failed.", ex);
        }
    }

    private void NotifyHiddenStartup()
    {
        try
        {
                _notifyIcon?.ShowBalloonTip(
                    2200,
                    "Steam 网页增强",
                    "已在后台启动，会自动把工坊大图修复与 Steam 史低标签载入 Steam。",
                Forms.ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            AppLog.Error("Startup balloon failed.", ex);
        }
    }

    public void ExitApplication()
    {
        if (IsExiting)
        {
            return;
        }

        IsExiting = true;
        AppLog.Info("Application exit requested.");
        CleanupTray();
        Shutdown(0);
    }

    private void CleanupTray()
    {
        if (_notifyIcon is not null)
        {
            try
            {
                _notifyIcon.Visible = false;
                _notifyIcon.Dispose();
            }
            catch
            {
                // The shell can disappear during logoff; nothing useful to do here.
            }

            _notifyIcon = null;
        }

        _trayMenu?.Dispose();
        _trayMenu = null;
        _trayIconImage?.Dispose();
        _trayIconImage = null;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Error("Unhandled UI exception.", e.Exception);
        try
        {
            System.Windows.MessageBox.Show(
                $"发生了未预期的错误：\n{e.Exception.Message}",
                "Steam 网页增强",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch
        {
            // Never let error reporting bring down the app.
        }

        e.Handled = true;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void ApplyDarkTitleBar(Window window)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero)
            {
                return;
            }

            var enabled = 1;
            _ = DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int));
            _ = DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
        }
        catch
        {
            // Dark title bars are a nicety, not a requirement.
        }
    }

    private sealed class DarkMenuColorTable : Forms.ProfessionalColorTable
    {
        public override Color MenuBorder => Color.FromArgb(43, 68, 86);
        public override Color MenuItemBorder => Color.FromArgb(33, 66, 83);
        public override Color MenuItemSelected => Color.FromArgb(30, 59, 74);
        public override Color MenuItemSelectedGradientBegin => Color.FromArgb(30, 59, 74);
        public override Color MenuItemSelectedGradientEnd => Color.FromArgb(30, 59, 74);
        public override Color ToolStripDropDownBackground => Color.FromArgb(19, 33, 44);
        public override Color ImageMarginGradientBegin => Color.FromArgb(19, 33, 44);
        public override Color ImageMarginGradientMiddle => Color.FromArgb(19, 33, 44);
        public override Color ImageMarginGradientEnd => Color.FromArgb(19, 33, 44);
        public override Color SeparatorDark => Color.FromArgb(43, 68, 86);
        public override Color SeparatorLight => Color.FromArgb(43, 68, 86);
    }
}
