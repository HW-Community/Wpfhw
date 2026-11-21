using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using wpfhw.Services;

namespace wpfhw.Views;

/// <summary>加载器选择项：一个卡片对应一种加载器。</summary>
public sealed class LoaderOption
{
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public bool IsFabricApi { get; init; }

    public List<LoaderBuild> Latest { get; } = new();
    public List<LoaderBuild> Recommended { get; } = new();
    public List<LoaderBuild> History { get; } = new();

    /// <summary>选中的版本；空表示安装时自动选最新的。</summary>
    public string SelectedVersion { get; set; } = "";
    public bool Expanded { get; set; }
    public bool IsNavigated { get; set; }
    public bool ShowAllHistory { get; set; }
    public string Error { get; set; } = "";

    public LoaderBuild? Current =>
        Latest.Concat(Recommended).Concat(History)
            .FirstOrDefault(b => string.Equals(b.Version, SelectedVersion, StringComparison.OrdinalIgnoreCase));

    public string SelectionText => string.IsNullOrWhiteSpace(SelectedVersion) ? "未选择" : SelectedVersion;

    public bool HasAny => Latest.Count + Recommended.Count + History.Count > 0;
}

public sealed record LoaderBuild(string Version, string Tag)
{
    public string Label => string.IsNullOrEmpty(Tag) ? Version : $"{Version}（{Tag}）";
}

/// <summary>
/// 版本加载器页面：竖向四张卡片，右侧显示加载器版本；同一时间只能选一种加载器，
/// 选中后其余卡片置灰，底部“开始安装”把任务交给任务管理。
/// </summary>
public partial class LoaderSelectView : UserControl
{
    private readonly List<LoaderOption> _options = new();
    private MinecraftVersionSummary? _summary;

    public LoaderSelectView()
    {
        InitializeComponent();
        _options.Add(new LoaderOption
        {
            Key = "vanilla",
            Title = "原版",
            Description = "不装任何加载器"
        });
        _options.Add(new LoaderOption
        {
            Key = "fabric",
            Title = "Fabric",
            Description = "轻量加载器，适合大多数模组"
        });
        _options.Add(new LoaderOption
        {
            Key = "forge",
            Title = "Forge",
            Description = "老牌加载器，模组生态最全"
        });
        _options.Add(new LoaderOption
        {
            Key = "neoforge",
            Title = "NeoForge",
            Description = "Forge 的分支，适用于 1.20.1 之后的版本"
        });
        _options.Add(new LoaderOption
        {
            Key = "optifine",
            Title = "OptiFine",
            Description = "优化与光影支持"
        });
        _options.Add(new LoaderOption
        {
            Key = "fabric-api",
            Title = "Fabric API",
            Description = "装进模组文件夹，多数 Fabric 模组都依赖它",
            IsFabricApi = true
        });
    }

    public LoaderOption? Selected => _options.FirstOrDefault(o => o.IsNavigated);
    public bool InstallFabricApiSelected => _options.First(o => o.IsFabricApi).IsNavigated;

    public void Load(MinecraftVersionSummary summary)
    {
        _summary = summary;
        txtVersion.Text = summary.Id;
        txtHint.Text = summary.Installed ? "该版本已安装，可继续添加加载器" : "将先安装原版，再安装所选加载器";

        foreach (var option in _options)
        {
            option.SelectedVersion = "";
            option.Expanded = false;
            option.IsNavigated = false;
            option.ShowAllHistory = false;
            option.Error = "";
            option.Latest.Clear();
            option.Recommended.Clear();
            option.History.Clear();
        }

        Render();
        _ = LoadVersionsAsync();
    }

    private async Task LoadVersionsAsync()
    {
        if (_summary == null) return;
        string id = _summary.Id;
        txtStatus.Text = "正在获取加载器版本...";

        var fabric = _options.First(o => o.Key == "fabric");
        var forge = _options.First(o => o.Key == "forge");
        var neo = _options.First(o => o.Key == "neoforge");
        var optifine = _options.First(o => o.Key == "optifine");

        await Task.WhenAll(
            LoadFabricAsync(fabric, id),
            LoadForgeAsync(forge, id),
            LoadNeoForgeAsync(neo, id),
            LoadOptiFineAsync(optifine, id));

        txtStatus.Text = "";
        Render();
    }

    private async Task LoadFabricAsync(LoaderOption option, string id)
    {
        try
        {
            var loaders = await AppServices.Versions.GetFabricLoadersAsync(id, CancellationToken.None);
            var stable = loaders.FirstOrDefault(l => l.Stable) ?? loaders.FirstOrDefault();
            var latest = loaders.FirstOrDefault();
            if (latest != null) option.Latest.Add(new LoaderBuild(latest.Version, latest.Stable ? "稳定" : "测试"));
            if (stable != null && option.Latest.All(b => b.Version != stable.Version))
                option.Recommended.Add(new LoaderBuild(stable.Version, "推荐"));
            option.History.AddRange(loaders
                .Where(l => l.Version != latest?.Version && l.Version != stable?.Version)
                .Select(l => new LoaderBuild(l.Version, l.Stable ? "稳定" : "测试")));
        }
        catch (Exception ex)
        {
            option.Error = $"获取失败：{ex.Message}";
        }
    }

    private async Task LoadForgeAsync(LoaderOption option, string id)
    {
        try
        {
            var builds = await AppServices.Versions.GetForgeBuildsAsync(id, CancellationToken.None);
            if (builds.Count > 0)
            {
                // 这里只需要 Forge 自身的构建号，例如 47.4.29；
                // 安装器会自己拼成 1.20.1-47.4.29，不能再带 forge- 前缀。
                option.Latest.Add(new LoaderBuild(builds[0].Version, "最新"));
                if (builds.Count > 1)
                    option.Recommended.Add(new LoaderBuild(builds[1].Version, "推荐"));
                option.History.AddRange(builds.Skip(2)
                    .Select(b => new LoaderBuild(b.Version, "")));
            }
        }
        catch (Exception ex)
        {
            option.Error = $"获取失败：{ex.Message}";
        }
    }

    private async Task LoadNeoForgeAsync(LoaderOption option, string id)
    {
        try
        {
            var builds = await AppServices.Versions.GetNeoForgeBuildsAsync(id, CancellationToken.None);
            if (builds.Count > 0)
            {
                option.Latest.Add(new LoaderBuild(builds[0].Version, "最新"));
                if (builds.Count > 1)
                    option.Recommended.Add(new LoaderBuild(builds[1].Version, "推荐"));
                option.History.AddRange(builds.Skip(2).Select(b => new LoaderBuild(b.Version, "")));
            }
        }
        catch (Exception ex)
        {
            option.Error = $"获取失败：{ex.Message}";
        }
    }

    private async Task LoadOptiFineAsync(LoaderOption option, string id)
    {
        try
        {
            var builds = await AppServices.Versions.GetOptiFineBuildsAsync(id, CancellationToken.None);
            var body = builds.OrderByDescending(b => Version.TryParse(b.Patch, out var p) ? p : new Version(0, 0))
                .ToList();
            for (int i = 0; i < body.Count; i++)
            {
                var build = body[i];
                string document = body.Count == 1 ? "唯一" : i == 0 ? "最新" : i == 1 ? "推荐" : "";
                var entry = new LoaderBuild(build.Filename, document);
                if (i == 0) option.Latest.Add(entry);
                else if (i == 1) option.Recommended.Add(entry);
                else option.History.Add(entry);
            }
        }
        catch (Exception ex)
        {
            option.Error = $"获取失败：{ex.Message}";
        }
    }

    #region 界面

    private void Render()
    {
        cardPanel.Children.Clear();
        var before = Selected;

        foreach (var option in _options)
            cardPanel.Children.Add(BuildCard(option, before));

        UpdateInstallButton(before);
    }

    private FrameworkElement BuildCard(LoaderOption option, LoaderOption? navigated)
    {
        // 同一个版本只能装一种加载器：选好 Fabric 后 Forge / NeoForge / OptiFine 置灰。
        bool locked = navigated != null && navigated != option && !navigated.IsFabricApi
                      && option.Key is "fabric" or "forge" or "neoforge" or "optifine";

        var card = new Border
        {
            Background = Resource(locked ? "ThemeCardAltBackground" : "ThemeCardBackground"),
            BorderBrush = Resource(option == navigated ? "ThemeAccent" : "ThemeBorder"),
            BorderThickness = new Thickness(option == navigated ? 1.5 : 1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(18, 14, 18, 14),
            Margin = new Thickness(0, 0, 0, 10),
            Opacity = locked ? 0.55 : 1,
            Cursor = locked ? null : System.Windows.Input.Cursors.Hand
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock
        {
            Text = option.Title,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = Resource(locked ? "ThemeSecondaryText" : "ThemePrimaryText")
        });
        if (option.IsNavigated)
        {
            titleRow.Children.Add(new Border
            {
                Background = Resource("ThemeAccentSoft"),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(10, 0, 0, 0),
                Child = new TextBlock
                {
                    Text = "已选择",
                    FontSize = 11,
                    Foreground = Resource("ThemeAccent")
                }
            });
        }
        left.Children.Add(titleRow);
        left.Children.Add(new TextBlock
        {
            Text = option.Error.Length > 0 ? option.Error : option.Description,
            FontSize = 12,
            Margin = new Thickness(0, 4, 12, 0),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Resource(option.Error.Length > 0 ? "ThemeAccent" : "ThemeTertiaryText")
        });

        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        right.Children.Add(new TextBlock
        {
            Text = option.IsFabricApi
                ? (option.IsNavigated ? "将安装" : "不安装")
                : option.SelectionText,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Resource(option.IsNavigated ? "ThemeAccent" : "ThemeSecondaryText")
        });

        if (!option.IsFabricApi)
        {
            right.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 0 0 L 5 5 L 0 10"),
                Stroke = Resource("ThemeTertiaryText"),
                StrokeThickness = 2,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new RotateTransform(option.Expanded ? 90 : 0)
            });
        }

        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        card.Child = grid;

        var body = new StackPanel { Margin = new Thickness(0, 2, 0, 0) };

        card.MouseLeftButtonUp += (_, _) =>
        {
            if (locked) return;
            OnCardClicked(option);
        };

        if (option.Expanded && option.HasAny)
            body.Children.Add(BuildExpanded(option));

        var wrap = new StackPanel();
        wrap.Children.Add(card);
        wrap.Children.Add(body);
        return wrap;
    }

    private FrameworkElement BuildExpanded(LoaderOption option)
    {
        var grid = new Grid { Margin = new Thickness(14, 0, 14, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var groupTitle = new StackPanel { Margin = new Thickness(0, 2, 16, 0) };
        groupTitle.Children.Add(Label("最新版本"));
        groupTitle.Children.Add(Label("推荐版本"));
        groupTitle.Children.Add(Label("历史版本"));
        Grid.SetColumn(groupTitle, 0);
        grid.Children.Add(groupTitle);

        var column = new StackPanel();

        void AddGroup(string title, List<LoaderBuild> builds, bool history)
        {
            var groupStack = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            if (builds.Count == 0)
            {
                groupStack.Children.Add(new TextBlock
                {
                    Text = "无",
                    FontSize = 12,
                    Foreground = Resource("ThemeTertiaryText"),
                    Margin = new Thickness(0, 6, 0, 0)
                });
            }
            else
            {
                var wraps = new WrapPanel();
                int shown = history && !option.ShowAllHistory ? Math.Min(8, builds.Count) : builds.Count;
                for (int i = 0; i < shown; i++)
                {
                    var build = builds[i];
                    bool active = string.Equals(option.SelectedVersion, build.Version, StringComparison.OrdinalIgnoreCase);
                    var button = new Button
                    {
                        Content = build.Label,
                        Style = (Style)FindResource("VersionTag"),
                        Margin = new Thickness(0, 6, 8, 0),
                        ToolTip = title
                    };
                    if (active)
                    {
                        button.SetResourceReference(BackgroundProperty, "ThemeAccent");
                        button.Foreground = Brushes.White;
                    }
                    button.Click += (_, _) =>
                    {
                        option.SelectedVersion = build.Version;
                        Render();
                    };
                    wraps.Children.Add(button);
                }

                if (history && builds.Count > 8)
                {
                    var more = new Button
                    {
                        Content = option.ShowAllHistory ? "收起" : $"展开全部 {builds.Count} 个",
                        Style = (Style)FindResource("LinkButton"),
                        FontSize = 12,
                        Margin = new Thickness(0, 4, 0, 0)
                    };
                    more.Click += (_, _) =>
                    {
                        option.ShowAllHistory = !option.ShowAllHistory;
                        Render();
                    };
                    wraps.Children.Add(more);
                }
                groupStack.Children.Add(wraps);
            }
            column.Children.Add(groupStack);
        }

        AddGroup("最新版本", option.Latest, false);
        AddGroup("推荐版本", option.Recommended, false);
        AddGroup("历史版本", option.History, true);

        Grid.SetColumn(column, 1);
        grid.Children.Add(column);
        return grid;
    }

    private static TextBlock Label(string text) => new()
    {
        Text = text,
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        Foreground = Resource("ThemeTertiaryText"),
        Height = 30
    };

    private static Brush Resource(string key)
        => (Brush)Application.Current.FindResource(key);

    private void OnCardClicked(LoaderOption option)
    {
        if (option.IsFabricApi)
        {
            option.IsNavigated = !option.IsNavigated;
            Render();
            return;
        }

        if (option.IsNavigated)
        {
            option.Expanded = !option.Expanded;
            Render();
            return;
        }

        foreach (var other in _options)
        {
            if (other == option) continue;
            other.IsNavigated = false;
            other.Expanded = false;
        }

        option.IsNavigated = true;
        option.Expanded = true;
        Render();
    }

    private void UpdateInstallButton(LoaderOption? selected)
    {
        if (selected == null || selected.Key == "vanilla")
        {
            btnInstall.Content = "开始安装";
            btnInstall.IsEnabled = _summary != null;
            return;
        }

        if (selected.IsFabricApi)
        {
            btnInstall.Content = "开始安装";
            btnInstall.IsEnabled = _summary != null;
            return;
        }

        btnInstall.Content = string.IsNullOrWhiteSpace(selected.SelectedVersion)
            ? $"开始安装 {selected.Title}"
            : $"开始安装 {selected.Title} {selected.SelectedVersion}";
        btnInstall.IsEnabled = _summary != null;
    }

    private void BtnBack_Click(object sender, RoutedEventArgs e) => RequestBack?.Invoke(this, EventArgs.Empty);

    public event EventHandler? RequestBack;

    #endregion

    #region 安装

    private void BtnInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_summary == null) return;
        var option = Selected;
        string loader = option?.Key ?? "vanilla";
        string version = option?.SelectedVersion ?? "";

        switch (loader)
        {
            case "fabric":
                LoaderInstaller.Start(_summary, "Fabric", "fabric", version);
                break;
            case "forge":
                LoaderInstaller.Start(_summary, "Forge", "forge", version);
                break;
            case "neoforge":
                LoaderInstaller.Start(_summary, "NeoForge", "neoforge", version);
                break;
            case "optifine":
                LoaderInstaller.Start(_summary, "OptiFine", "optifine", version);
                break;
            case "fabric-api":
                LoaderInstaller.Start(_summary, "Fabric", "fabric", "", true);
                break;
            default:
                VanillaDownloadView.InstallVanilla(_summary);
                break;
        }

        txtStatus.Text = "已加入任务管理";
        Notifications.Info("已加入安装任务");
        RequestBack?.Invoke(this, EventArgs.Empty);
    }

    #endregion
}
