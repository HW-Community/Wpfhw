using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using wpfhw.Services;

namespace wpfhw.Views;

/// <summary>模组列表里的一项。</summary>
public sealed class ModItem : INotifyPropertyChanged
{
    public required FileInfo File { get; init; }
    public required string Dir { get; init; }

    public string Name => File.Name;
    public bool IsDisabled => File.Extension.Equals(".jar", StringComparison.OrdinalIgnoreCase) == false;

    /// <summary>Modrinth 上的项目 id，升级前查到后才有。</summary>
    public string? ProjectId { get; set; }
    public bool CanUpdate => ProjectId != null && !IsDisabled && UpdateAvailable;

    private bool _updateAvailable;
    public bool UpdateAvailable
    {
        get => _updateAvailable;
        set
        {
            _updateAvailable = value;
            Notify(nameof(UpdateAvailable));
            Notify(nameof(CanUpdate));
            Notify(nameof(StatusText));
            Notify(nameof(ToggleText));
        }
    }

    public string? LatestVersion { get; set; }
    public string? Status { get; set; }

    public string StatusText => Status ?? (IsDisabled ? "已禁用" : "已启用");

    public string ToggleText => IsDisabled ? "启用" : "禁用";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// 实例设置：修改图标、打开版本文件夹、模组管理（禁用 / 启用 / 删除 / 升级）、Java 选择与内存。
/// </summary>
public partial class InstanceSettingsView : UserControl, INavPage
{
    private readonly ObservableCollection<ModItem> _mods = new();
    private GameInstance? _instance;
    private int _requiredJava;
    private bool _syncingJava;

    public InstanceSettingsView()
    {
        InitializeComponent();
        lstMods.ItemsSource = _mods;
    }

    public event EventHandler? BackRequested;

    public void Show(GameInstance instance)
    {
        _instance = instance;
        _requiredJava = AppServices.Instances.RequiredJava(instance);
        txtTitle.Text = instance.Name;
        txtName.Text = instance.Name;
        txtMeta.Text = $"{instance.VersionDisplay} · {AppServices.Instances.GetGameDir(instance)}";
        txtInitial.Text = string.IsNullOrWhiteSpace(instance.Name) ? "?" : instance.Name[..1].ToUpperInvariant();
        txtMemory.Text = instance.MemoryMb?.ToString() ?? "";

        LoadIcon(instance);
        LoadJava(instance);
        LoadMods(instance);
        txtStatus.Text = "";
    }

    public void OnNavigatedTo()
    {
        if (_instance != null) Show(_instance);
    }

    private void BtnBack_Click(object sender, RoutedEventArgs e)
    {
        SaveQuietly();
        BackRequested?.Invoke(this, EventArgs.Empty);
    }

    #region 图标

    private void LoadIcon(GameInstance instance)
    {
        string? path = AppServices.Instances.GetIcon(instance);
        var image = path == null ? null : TryLoadImage(path);
        imgIcon.Source = image;
        imgIcon.Visibility = image != null ? Visibility.Visible : Visibility.Collapsed;
        txtInitial.Visibility = image != null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static BitmapImage? TryLoadImage(string path)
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

    private void BtnChangeIcon_Click(object sender, RoutedEventArgs e)
    {
        if (_instance == null) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择实例图标",
            Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.ico"
        };
        if (dialog.ShowDialog() != true) return;

        AppServices.Instances.SetIconFromFile(_instance, dialog.FileName);
        LoadIcon(_instance);
        txtStatus.Text = "图标已更新";
    }

    #endregion

    #region 文件夹

    private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_instance == null) return;
        string dir = AppServices.Instances.GetGameDir(_instance);
        if (!DownloadIO.OpenFolder(dir)) txtStatus.Text = "实例文件夹不存在";
    }

    private void BtnOpenMods_Click(object sender, RoutedEventArgs e)
    {
        if (_instance == null) return;
        string dir = Path.Combine(AppServices.Instances.GetGameDir(_instance), InstanceFolders.Mods);
        Directory.CreateDirectory(dir);
        DownloadIO.OpenFolder(dir);
    }

    private void BtnCreateDatapack_Click(object sender, RoutedEventArgs e)
    {
        if (_instance == null) return;
        string dir = Path.Combine(AppServices.Instances.GetGameDir(_instance), InstanceFolders.Datapacks);
        try
        {
            Directory.CreateDirectory(dir);
            txtStatus.Text = "已创建数据包文件夹";
            DownloadIO.OpenFolder(dir);
        }
        catch (Exception ex)
        {
            txtStatus.Text = $"创建失败：{ex.Message}";
        }
    }

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_instance == null) return;
        var result = MessageBox.Show(
            $"删除实例「{_instance.Name}」？\n只从列表移除，游戏文件会保留。",
            "删除实例", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (result != MessageBoxResult.Yes) return;

        AppServices.Instances.Remove(_instance);
        _instance = null;
        BackRequested?.Invoke(this, EventArgs.Empty);
    }

    #endregion

    #region Java

    private void LoadJava(GameInstance instance)
    {
        _syncingJava = true;
        try
        {
            var runtimes = JavaManager.Detect();
            var options = new List<JavaChoice> { new(null, "自动选择（推荐）") };
            options.AddRange(runtimes.Select(r => new JavaChoice(r.Path, r.DisplayFull)));

            if (!string.IsNullOrWhiteSpace(instance.JavaPath) &&
                options.All(o => !string.Equals(o.Path, instance.JavaPath, StringComparison.OrdinalIgnoreCase)))
                options.Add(new JavaChoice(instance.JavaPath, "手动指定的 Java（不可用）"));

            cbbJava.ItemsSource = options;
            cbbJava.SelectedItem = options.FirstOrDefault(o =>
                string.Equals(o.Path, instance.JavaPath, StringComparison.OrdinalIgnoreCase)) ?? options[0];

            var matched = JavaManager.FindMatching(_requiredJava);
            string requirement = _requiredJava > 0
                ? $"该版本需要 Java {_requiredJava} 或更高版本。"
                : "该版本没有指定 Java 版本要求。";
            txtJavaRequirement.Text = matched != null
                ? $"{requirement} 自动选择：{matched.DisplayFull}。"
                : $"{requirement} 本机没有匹配的 Java，启动时会自动下载。";
            btnDownloadJava.Visibility = _requiredJava > 0 ? Visibility.Visible : Visibility.Collapsed;
            btnDownloadJava.Content = $"下载 Java {_requiredJava}";
        }
        finally
        {
            _syncingJava = false;
        }
    }

    private void Java_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingJava || _instance == null) return;
        if (cbbJava.SelectedItem is not JavaChoice choice) return;
        _instance.JavaPath = choice.Path;
        AppServices.Instances.Save();
        txtStatus.Text = "Java 已保存";
    }

    private async void BtnDownloadJava_Click(object sender, RoutedEventArgs e)
    {
        if (_instance == null || _requiredJava <= 0) return;
        btnDownloadJava.IsEnabled = false;
        txtStatus.Text = $"正在下载 Java {_requiredJava}...";
        try
        {
            var progress = new Progress<InstallProgress>(p => txtStatus.Text = p.Message);
            var runtime = await JavaManager.DownloadAsync(_requiredJava, progress, CancellationToken.None);
            _instance.JavaPath = runtime.Path;
            AppServices.Instances.Save();
            LoadJava(_instance);
            txtStatus.Text = $"已下载 {runtime.DisplayFull} 并设为该实例使用";
        }
        catch (Exception ex)
        {
            txtStatus.Text = $"下载失败：{ex.Message}";
        }
        finally
        {
            btnDownloadJava.IsEnabled = true;
        }
    }

    #endregion

    #region 模组

    private void LoadMods(GameInstance instance)
    {
        _mods.Clear();
        string dir = Path.Combine(AppServices.Instances.GetGameDir(instance), InstanceFolders.Mods);
        try
        {
            if (Directory.Exists(dir))
            {
                foreach (string file in Directory.GetFiles(dir, "*.jar*").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    _mods.Add(new ModItem { File = new FileInfo(file), Dir = dir });
                }
            }
        }
        catch (Exception ex)
        {
            txtStatus.Text = $"读取模组文件夹失败：{ex.Message}";
        }

        txtNoMods.Visibility = _mods.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        txtModSummary.Text = _mods.Count == 0
            ? "没有模组"
            : $"共 {_mods.Count} 个模组 · {_mods.Count(m => !m.IsDisabled)} 个启用";
    }

    private void BtnRefreshMods_Click(object sender, RoutedEventArgs e)
    {
        if (_instance != null) LoadMods(_instance);
    }

    private void ModToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not ModItem item) return;
        string path = item.File.FullName;
        string target = item.IsDisabled
            ? Path.ChangeExtension(path, ".jar")
            : path + ".disabled";
        try
        {
            File.Move(path, target, true);
            if (_instance != null) LoadMods(_instance);
            txtStatus.Text = item.IsDisabled ? "已启用" : "已禁用";
        }
        catch (Exception ex)
        {
            txtStatus.Text = $"操作失败：{ex.Message}";
        }
    }

    private void ModDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not ModItem item) return;
        try
        {
            File.Delete(item.File.FullName);
            _mods.Remove(item);
            txtNoMods.Visibility = _mods.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            txtModSummary.Text = $"共 {_mods.Count} 个模组 · {_mods.Count(m => !m.IsDisabled)} 个启用";
            txtStatus.Text = $"已删除 {item.Name}";
        }
        catch (Exception ex)
        {
            txtStatus.Text = $"删除失败：{ex.Message}";
        }
    }

    private async void ModUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not ModItem item) return;
        await UpdateModAsync(item);
    }

    private async void BtnUpdateAll_Click(object sender, RoutedEventArgs e)
    {
        if (_instance == null) return;
        var targets = _mods.Where(m => !m.IsDisabled).ToList();
        if (targets.Count == 0) return;

        int updated = 0;
        foreach (var item in targets)
        {
            if (await UpdateModAsync(item, quiet: true)) updated++;
        }
        LoadMods(_instance);
        txtStatus.Text = $"已检查 {targets.Count} 个模组，更新 {updated} 个";
    }

    /// <summary>按文件哈希在 Modrinth 上找到对应项目，再取适配当前版本的更新。</summary>
    private async Task<bool> UpdateModAsync(ModItem item, bool quiet = false)
    {
        if (_instance == null) return false;
        if (!quiet) txtStatus.Text = $"正在检查 {item.Name}...";

        try
        {
            string sha1 = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(
                await File.ReadAllBytesAsync(item.File.FullName))).ToLowerInvariant();

            string projectId = await ResolveProjectIdAsync(sha1);
            if (projectId.Length == 0)
            {
                item.Status = "Modrinth 上没有找到这个模组";
                return false;
            }

            item.ProjectId = projectId;
            string gameVersion = _instance.VersionId;
            string loader = LoaderTag(_instance.Loader);
            var version = await FindVersionAsync(projectId, gameVersion, loader);
            if (version == null)
            {
                item.Status = "已是最新版本";
                item.UpdateAvailable = false;
                return false;
            }

            var file = version.Value.File;
            string dir = item.Dir;
            await AppServices.Downloads.DownloadFileAsync(new[] { file.Url }, dir, file.FileName,
                file.Size, overwrite: true, duplicateSuffix: false, progress: null,
                CancellationToken.None, file.Sha1);

            try { File.Delete(item.File.FullName); } catch { }
            item.LatestVersion = version.Value.Number;
            item.Status = $"已更新到 {version.Value.Number}";
            item.UpdateAvailable = false;
            if (!quiet) txtStatus.Text = $"{item.Name} 已更新到 {version.Value.Number}";
            return true;
        }
        catch (Exception ex)
        {
            item.Status = $"检查失败：{ex.Message}";
            if (!quiet) txtStatus.Text = item.Status;
            return false;
        }
    }

    private static string LoaderTag(string loader) => loader.ToLowerInvariant() switch
    {
        "fabric" => "fabric",
        "forge" => "forge",
        "neoforge" => "neoforge",
        _ => "minecraft"
    };

    private async Task<string> ResolveProjectIdAsync(string sha1)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.modrinth.com/v2/version_file/" + sha1)
        {
            Content = new StringContent("{\"algorithm\":\"sha1\"}", System.Text.Encoding.UTF8, "application/json")
        };
        using var response = await AppServices.Http.SendAsync(request);
        if (!response.IsSuccessStatusCode) return "";
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.TryGetProperty("project_id", out var id) ? id.GetString() ?? "" : "";
    }

    private async Task<(string Number, ModFile File)?> FindVersionAsync(string projectId, string gameVersion,
                                                                         string loader)
    {
        string url = $"https://api.modrinth.com/v2/project/{projectId}/version" +
                     $"?game_versions={Uri.EscapeDataString("[\"" + gameVersion + "\"]")}" +
                     $"&loaders={Uri.EscapeDataString("[\"" + loader + "\"]")}";
        string json = await AppServices.Http.GetStringAsync(url);
        var versions = JsonSerializer.Deserialize<List<ModVersion>>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });
        var latest = versions?.FirstOrDefault();
        var file = latest?.Files.FirstOrDefault(f => f.IsPrimary) ?? latest?.Files.FirstOrDefault();
        return latest == null || file == null ? null : (latest.VersionNumber, file);
    }
#endregion

    #region 保存

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (!SaveQuietly())
        {
            txtStatus.Text = "内存需为 512-32768 之间的整数，或留空使用全局默认";
        }
    }

    private bool SaveQuietly()
    {
        if (_instance == null) return true;

        int? memory = null;
        string text = txtMemory.Text.Trim();
        if (text.Length > 0)
        {
            if (!int.TryParse(text, out int value) || value < 512 || value > 32768)
                return false;
            memory = value;
        }

        _instance.MemoryMb = memory;
        AppServices.Instances.Save();
        txtStatus.Text = "设置已保存";
        return true;
    }

    #endregion
}

/// <summary>Java 下拉项：显示“发行公司 + 版本”，不显示长路径。</summary>
public sealed record JavaChoice(string? Path, string Display)
{
    public override string ToString() => Display;
}
