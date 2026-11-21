using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using wpfhw.Services;

namespace wpfhw.Views;

/// <summary>
/// 原版游戏版本列表：点一个版本进入加载器页面选加载器并安装；
/// “全部安装”把未安装的版本按纯原版一起交给任务管理。
/// </summary>
public partial class VanillaDownloadView : UserControl
{
    private readonly MinecraftVersionService _versions = AppServices.Versions;
    private readonly TaskCenter _tasks = AppServices.Tasks;

    private List<MinecraftVersionSummary> _all = new();
    private bool _loading;
    private bool _loaded;
    private bool _installedSyncScheduled;

    public VanillaDownloadView()
    {
        InitializeComponent();
        cbbChannel.SelectedIndex = 1;
        _tasks.Changed += (_, _) => ScheduleInstalledSync();
    }

    /// <summary>选中某个版本后，由下载页负责打开加载器页面。</summary>
    public event EventHandler<MinecraftVersionSummary>? VersionSelected;

    public void OnActivated() => _ = EnsureLoadedAsync();

    private async Task EnsureLoadedAsync()
    {
        if (_loading || _loaded) return;
        _loading = true;
        txtStatus.Text = "正在获取 Minecraft 版本列表...";
        statusDot.Visibility = Visibility.Visible;

        try
        {
            var manifest = await _versions.GetManifestAsync();
            _all = manifest.Versions;
            RefreshInstalledFlags();
            _loaded = true;
            ApplyFilter();
        }
        catch (Exception ex)
        {
            txtStatus.Text = $"加载失败：{ex.Message}";
        }
        finally
        {
            _loading = false;
            statusDot.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshInstalledFlags()
    {
        foreach (var version in _all)
            version.Installed = _versions.IsInstalled(version.Id);
    }

    /// <summary>任务状态变化时刷新“已安装”标记，不必手动点刷新。</summary>
    private void ScheduleInstalledSync()
    {
        if (_installedSyncScheduled || !IsLoaded) return;
        _installedSyncScheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _installedSyncScheduled = false;
            if (!_loaded) return;
            RefreshInstalledFlags();
            UpdateStatus();
        });
    }

    private void ApplyFilter()
    {
        if (!IsInitialized || lstVersions == null || !_loaded) return;

        string channel = (cbbChannel.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "全部版本";
        string query = txtVersionSearch.Text.Trim();
        IEnumerable<MinecraftVersionSummary> list = channel switch
        {
            "正式版" => _all.Where(v => v.IsRelease),
            "快照" => _all.Where(v => v.IsSnapshot),
            _ => _all
        };
        if (query.Length > 0)
            list = list.Where(v => v.Id.Contains(query, StringComparison.OrdinalIgnoreCase));

        var result = list.ToList();
        lstVersions.ItemsSource = result;
        txtCount.Text = $"{result.Count} 个版本";
        txtLoaderEmpty.Visibility = result.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (!_loaded) return;
        txtStatus.Text = $"已加载 {_all.Count} 个版本 · 当前显示 {lstVersions.Items.Count} 个";
    }

    private void Channel_Changed(object sender, SelectionChangedEventArgs e) => ApplyFilter();

    private void VersionSearch_Changed(object sender, TextChangedEventArgs e) => ApplyFilter();

    private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _loaded = false;
        btnRefresh.IsEnabled = false;
        try
        {
            await EnsureLoadedAsync();
        }
        finally
        {
            btnRefresh.IsEnabled = true;
        }
    }

    private void Versions_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (lstVersions.SelectedItem is not MinecraftVersionSummary summary) return;
        lstVersions.SelectedItem = null;
        VersionSelected?.Invoke(this, summary);
    }

    /// <summary>全部安装：把当前列表里的未安装版本按纯原版加入任务管理。</summary>
    private void BtnInstallAll_Click(object sender, RoutedEventArgs e)
    {
        var targets = lstVersions.Items.OfType<MinecraftVersionSummary>().Where(v => !v.Installed).ToList();
        if (targets.Count == 0)
        {
            txtStatus.Text = "当前列表中的版本都已安装";
            return;
        }

        foreach (var summary in targets)
            InstallVanilla(summary);

        txtStatus.Text = $"已把 {targets.Count} 个版本加入任务管理";
    }

    /// <summary>纯原版安装：进任务管理，装完建一个实例。</summary>
    public static void InstallVanilla(MinecraftVersionSummary summary)
    {
        JavaProvisioner.QueueIfMissing(JavaProvisioner.RequiredForMinecraft(summary.Id));
        var task = AppServices.Tasks.Add(summary.Id, "原版");
        var work = AppServices.Downloads.RunTask(task, ct =>
        {
            var progress = new DownloadService.TaskProgress(task, 0, 100);
            return InstallCoreAsync(summary, progress, ct);
        });

        work.ContinueWith(t =>
        {
            if (t.Exception != null)
                AppStorage.Log($"Install {summary.Id} failed: {t.Exception.GetBaseException().Message}");
        }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
    }

    private static async Task InstallCoreAsync(MinecraftVersionSummary summary,
                                               IProgress<InstallProgress> progress, CancellationToken ct)
    {
        if (!AppServices.Versions.IsInstalled(summary.Id))
            await AppServices.Versions.InstallAsync(summary, true, progress, ct);

        var instance = AppServices.Instances.EnsureForVersion(summary.Id);
        InstanceFolders.EnsureCore(instance.GameDir, withMods: false);
    }
}
