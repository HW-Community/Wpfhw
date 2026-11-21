using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using wpfhw.Services;

namespace wpfhw.Views;

/// <summary>实例卡片的数据。</summary>
public sealed class InstanceItem : INotifyPropertyChanged
{
    public required GameInstance Instance { get; init; }
    public string Name => Instance.Name;
    public string VersionDisplay => Instance.VersionDisplay;
    public string LastPlayedDisplay => Instance.LastPlayed == default
        ? "尚未启动" : $"上次启动 {Instance.LastPlayed:yyyy-MM-dd HH:mm}";

    public bool HasIcon => !string.IsNullOrEmpty(IconPath) && File.Exists(IconPath);
    public string? IconPath => AppServices.Instances.GetIcon(Instance);
    public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : Name[..1].ToUpperInvariant();

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}

/// <summary>
/// 实例选择页：已安装的实例都叫“实例”，多个相同版本但加载器不同就是多个实例。
/// 已安装的版本自动成为实例；支持导入整合包，以及把整合包拖进窗口。
/// </summary>
public partial class InstancePickerView : UserControl, INavPage
{
    private readonly ObservableCollection<InstanceItem> _items = new();

    public InstancePickerView()
    {
        InitializeComponent();
        lstInstances.ItemsSource = _items;

        // 安装任务完成后实例会立即出现在列表里，不必退出重进。
        AppServices.Instances.Changed += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (IsVisible) Reload();
        });
    }

    public event EventHandler? BackRequested;

    public void OnNavigatedTo() => Reload();

    private void Reload()
    {
        var selectedId = AppServices.Instances.Selected?.Id;
        _items.Clear();
        foreach (var instance in AppServices.Instances.Items)
        {
            _items.Add(new InstanceItem
            {
                Instance = instance,
                IsSelected = instance.Id == selectedId
            });
        }

        bool empty = _items.Count == 0;
        emptyPanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        lstInstances.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        txtSubtitle.Text = empty
            ? "已安装的版本会自动成为实例"
            : $"{_items.Count} 个实例 · 点击卡片切换，点右上角“⋯”管理";
    }

    private void BtnBack_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);

    private void Card_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || element.DataContext is not InstanceItem item) return;
        AppServices.Instances.Select(item.Instance);
        foreach (var other in _items)
            other.IsSelected = other == item;
        txtStatus.Text = $"当前实例：{item.Name}";
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not InstanceItem item) return;

        var menu = new ContextMenu();
        var settings = new MenuItem { Header = "实例设置" };
        settings.Click += (_, _) => AppServices.OpenInstanceSettings?.Invoke(item.Instance, true);
        var open = new MenuItem { Header = "打开实例文件夹" };
        open.Click += (_, _) =>
        {
            string dir = AppServices.Instances.GetGameDir(item.Instance);
            if (!DownloadIO.OpenFolder(dir)) txtStatus.Text = "文件夹不存在";
        };
        var remove = new MenuItem { Header = "删除实例" };
        remove.Click += (_, _) => DeleteInstance(item);
        menu.Items.Add(settings);
        menu.Items.Add(open);
        menu.Items.Add(new Separator());
        menu.Items.Add(remove);
        menu.PlacementTarget = button;
        menu.IsOpen = true;
    }

    private void DeleteInstance(InstanceItem item)
    {
        var result = MessageBox.Show(
            $"删除实例「{item.Name}」？\n只从列表移除，游戏文件会保留在实例文件夹里。",
            "删除实例", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (result != MessageBoxResult.Yes) return;

        AppServices.Instances.Remove(item.Instance);
        Reload();
        txtStatus.Text = $"已删除实例 {item.Name}";
    }

    #region 导入整合包

    private void BtnImport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择整合包",
            Filter = "整合包|*.mrpack;*.zip;*.pack;*.mcpack|所有文件|*.*",
            Multiselect = true
        };
        if (dialog.ShowDialog() != true) return;
        Import(dialog.FileNames);
    }

    private void Import(IEnumerable<string> paths)
    {
        int added = 0;
        foreach (string path in paths.Where(File.Exists))
        {
            AppServices.Modpacks.Import(path);
            added++;
        }

        if (added == 0) return;
        txtStatus.Text = $"已把 {added} 个整合包交给任务管理，安装完成后会出现在这里";
        Notifications.Info($"已导入 {added} 个整合包，正在后台安装");
        AppServices.Tasks.SignalAttention();
    }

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
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        Import(paths);
    }

    #endregion
}
