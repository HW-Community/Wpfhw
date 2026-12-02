using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using wpfhw.Services;

namespace wpfhw.Views;

public partial class MultiplayerView : UserControl, INavPage
{
    private const string TerracottaUrl = "https://github.com/burningtnt/Terracotta";

    private readonly AppSettings _settings = AppServices.Settings;
    private readonly TerracottaService _terracotta = AppServices.Terracotta;
    private readonly DispatcherTimer _busyTimer;

    private TerracottaSnapshot _last = TerracottaSnapshot.Empty;
    private bool _starting;
    private bool _started;
    private bool _busy;

    public MultiplayerView()
    {
        InitializeComponent();

        _busyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1600) };
        _busyTimer.Tick += (_, _) =>
        {
            _busyTimer.Stop();
            _busy = false;
            UpdateActions();
        };

        _terracotta.StateChanged += OnStateChanged;
        _terracotta.ComponentExited += OnComponentExited;

        IsVisibleChanged += (_, _) => _terracotta.SetPageVisible(IsVisible);
    }

    public void OnNavigatedTo()
    {
        _terracotta.SetPageVisible(true);

        if (string.IsNullOrWhiteSpace(txtHostName.Text))
            txtHostName.Text = DefaultName();
        if (string.IsNullOrWhiteSpace(txtGuestName.Text))
            txtGuestName.Text = DefaultName();

        if (!_started && !_starting)
            _ = StartAsync();
        else if (_started)
            _terracotta.RequestRefresh();
    }

    private string DefaultName()
    {
        string saved = _settings.MultiplayerPlayerName?.Trim() ?? "";
        if (saved.Length > 0) return saved;
        string offline = _settings.OfflineUsername?.Trim() ?? "";
        return offline.Length > 0 ? offline : "Player";
    }

    #region 组件准备

    private async Task StartAsync()
    {
        if (_starting) return;
        _starting = true;

        bool installed = TerracottaService.IsComponentInstalled;
        if (installed)
        {
            // 组件已就绪：直接显示两栏，启动过程在后台完成。
            prepareCard.Visibility = Visibility.Collapsed;
            mainPanel.Visibility = Visibility.Visible;
        }
        else
        {
            ShowPreparing();
        }

        var progress = new Progress<double>(value =>
        {
            if (installed) return;
            double percent = Math.Clamp(value, 0, 100);
            if (percent >= 96)
            {
                txtPrepareTitle.Text = "正在启动联机组件…";
                prepareProgress.Visibility = Visibility.Collapsed;
                txtPreparePercent.Visibility = Visibility.Collapsed;
                return;
            }
            prepareProgress.Value = percent;
            txtPreparePercent.Text = $"{percent:0}%";
        });

        try
        {
            await _terracotta.EnsureStartedAsync(installed ? null : progress);
            _started = true;
            prepareCard.Visibility = Visibility.Collapsed;
            mainPanel.Visibility = Visibility.Visible;
            _terracotta.SetPageVisible(IsVisible);
            _terracotta.RequestRefresh();
        }
        catch (Exception ex)
        {
            _started = false;
            ShowPrepareError(UserMessage(ex));
        }
        finally
        {
            _starting = false;
            UpdateActions();
        }
    }

    private void ShowPreparing()
    {
        prepareCard.Visibility = Visibility.Visible;
        mainPanel.Visibility = Visibility.Collapsed;
        txtPrepareTitle.Text = "正在准备联机组件…";
        prepareProgress.Visibility = Visibility.Visible;
        prepareProgress.Value = 0;
        txtPreparePercent.Visibility = Visibility.Visible;
        txtPreparePercent.Text = "0%";
        txtPrepareDetail.Visibility = Visibility.Collapsed;
        txtPrepareDetail.Text = "";
        btnRetryPrepare.Visibility = Visibility.Collapsed;
    }

    private void ShowPrepareError(string message)
    {
        prepareCard.Visibility = Visibility.Visible;
        mainPanel.Visibility = Visibility.Collapsed;
        txtPrepareTitle.Text = "联机组件未就绪";
        prepareProgress.Visibility = Visibility.Collapsed;
        txtPreparePercent.Visibility = Visibility.Collapsed;
        txtPrepareDetail.Text = string.IsNullOrWhiteSpace(message) ? "启动超时，请重试。" : message;
        txtPrepareDetail.Visibility = Visibility.Visible;
        btnRetryPrepare.Visibility = Visibility.Visible;
        HideActionError();
    }

    #endregion

    #region 状态应用

    private void OnStateChanged(TerracottaSnapshot snapshot)
        => Dispatcher.BeginInvoke(() => ApplyState(snapshot));

    private void OnComponentExited(string message)
        => Dispatcher.BeginInvoke(() =>
        {
            _started = false;
            _busy = false;
            _busyTimer.Stop();
            ShowPrepareError(string.IsNullOrWhiteSpace(message) ? "联机组件已退出，请重试。" : message);
        });

    private void ApplyState(TerracottaSnapshot snapshot)
    {
        _last = snapshot;
        _busy = false;
        _busyTimer.Stop();

        string state = snapshot.State;
        bool exception = state == "exception";

        errorBanner.Visibility = exception ? Visibility.Visible : Visibility.Collapsed;
        if (exception) txtGlobalError.Text = ExceptionText(snapshot.Type);

        ApplyHostState(snapshot, state);
        ApplyGuestState(snapshot, state);
        UpdateActions();
    }

    private void ApplyHostState(TerracottaSnapshot snapshot, string state)
    {
        lblHostName.Visibility = Visibility.Visible;
        txtHostName.Visibility = Visibility.Visible;
        btnCreate.Visibility = Visibility.Visible;
        panelHostStatus.Visibility = Visibility.Collapsed;
        txtHostStatus.Visibility = Visibility.Collapsed;
        hostCodeBox.Visibility = Visibility.Collapsed;
        hostMembersBox.Visibility = Visibility.Collapsed;
        btnLeaveHost.Visibility = Visibility.Collapsed;

        switch (state)
        {
            case "host-scanning":
                ShowHostFlow("请先在游戏内进入存档并打开『对局域网开放』", "取消");
                break;
            case "host-starting":
                ShowHostFlow("正在创建房间…", "取消");
                break;
            case "host-ok":
                lblHostName.Visibility = Visibility.Collapsed;
                txtHostName.Visibility = Visibility.Collapsed;
                btnCreate.Visibility = Visibility.Collapsed;
                panelHostStatus.Visibility = Visibility.Visible;
                hostCodeBox.Visibility = Visibility.Visible;
                txtRoomCode.Text = snapshot.Room ?? "";
                if (snapshot.Profiles.Count > 0)
                {
                    lstHostMembers.ItemsSource = snapshot.Profiles;
                    hostMembersBox.Visibility = Visibility.Visible;
                }
                btnLeaveHost.Content = "离开房间";
                btnLeaveHost.Visibility = Visibility.Visible;
                break;
        }
    }

    private void ApplyGuestState(TerracottaSnapshot snapshot, string state)
    {
        lblGuestName.Visibility = Visibility.Visible;
        txtGuestName.Visibility = Visibility.Visible;
        lblRoomCode.Visibility = Visibility.Visible;
        txtRoomInput.Visibility = Visibility.Visible;
        btnJoin.Visibility = Visibility.Visible;
        panelGuestStatus.Visibility = Visibility.Collapsed;
        txtGuestStatus.Visibility = Visibility.Collapsed;
        txtDifficulty.Visibility = Visibility.Collapsed;
        guestUrlBox.Visibility = Visibility.Collapsed;
        txtGuestOkHint.Visibility = Visibility.Collapsed;
        btnLeaveGuest.Visibility = Visibility.Collapsed;

        switch (state)
        {
            case "guest-connecting":
                ShowGuestFlow("正在连接房间…", null, "取消");
                break;
            case "guest-starting":
                ShowGuestFlow("正在进入房间…", DifficultyText(snapshot.Difficulty), "取消");
                break;
            case "guest-ok":
                HideGuestForm();
                panelGuestStatus.Visibility = Visibility.Visible;
                txtGuestUrl.Text = snapshot.Url ?? "";
                guestUrlBox.Visibility = Visibility.Visible;
                txtGuestOkHint.Visibility = Visibility.Visible;
                btnLeaveGuest.Content = "离开房间";
                btnLeaveGuest.Visibility = Visibility.Visible;
                break;
        }
    }

    private void ShowHostFlow(string text, string leaveText)
    {
        lblHostName.Visibility = Visibility.Collapsed;
        txtHostName.Visibility = Visibility.Collapsed;
        btnCreate.Visibility = Visibility.Collapsed;
        panelHostStatus.Visibility = Visibility.Visible;
        txtHostStatus.Visibility = Visibility.Visible;
        txtHostStatus.Text = text;
        btnLeaveHost.Content = leaveText;
        btnLeaveHost.Visibility = Visibility.Visible;
    }

    private void ShowGuestFlow(string text, string? difficulty, string leaveText)
    {
        HideGuestForm();
        panelGuestStatus.Visibility = Visibility.Visible;
        txtGuestStatus.Visibility = Visibility.Visible;
        txtGuestStatus.Text = text;
        if (!string.IsNullOrEmpty(difficulty))
        {
            txtDifficulty.Text = difficulty;
            txtDifficulty.Visibility = Visibility.Visible;
        }
        btnLeaveGuest.Content = leaveText;
        btnLeaveGuest.Visibility = Visibility.Visible;
    }

    private void HideGuestForm()
    {
        lblGuestName.Visibility = Visibility.Collapsed;
        txtGuestName.Visibility = Visibility.Collapsed;
        lblRoomCode.Visibility = Visibility.Collapsed;
        txtRoomInput.Visibility = Visibility.Collapsed;
        btnJoin.Visibility = Visibility.Collapsed;
    }

    private void UpdateActions()
    {
        string state = _last.State;
        bool idle = state is "waiting" or "";
        bool canStart = idle && _started && _terracotta.IsReady && !_busy && !_starting;

        btnCreate.IsEnabled = canStart;
        btnJoin.IsEnabled = canStart;

        bool edit = !_busy && !_starting;
        txtHostName.IsEnabled = edit;
        txtGuestName.IsEnabled = edit;
        txtRoomInput.IsEnabled = edit;

        btnBack.IsEnabled = edit;
        btnLeaveHost.IsEnabled = edit;
        btnLeaveGuest.IsEnabled = edit;
        btnCopyRoom.IsEnabled = edit;
        btnCopyUrl.IsEnabled = edit;
    }

    #endregion

    #region 操作

    private async void BtnCreate_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _starting) return;
        if (!_terracotta.IsReady)
        {
            ShowActionError("联机组件还在准备中，请稍候。");
            return;
        }

        string name = (txtHostName.Text ?? "").Trim();
        if (name.Length == 0)
        {
            ShowActionError("请先填写显示名。");
            return;
        }

        RememberName(name);
        SetBusy(true);
        try
        {
            await _terracotta.CreateRoomAsync(name);
        }
        catch (Exception ex)
        {
            SetBusy(false);
            ShowActionError(UserMessage(ex));
        }
    }

    private async void BtnJoin_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _starting) return;
        if (!_terracotta.IsReady)
        {
            ShowActionError("联机组件还在准备中，请稍候。");
            return;
        }

        string code = TerracottaService.NormalizeRoomCode(txtRoomInput.Text);
        if (code.Length == 0)
        {
            ShowActionError("请先填写房间码。");
            return;
        }

        string name = (txtGuestName.Text ?? "").Trim();
        if (name.Length == 0)
        {
            ShowActionError("请先填写显示名。");
            return;
        }

        RememberName(name);
        SetBusy(true);
        try
        {
            await _terracotta.JoinRoomAsync(code, name);
        }
        catch (Exception ex)
        {
            SetBusy(false);
            ShowActionError(UserMessage(ex));
        }
    }

    private async void BtnLeaveHost_Click(object sender, RoutedEventArgs e) => await LeaveAsync();

    private async void BtnLeaveGuest_Click(object sender, RoutedEventArgs e) => await LeaveAsync();

    private async void BtnBack_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            await _terracotta.BackToIdleAsync();
            errorBanner.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            SetBusy(false);
            ShowActionError(UserMessage(ex));
        }
    }

    private async Task LeaveAsync()
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            await _terracotta.BackToIdleAsync();
        }
        catch (Exception ex)
        {
            SetBusy(false);
            ShowActionError(UserMessage(ex));
        }
    }

    private void BtnRetryPrepare_Click(object sender, RoutedEventArgs e)
    {
        if (_starting) return;
        _ = StartAsync();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        if (busy)
        {
            HideActionError();
            _busyTimer.Stop();
            _busyTimer.Start();
        }
        else
        {
            _busyTimer.Stop();
        }
        UpdateActions();
    }

    #endregion

    #region 复制与链接

    private void BtnCopyRoom_Click(object sender, RoutedEventArgs e)
        => CopyText(txtRoomCode.Text, "房间码已复制");

    private void BtnCopyUrl_Click(object sender, RoutedEventArgs e)
        => CopyText(txtGuestUrl.Text, "直连地址已复制");

    private static void CopyText(string text, string message)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            Clipboard.SetText(text);
            Notifications.Info(message);
        }
        catch
        {
        }
    }

    private void LinkTerracotta_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = TerracottaUrl, UseShellExecute = true });
        }
        catch
        {
        }
    }

    #endregion

    #region 文案

    private void ShowActionError(string message)
    {
        txtActionError.Text = message;
        txtActionError.Visibility = Visibility.Visible;
    }

    private void HideActionError()
    {
        txtActionError.Text = "";
        txtActionError.Visibility = Visibility.Collapsed;
    }

    private static string ExceptionText(int type) => type switch
    {
        0 => "无法连接房主，房间可能已关闭",
        1 => "与房主的连接已中断",
        2 => "联机组件异常，请重试",
        3 => "房主联机组件异常",
        4 => "房主已退出存档，房间已关闭",
        5 => "联机数据异常，请重试",
        _ => "联机出现异常，请重试"
    };

    private static string DifficultyText(string? difficulty) => difficulty?.ToUpperInvariant() switch
    {
        "EASIEST" => "难度：很容易",
        "SIMPLE" => "难度：简单",
        "MEDIUM" => "难度：中等",
        "TOUGH" => "难度：困难",
        "UNKNOWN" => "难度：未知",
        _ => ""
    };

    private static string UserMessage(Exception ex)
        => ex is TerracottaException && !string.IsNullOrWhiteSpace(ex.Message)
            ? ex.Message
            : "联机组件暂时不可用，请重试。";

    private void RememberName(string name)
    {
        if (_settings.MultiplayerPlayerName == name) return;
        _settings.MultiplayerPlayerName = name;
        _settings.Save();
    }

    #endregion
}
