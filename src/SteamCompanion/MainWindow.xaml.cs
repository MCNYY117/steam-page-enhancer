using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace SteamCompanion;

public partial class MainWindow : Window
{
    private const string WorkshopTestUrl = "https://steamcommunity.com/sharedfiles/filedetails/?id=3829696854";
    private const string StoreTestUrl = "https://store.steampowered.com/app/1091500/";

    private readonly DispatcherTimer _timer = new()
    {
        Interval = TimeSpan.FromMilliseconds(600),
    };

    private bool _initializingAutoStart;
    private bool _busyRestart;
    private string _lastActivityStamp = string.Empty;

    public MainWindow()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => UpdateUi();
    }

    private void Window_SourceInitialized(object? sender, EventArgs e) => App.ApplyDarkTitleBar(this);

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateUi();
        _timer.Start();
    }

    private void MainWindow_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            UpdateUi();
            _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (Application.Current is App app && !app.IsExiting)
        {
            _timer.Stop();
            e.Cancel = true;
            Hide();
            app.NotifyMinimizedToTray();
        }
    }

    public void RefreshAutoStartState()
    {
        _initializingAutoStart = true;
        try
        {
            AutoStartCheck.IsChecked = StartupService.IsEnabled();
        }
        finally
        {
            _initializingAutoStart = false;
        }
    }

    private void AutoStartCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_initializingAutoStart)
        {
            return;
        }

        var enabled = AutoStartCheck.IsChecked == true;
        try
        {
            StartupService.SetEnabled(enabled);
            AppLog.Info(enabled ? "Auto-start enabled from main window." : "Auto-start disabled from main window.");
            App.Instance.RefreshTrayMenuState();
            ActionStatusText.Text = enabled
                ? "已开启开机自启：登录 Windows 后后台载入 Steam 增强"
                : "已关闭开机自启";
        }
        catch (Exception ex)
        {
            AppLog.Error("Changing auto-start setting failed.", ex);
            RefreshAutoStartState();
            ActionStatusText.Text = "修改开机自启失败：" + ex.Message;
            MessageBox.Show(this, $"无法修改开机自启设置：\n{ex.Message}", "Steam 网页增强", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void CefActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_busyRestart)
        {
            return;
        }

        var snapshot = App.Instance.Injector.GetSnapshot();
        string prompt;
        string dialogTitle;
        if (!snapshot.CefMarkerPresent)
        {
            dialogTitle = snapshot.SteamRunning ? "启用并重启 Steam" : "启用 Steam 网页增强";
            prompt = "需要启用 Steam 网页调试入口：程序会在 Steam 安装目录创建 .cef-enable-remote-debugging 标记。"
                + (snapshot.SteamRunning
                    ? "启用后需要重启 Steam。\n\n重启会关闭 Steam 客户端，并中断正在运行的游戏和下载。是否继续？"
                    : "随后会启动 Steam。是否继续？");
        }
        else if (!snapshot.SteamRunning)
        {
            dialogTitle = "启动 Steam";
            prompt = "Steam 当前未运行。是否现在启动 Steam 并启用网页增强？";
        }
        else
        {
            dialogTitle = "重启 Steam";
            prompt = "需要重启 Steam，让网页增强重新连接到新版 Steam 内置浏览器。\n\n重启会关闭 Steam 客户端，并中断正在运行的游戏和下载。是否继续？";
        }

        var answer = MessageBox.Show(
            this,
            prompt,
            dialogTitle,
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        _busyRestart = true;
        CefActionButton.IsEnabled = false;
        CefActionButton.Content = "正在重启 Steam…";
        ActionStatusText.Text = "正在请求 Steam 重启…";
        try
        {
            SteamEnvironment.EnsureCefMarker(out var created);
            AppLog.Info(created ? "Created Steam CEF debug marker." : "Steam CEF debug marker already present.");
            await SteamEnvironment.RestartSteamAsync();
            ActionStatusText.Text = snapshot.SteamRunning
                ? "已请求重启 Steam，正在等待调试端口连接…"
                : "已请求启动 Steam，正在等待调试端口连接…";
        }
        catch (Exception ex)
        {
            AppLog.Error("Restarting Steam for CEF debugging failed.", ex);
            ActionStatusText.Text = "无法重启 Steam：" + ex.Message;
            MessageBox.Show(this, $"启用或重启 Steam 失败：\n{ex.Message}", "Steam 网页增强", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _busyRestart = false;
            CefActionButton.IsEnabled = true;
            UpdateUi();
        }
    }

    private void OpenWorkshopTestButton_Click(object sender, RoutedEventArgs e) => OpenTestPage(WorkshopTestUrl, "创意工坊大图");

    private void OpenStoreTestButton_Click(object sender, RoutedEventArgs e) => OpenTestPage(StoreTestUrl, "历史低价");

    private void OpenTestPage(string url, string description)
    {
        try
        {
            SteamEnvironment.OpenInSteam(url);
            ActionStatusText.Text = $"已在 Steam 中打开{description}测试页，几秒内会自动载入增强。";
        }
        catch (Exception ex)
        {
            AppLog.Error($"Opening Steam test page failed: {url}", ex);
            ActionStatusText.Text = "无法在 Steam 中打开测试页：" + ex.Message;
        }
    }

    private void ExitButton_Click(object sender, RoutedEventArgs e)
    {
        App.Instance.ExitApplication();
    }

    private Brush ResourceBrush(string key) => (Brush)FindResource(key);

    private void UpdateUi()
    {
        if (_busyRestart)
        {
            return;
        }

        var snapshot = App.Instance.Injector.GetSnapshot();
        StateTitleText.Text = snapshot.StateTitle;
        StateDetailText.Text = snapshot.StateDetail;
        WorkshopCountText.Text = snapshot.WorkshopFixCount.ToString();
        PriceLabelCountText.Text = snapshot.PriceLabelCount.ToString();
        AttachedCountText.Text = snapshot.AttachedPageCount.ToString();

        StateDot.Fill = snapshot.StateCode switch
        {
            "Enhancing" or "ConnectedIdle" => ResourceBrush("SuccessBrush"),
            "WaitingCdp" or "MarkerMissing" => ResourceBrush("WarningBrush"),
            "Error" => ResourceBrush("DangerBrush"),
            "SteamOffline" => ResourceBrush("SubtleBrush"),
            _ => ResourceBrush("AccentBrush"),
        };

        if (string.IsNullOrWhiteSpace(snapshot.LastError))
        {
            LastErrorText.Visibility = Visibility.Collapsed;
        }
        else
        {
            LastErrorText.Text = "最近提示：" + snapshot.LastError;
            LastErrorText.Visibility = Visibility.Visible;
        }

        CefStateText.Text = !snapshot.CefMarkerPresent
            ? "未启用"
            : snapshot.CdpAvailable
                ? "已启用 · 调试端口已连接"
                : "已启用 · 等待 Steam 启动或重启";
        CefStateText.Foreground = !snapshot.CefMarkerPresent
            ? ResourceBrush("DangerBrush")
            : snapshot.CdpAvailable
                ? ResourceBrush("SuccessBrush")
                : ResourceBrush("WarningBrush");
        CefActionButton.Content = !snapshot.CefMarkerPresent
            ? "启用并重启 Steam"
            : snapshot.SteamRunning
                ? "重启 Steam"
                : "启动 Steam";

        var autoStart = StartupService.IsEnabled();
        if (AutoStartCheck.IsChecked != autoStart)
        {
            _initializingAutoStart = true;
            AutoStartCheck.IsChecked = autoStart;
            _initializingAutoStart = false;
        }

        var activityStamp = snapshot.Activities.Count + "|" + string.Join(
            "|",
            snapshot.Activities.Select(item => item.Time.UtcTicks + ":" + item.Text));
        if (activityStamp != _lastActivityStamp)
        {
            _lastActivityStamp = activityStamp;
            ActivityList.ItemsSource = snapshot.Activities.Select(item => new ActivityViewItem
            {
                TimeText = item.Time.ToLocalTime().ToString("HH:mm:ss"),
                Text = item.Text,
                DotBrush = item.Kind switch
                {
                    "workshop" => ResourceBrush("AccentBrush"),
                    "price" => ResourceBrush("SuccessBrush"),
                    "error" => ResourceBrush("DangerBrush"),
                    _ => ResourceBrush("SubtleBrush"),
                },
            }).ToList();
            ActivityList.Visibility = snapshot.Activities.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            EmptyActivityText.Visibility = snapshot.Activities.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        EmptyActivityText.Text = snapshot.StateCode == "SteamOffline"
            ? "等待 Steam 启动…"
            : "还没有注入记录。在 Steam 中打开商店游戏页或创意工坊物品页即可自动生效。";
    }
}

public sealed class ActivityViewItem
{
    public string TimeText { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;
    public Brush? DotBrush { get; init; }
}
