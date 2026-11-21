using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using wpfhw.Services;

namespace wpfhw.Views;

/// <summary>
/// 启动页：顶部是当前实例与“实例选择”，中间是玩家头像（胶囊切换正版 / 离线）与启动按钮。
/// 整合包压缩包可以直接拖进来，会交给任务管理安装。
/// </summary>
public partial class LaunchView : UserControl, INavPage
{
    private readonly AppSettings _settings = AppServices.Settings;
    private readonly InstanceStore _instances = AppServices.Instances;
    private readonly MicrosoftAuthService _auth = AppServices.Auth;

    private bool _syncingOffline;
    private bool _launching;
    private string? _skinName;

    public LaunchView()
    {
        InitializeComponent();
        _instances.Changed += (_, _) => Dispatcher.BeginInvoke(UpdateCurrent);
        _auth.Changed += (_, _) => Dispatcher.BeginInvoke(UpdateAccount);
        JavaProvisioner.Changed += (_, _) => Dispatcher.BeginInvoke(UpdateCurrent);
        Loaded += (_, _) => UpdateCurrent();
    }

    public void OnNavigatedTo()
    {
        // 窗口很宽时限制中间卡片宽度，避免启动按钮被拉得过长。
        double width = ActualWidth > 0 ? ActualWidth : Width;
        launchCard.MaxWidth = Math.Clamp(width * 0.6, 560, 820);

        txtLaunchStatus.Text = "";
        UpdateCurrent();
        UpdateAccount();
        ApplyLoginMode(false);
        _ = LoadSkinAsync();
        RefreshOfflineHistory();
        _ = RestoreAuthAsync();
    }

    #region 当前实例

    private void UpdateCurrent()
    {
        var instance = _instances.Selected;
        bool hasInstance = instance != null;
        btnLaunch.IsEnabled = hasInstance && !_launching;
        btnInstanceSettings.IsEnabled = hasInstance;

        int requiredJava = instance == null ? 0 : _instances.RequiredJava(instance);
        bool javaReady = requiredJava <= 0 || JavaProvisioner.HasSuitable(requiredJava);
        btnLaunch.Opacity = javaReady ? 1 : 0.55;
        btnLaunch.ToolTip = javaReady
            ? null
            : $"缺少 Java {requiredJava}，点击启动会自动下载";

        string? icon = instance == null ? null : _instances.GetIcon(instance);
        if (icon != null)
        {
            imgInstanceIcon.Source = TryLoadImage(icon);
            imgInstanceIcon.Visibility = Visibility.Visible;
            txtInstanceInitial.Visibility = Visibility.Collapsed;
        }
        else
        {
            imgInstanceIcon.Source = null;
            imgInstanceIcon.Visibility = Visibility.Collapsed;
            txtInstanceInitial.Text = string.IsNullOrWhiteSpace(instance?.Name)
                ? "?" : instance.Name[..1].ToUpperInvariant();
            txtInstanceInitial.Visibility = Visibility.Visible;
        }

        if (instance == null)
        {
            txtInstanceName.Text = "还没有实例";
            txtInstanceVersion.Text = "点右上角“实例选择”安装或导入一个实例";
            return;
        }

        txtInstanceName.Text = instance.Name;
        txtInstanceVersion.Text = instance.VersionDisplay;
    }

    private static ImageSource? TryLoadImage(string path)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path, UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    private void BtnInstances_Click(object sender, RoutedEventArgs e) => AppServices.OpenInstancePicker?.Invoke();

    private void BtnInstanceSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_instances.Selected is { } instance)
            AppServices.OpenInstanceSettings?.Invoke(instance, true);
        else
            txtLaunchStatus.Text = "请先在实例选择里选一个实例";
    }

    #endregion

    #region 账号

    private void LoginMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        _settings.LoginMode = btn.Tag?.ToString() == "Microsoft" ? LoginMode.Microsoft : LoginMode.Offline;
        _settings.Save();
        ApplyLoginMode(true);
        UpdateAccount();
        _ = LoadSkinAsync();
    }

    private void ApplyLoginMode(bool animate)
    {
        bool microsoft = _settings.LoginMode == LoginMode.Microsoft;
        Button active = microsoft ? btnModeMicrosoft : btnModeOffline;

        foreach (var button in loginPanel.Children.OfType<Button>())
        {
            button.SetResourceReference(Control.ForegroundProperty, "ThemeTertiaryText");
            button.SetResourceReference(Control.BackgroundProperty, "Transparent");
            button.FontWeight = FontWeights.Normal;
        }
        active.SetResourceReference(Control.ForegroundProperty, "ThemeAccent");
        active.SetResourceReference(Control.BackgroundProperty, "ThemeAccentSoft");
        active.FontWeight = FontWeights.SemiBold;

        panelMs.Visibility = microsoft ? Visibility.Visible : Visibility.Collapsed;
        panelOffline.Visibility = microsoft ? Visibility.Collapsed : Visibility.Visible;

        // 切回离线模式时把上次使用的名字带回来，避免输入框是空的。
        if (!microsoft && txtOfflineName.Text != _settings.OfflineUsername)
        {
            _syncingOffline = true;
            txtOfflineName.Text = _settings.OfflineUsername;
            _syncingOffline = false;
        }
    }

    private void UpdateAccount()
    {
        if (_settings.LoginMode == LoginMode.Microsoft)
        {
            var profile = _auth.Current;
            txtPlayerName.Text = profile?.Name ?? "未登录";
            if (profile != null)
            {
                HideStatus();
            }
            else if (_auth.HasSavedToken && !string.IsNullOrWhiteSpace(_auth.LastRestoreError))
            {
                ShowStatus($"自动登录失败：{_auth.LastRestoreError}，请点“切换账号”重新登录");
            }
            else
            {
                HideStatus();
            }

            if (_accountName != profile?.Name)
            {
                _accountName = profile?.Name;
                _ = LoadSkinAsync();
            }
        }
        else
        {
            txtPlayerName.Text = _settings.OfflineUsername;
            bool valid = OfflineIdentity.IsValidName(_settings.OfflineUsername);
            txtOfflineHint.Text = valid ? "" : "游戏名需为 3-16 位字母、数字或下划线";
            txtOfflineHint.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
            HideStatus();
        }
    }

    private string? _accountName;

    private void ShowStatus(string text)
    {
        txtAccountStatus.Text = text;
        accountStatus.Visibility = Visibility.Visible;
    }

    private void HideStatus() => accountStatus.Visibility = Visibility.Collapsed;

    private async Task RestoreAuthAsync()
    {
        try
        {
            await _auth.TryRestoreAsync();
        }
        catch
        {
        }

        UpdateAccount();
    }

    private void BtnProfile_Click(object sender, RoutedEventArgs e)
    {
        // 无论启动器里是否已登录，都直接打开官方档案页，由网页自己处理登录。
        Notifications.Info("正在打开玩家档案…");
        if (OpenUrl("https://www.minecraft.net/msaprofile/mygames"))
            Notifications.Info("已在浏览器中打开玩家档案");
    }

    private void BtnCape_Click(object sender, RoutedEventArgs e)
    {
        Notifications.Info("正在打开披风设置…");
        if (OpenUrl("https://www.minecraft.net/msaprofile/mygames/editskin"))
            Notifications.Info("已在浏览器中打开披风设置");
    }

    private async void BtnSwitchAccount_Click(object sender, RoutedEventArgs e) => await SignInAsync();

    private async Task SignInAsync()
    {
        _settings.LoginMode = LoginMode.Microsoft;
        _settings.Save();
        ApplyLoginMode(true);
        ShowStatus("正在打开 Microsoft 登录窗口...");

        try
        {
            await _auth.SignInAsync();
        }
        catch (OperationCanceledException)
        {
            ShowStatus("已取消登录");
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message);
        }

        UpdateAccount();
        _ = LoadSkinAsync();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr ShellExecuteW(IntPtr hwnd, string? operation,
                                               string file, string? parameters,
                                               string? directory, int showCommand);

    private static bool OpenUrl(string url)
    {
        // 优先走 Windows 原生 ShellExecute，比 Process.Start 对 URL 关联更可靠。
        try
        {
            var result = ShellExecuteW(IntPtr.Zero, "open", url, null, null, 1);
            if (result.ToInt64() > 32) return true;
        }
        catch
        {
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c start \"\" \"{url}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            });
            return true;
        }
        catch (Exception ex)
        {
            Notifications.Error("无法打开网页",
                $"系统没有成功打开浏览器。\n{ex.Message}\n请手动复制链接：{url}", url);
            return false;
        }
    }

    #endregion

    #region 离线账户

    private void OfflineName_Changed(object sender, TextChangedEventArgs e)
    {
        if (_syncingOffline) return;
        _settings.OfflineUsername = txtOfflineName.Text.Trim();
        _settings.Save();
        if (_settings.LoginMode == LoginMode.Offline)
            UpdateAccount();
    }

    private void OfflineName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        CommitOfflineName();
        e.Handled = true;
    }

    private void OfflineName_LostFocus(object sender, RoutedEventArgs e) => CommitOfflineName();

    /// <summary>输入合法游戏名后记入历史，离线登录不弹额外确认。</summary>
    private void CommitOfflineName()
    {
        string name = txtOfflineName.Text.Trim();
        if (!OfflineIdentity.IsValidName(name)) return;

        _settings.LoginMode = LoginMode.Offline;
        _settings.OfflineUsername = name;
        _settings.RememberOfflineUser(name);
        _settings.Save();
        RefreshOfflineHistory();
        UpdateAccount();
        _ = LoadSkinAsync();
    }

    private void OfflineHistory_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingOffline) return;
        if (cbbOfflineHistory.SelectedItem is not string name) return;
        _syncingOffline = true;
        txtOfflineName.Text = name;
        _syncingOffline = false;
        _settings.OfflineUsername = name;
        _settings.Save();
    }

    private void RefreshOfflineHistory()
    {
        _syncingOffline = true;
        try
        {
            cbbOfflineHistory.ItemsSource = _settings.OfflineUsernames.ToList();
            if (!_settings.OfflineUsernames.Contains(_settings.OfflineUsername))
                cbbOfflineHistory.SelectedItem = null;
        }
        finally
        {
            _syncingOffline = false;
        }
    }

    #endregion

    #region 皮肤头像

    private async Task LoadSkinAsync()
    {
        // 离线账户没有皮肤，固定用史蒂夫头像。
        if (_settings.LoginMode != LoginMode.Microsoft || _auth.Current is not { } profile)
        {
            _skinName = _settings.OfflineUsername;
            ShowSteveAvatar();
            return;
        }

        _skinName = profile.Name;
        if (string.IsNullOrWhiteSpace(profile.SkinUrl))
        {
            ShowSteveAvatar();
            return;
        }

        try
        {
            // 直接使用 Minecraft 档案返回的官方皮肤纹理，不再经过第三方头像站。
            string url = profile.SkinUrl.Replace("http://", "https://", StringComparison.OrdinalIgnoreCase);
            string local = await IconCache.GetLocalPathAsync(url, AppServices.Http, CancellationToken.None);
            if (_skinName != profile.Name) return;

            var avatar = SkinAvatar.FromSkinFile(local);
            if (avatar == null)
            {
                ShowSteveAvatar();
                return;
            }

            imgSkin.Source = avatar;
            imgSkin.Visibility = Visibility.Visible;
        }
        catch
        {
            if (_skinName == profile.Name) ShowSteveAvatar();
        }
    }

    private void ShowSteveAvatar()
    {
        imgSkin.Source = SkinAvatar.Steve;
        imgSkin.Visibility = Visibility.Visible;
    }

#endregion

    #region 启动

    private async void BtnLaunch_Click(object sender, RoutedEventArgs e)
    {
        if (_launching) return;
        var instance = _instances.Selected;
        if (instance == null)
        {
            txtLaunchStatus.Text = "请先在实例选择里选一个实例";
            return;
        }

        if (string.IsNullOrWhiteSpace(instance.VersionId) ||
            !AppServices.Versions.IsInstalled(instance.VersionId))
        {
            txtLaunchStatus.Text = "该实例的版本尚未安装，请先在下载页安装";
            return;
        }

        int requiredJava = _instances.RequiredJava(instance);
        if (requiredJava > 0 && !JavaProvisioner.HasSuitable(requiredJava))
        {
            if (JavaProvisioner.IsQueued(requiredJava))
            {
                Notifications.Warn($"Java {requiredJava} 正在下载，请稍候");
            }
            else
            {
                JavaProvisioner.QueueIfMissing(requiredJava);
                Notifications.Warn($"缺少 Java {requiredJava}，已加入任务管理自动下载（清华镜像）");
            }

            txtLaunchStatus.Text = $"缺少 Java {requiredJava}，正在自动下载";
            return;
        }

        LaunchIdentity identity;
        if (_settings.LoginMode == LoginMode.Offline)
        {
            string name = _settings.OfflineUsername.Trim();
            if (!OfflineIdentity.IsValidName(name))
            {
                txtLaunchStatus.Text = "离线游戏名需为 3-16 位字母、数字或下划线";
                return;
            }
            identity = OfflineIdentity.Create(name);
        }
        else
        {
            try
            {
                identity = await _auth.GetIdentityAsync();
            }
            catch (Exception ex)
            {
                txtLaunchStatus.Text = ex.Message;
                return;
            }
        }

        _launching = true;
        btnLaunch.IsEnabled = false;
        txtLaunchStatus.Text = "正在准备启动...";

        try
        {
            var progress = new Progress<string>(message => txtLaunchStatus.Text = message);
            var process = await AppServices.Launcher.LaunchAsync(
                instance, identity, progress, CancellationToken.None);

            instance.LastPlayed = DateTime.Now;
            _instances.Save();
            AppServices.Running.Track(instance, process);

            // 不显示 PID；只明确告诉玩家游戏已经启动。
            txtLaunchStatus.Text = "";
            Notifications.Info($"已启动 {instance.Name}");
            UpdateCurrent();
        }
        catch (Exception ex)
        {
            txtLaunchStatus.Text = "启动失败，详情见弹窗";
            string logPath = Path.Combine(
                _instances.GetGameDir(instance), "logs", "launcher-java.log");
            Notifications.Error("启动失败", ex.ToString(), logPath);
        }
        finally
        {
            _launching = false;
            UpdateCurrent();
        }
    }

    #endregion

    #region 拖入整合包

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        bool hasFile = e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = hasFile ? DragDropEffects.Copy : DragDropEffects.None;
        dropOverlay.Visibility = hasFile ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    private void Root_Drop(object sender, DragEventArgs e)
    {
        dropOverlay.Visibility = Visibility.Collapsed;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;

        int added = 0;
        foreach (string path in paths.Where(File.Exists))
        {
            AppServices.Modpacks.Import(path);
            added++;
        }

        txtLaunchStatus.Text = added > 0
            ? $"已把 {added} 个整合包交给任务管理"
            : "请拖入整合包文件（.mrpack 或 .zip）";
        AppServices.Tasks.SignalAttention();
    }

    #endregion
}
