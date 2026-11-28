using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using wpfhw.Services;

namespace wpfhw.Views;

public class ModTranslation
{
    public string ChineseTitle { get; set; } = string.Empty;
    public string ChineseDesc { get; set; } = string.Empty;
    public string? MatchEnglishName { get; set; }
}

public partial class ModrinthDownloadView : UserControl
{
    private static readonly JsonSerializerOptions SharedJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip
    };

    private static readonly HashSet<string> LoaderTypes = new() { "mod", "modpack" };
    private static readonly HashSet<string> ProjectTypes = new()
        { "mod", "resourcepack", "shader", "modpack" };

    private readonly HttpClient _httpClient = AppServices.Http;
    private readonly AppSettings _settings = AppServices.Settings;
    private readonly Dictionary<string, ModTranslation> _translations = new();
    private readonly Dictionary<string, ModTranslation> _pendingByEnglish =
        new(StringComparer.OrdinalIgnoreCase);

    private ModSearchHit? _selectedMod;
    private List<ModVersion> _currentVersions = new();
    private string _currentGameVer = "";
    private string _currentLoader = "";
    private string _currentProjectType = "mod";
    private string _downloadProjectType = "mod";
    private string _pendingDownloadProjectType = "mod";
    private ModFile? _pendingDownloadFile;
    private VersionDisplayItem? _pendingVersion;
    private bool _savePathChosen;
    private CancellationTokenSource? _searchCts;
    private int _currentOffset;
    private const int PageSize = 30;
    private string _lastKeyword = "";
    private int _totalHits;
    private string _downloadPath = DownloadIO.ResolveRoot(AppServices.Settings);
    private int _panelAnimToken;
    private int _searchToken;

    private enum MainPanel { Search, VersionDetail, DownloadConfirm, Downloading }
    private MainPanel _activePanel = MainPanel.Search;

    public ModrinthDownloadView()
    {
        InitializeComponent();
        UpdateSearchPlaceholder();
    }

    public void OnActivated()
    {
        _downloadPath = DownloadIO.ResolveRoot(_settings);
    }

    public void SetProjectType(string projectType)
    {
        if (!ProjectTypes.Contains(projectType)) projectType = "mod";
        _currentProjectType = projectType;
        _currentGameVer = "";
        _currentLoader = "";
        _downloadPath = DownloadIO.ResolveRoot(_settings);

        UpdateLoaderVisibility();
        UpdateSearchPlaceholder();

        txtSearchKey.Text = "";
        cbbGameVersion.SelectedIndex = 0;
        cbbLoader.SelectedIndex = 0;
        lstModResult.Items.Clear();
        _totalHits = 0;

        TriggerSearch();
    }

    private bool HasLoaders() => LoaderTypes.Contains(_currentProjectType);

    private void UpdateLoaderVisibility()
    {
        if (HasLoaders())
        {
            cbbLoader.Visibility = Visibility.Visible;
        }
        else
        {
            cbbLoader.Visibility = Visibility.Collapsed;
            cbbLoader.SelectedIndex = 0;
        }
    }

    private void UpdateSearchPlaceholder()
    {
        string typeName = _currentProjectType switch
        {
            "resourcepack" => "资源包",
            "shader" => "光影",
            "modpack" => "整合包",
            _ => "模组"
        };
        txtSearchKey.Tag = $"搜索{typeName}(支持中文)...";
    }

    private FrameworkElement[] ContentPanels =>
        new FrameworkElement[] { panelSearch, panelVersionDetail, panelDownloadConfirm, panelDownloading };

    private MainPanel PanelOf(FrameworkElement panel)
    {
        if (panel == panelVersionDetail) return MainPanel.VersionDetail;
        if (panel == panelDownloadConfirm) return MainPanel.DownloadConfirm;
        if (panel == panelDownloading) return MainPanel.Downloading;
        return MainPanel.Search;
    }

    private async void SwitchPanel(FrameworkElement target, bool forward)
    {
        var visible = ContentPanels.Where(p => p.Visibility == Visibility.Visible).ToList();
        if (visible.Count == 1 && visible[0] == target) return;
        _activePanel = PanelOf(target);

        int token = ++_panelAnimToken;
        var duration = TimeSpan.FromMilliseconds(360);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        double enterX = forward ? 40 : -40;
        double leaveX = forward ? -28 : 28;

        target.Visibility = Visibility.Visible;
        target.Opacity = 0;
        if (target.RenderTransform is TranslateTransform enter)
            enter.X = enterX;

        foreach (var panel in visible.Where(p => p != target))
        {
            panel.CacheMode = new BitmapCache();
            panel.BeginAnimation(OpacityProperty,
                new DoubleAnimation(1, 0, duration) { EasingFunction = ease });
            if (panel.RenderTransform is TranslateTransform leave)
                leave.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(0, leaveX, duration) { EasingFunction = ease });
        }

        target.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        if (target.RenderTransform is TranslateTransform incoming)
            incoming.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(enterX, 0, duration) { EasingFunction = ease });

        if (target is Panel targetPanel)
            AnimatePanelChildren(targetPanel);

        await Task.Delay(duration + TimeSpan.FromMilliseconds(40));
        if (token != _panelAnimToken) return;

        foreach (var panel in ContentPanels)
        {
            panel.BeginAnimation(OpacityProperty, null);
            panel.CacheMode = null;
            if (panel.RenderTransform is TranslateTransform t)
            {
                t.BeginAnimation(TranslateTransform.XProperty, null);
                t.X = 0;
            }

            panel.Opacity = 1;
            panel.Visibility = panel == target ? Visibility.Visible : Visibility.Collapsed;
        }

        if (target is Panel targetPanel2)
            ResetPanelChildren(targetPanel2);
    }

    private static void AnimatePanelChildren(Panel panel)
    {
        const double delayStepMs = 45;
        int index = 0;
        foreach (var child in panel.Children)
        {
            if (child is not FrameworkElement el) continue;

            el.BeginAnimation(OpacityProperty, null);
            el.Opacity = 0;

            TranslateTransform? slide = el.RenderTransform as TranslateTransform;
            if (slide == null && el.RenderTransform == null)
            {
                slide = new TranslateTransform(0, 16);
                el.RenderTransform = slide;
            }

            if (slide != null)
            {
                slide.BeginAnimation(TranslateTransform.YProperty, null);
                slide.Y = 16;
                slide.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(320))
                    {
                        BeginTime = TimeSpan.FromMilliseconds(index * delayStepMs),
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    });
            }

            el.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300))
                {
                    BeginTime = TimeSpan.FromMilliseconds(index * delayStepMs),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            index++;
        }
    }

    private static void ResetPanelChildren(Panel panel)
    {
        foreach (var child in panel.Children)
        {
            if (child is not FrameworkElement el) continue;
            el.BeginAnimation(OpacityProperty, null);
            el.Opacity = 1;
            if (el.RenderTransform is TranslateTransform slide)
            {
                slide.BeginAnimation(TranslateTransform.YProperty, null);
                slide.Y = 0;
            }
        }
    }

    #region 搜索

    private void BtnSearch_Click(object sender, RoutedEventArgs e) => TriggerSearch();

    private void TriggerSearch()
    {
        _currentOffset = 0;
        _lastKeyword = txtSearchKey.Text.Trim();
        DoSearch();
    }

    private void ShowSearching()
    {
        overlaySearching.Visibility = Visibility.Visible;
        overlaySearching.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        searchingCardScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0.92, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
        searchingCardScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0.92, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
        ((Storyboard)FindResource("SpinnerSpin")).Begin(this, true);
    }

    private void HideSearching()
    {
        ((Storyboard)FindResource("SpinnerSpin")).Stop(this);
        overlaySearching.BeginAnimation(OpacityProperty, null);
        overlaySearching.Opacity = 1;
        searchingCardScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        searchingCardScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        searchingCardScale.ScaleX = 1;
        searchingCardScale.ScaleY = 1;
        overlaySearching.Visibility = Visibility.Collapsed;
    }

    private void TxtSearchKey_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            BtnSearch_Click(sender, new RoutedEventArgs());
    }

    private async void DoSearch()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;

        _pendingByEnglish.Clear();
        lstModResult.Items.Clear();

        string keyword = _lastKeyword;
        bool isChinese = ContainsChinese(keyword);

        int token = ++_searchToken;
        ShowSearching();
        try
        {
            if (isChinese)
            {
                txtStatusMsg.Text = "正在通过MC百科匹配英文名...";
                statusDot.Visibility = Visibility.Visible;
                try
                {
                    var mcHits = await SearchMCModEnNames(keyword, ct);
                    if (mcHits.Count == 0)
                    {
                        txtStatusMsg.Text = "MC百科未匹配到结果，将直接用关键词尝试 Modrinth 搜索";
                        await DoModrinthSearch(keyword, ct);
                    }
                    else
                    {
                        foreach (var h in mcHits)
                        {
                            if (string.IsNullOrWhiteSpace(h.EnglishName)) continue;
                            var key = NormalizeEnglishName(h.EnglishName);
                            if (string.IsNullOrWhiteSpace(key)) continue;
                            _pendingByEnglish[key] = new ModTranslation
                            {
                                ChineseTitle = h.Title,
                                ChineseDesc = h.Description,
                                MatchEnglishName = h.EnglishName
                            };
                        }

                        await SearchModrinthByEnglishNames(mcHits, ct);
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    txtStatusMsg.Text = $"MC百科匹配失败：{ex.Message}，尝试直接搜 Modrinth";
                    try { await DoModrinthSearch(keyword, ct); } catch { }
                }
                finally
                {
                    statusDot.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                await DoModrinthSearch(keyword, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // 用户连续搜索会取消上一次请求；HttpClient 自身的 30 秒超时也以 OTCE 形式出现。
            // 这里必须吞掉：async void 里逸出的异常会直接终止进程（VS 显示“未处理的用户异常”）。
            if (token == _searchToken)
                txtStatusMsg.Text = "搜索已取消或超时，请重试";
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Search failed: {ex}");
            if (token == _searchToken)
                txtStatusMsg.Text = $"搜索出错：{ex.Message}";
        }
        finally
        {
            if (token == _searchToken)
                HideSearching();
        }

        if (token == _searchToken)
            AnimateSearchContent();
    }

    private async Task<List<MCModSearchHit>> SearchMCModEnNames(string keyword, CancellationToken ct)
    {
        string queryEnc = Uri.EscapeDataString(keyword);
        string url = $"https://search.mcmod.cn/s?key={queryEnc}&filter=0&page=1";

        using var resp = await _httpClient.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        string html = await resp.Content.ReadAsStringAsync(ct);

        var all = ParseMCModSearchHtml(html);
        return all.Where(h => !string.IsNullOrWhiteSpace(h.EnglishName)).Take(8).ToList();
    }

    private async Task SearchModrinthByEnglishNames(List<MCModSearchHit> mcHits, CancellationToken ct)
    {
        _translations.Clear();
        _totalHits = 0;
        var seenIds = new HashSet<string>();

        statusDot.Visibility = Visibility.Visible;
        int hitIndex = 0;
        txtStatusMsg.Text = $"匹配到 {mcHits.Count} 个中文候选，正在 Modrinth 对齐...";

        foreach (var mc in mcHits)
        {
            ct.ThrowIfCancellationRequested();
            hitIndex++;

            string query = mc.EnglishName ?? mc.Title;
            if (string.IsNullOrWhiteSpace(query)) continue;

            try
            {
                var facetGroups = new List<string> { $"[\"project_type:{_currentProjectType}\"]" };
                if (!string.IsNullOrWhiteSpace(_currentGameVer))
                    facetGroups.Add($"[\"versions:{_currentGameVer}\"]");
                if (!string.IsNullOrWhiteSpace(_currentLoader) && HasLoaders())
                    facetGroups.Add($"[\"categories:{_currentLoader}\"]");
                string rawFacet = "[" + string.Join(",", facetGroups) + "]";
                string facetEnc = Uri.EscapeDataString(rawFacet);
                string queryEnc = Uri.EscapeDataString(query);

                string searchUrl = $"https://api.modrinth.com/v2/search?query={queryEnc}&facets={facetEnc}&limit=3&offset=0";
                string json = await _httpClient.GetStringAsync(searchUrl, ct);
                var sr = JsonSerializer.Deserialize<ModSearchResponse>(json, SharedJsonOptions);

                if (sr?.Hits != null && sr.Hits.Any())
                {
                    var hit = sr.Hits[0];
                    if (seenIds.Add(hit.ProjectId))
                    {
                        _translations[hit.ProjectId.ToLowerInvariant()] = new ModTranslation
                        {
                            ChineseTitle = mc.Title,
                            ChineseDesc = mc.Description,
                            MatchEnglishName = mc.EnglishName
                        };

                        lstModResult.Items.Add(WithCachedIcon(ApplyTranslation(hit)));
                        _totalHits++;
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
            }
        }

        if (_totalHits == 0)
            txtStatusMsg.Text = "MC百科匹配到候选，但 Modrinth 未对齐到对应项目。请尝试用英文关键词搜索。";
        else
            txtStatusMsg.Text = $"共找到 {_totalHits} 个中文结果（MC百科中译已应用，可直接下载 Modrinth 版本）";

        statusDot.Visibility = Visibility.Collapsed;
    }

    private async Task DoModrinthSearch(string keyword, CancellationToken ct)
    {
        string gameVer = GetComboBoxValue(cbbGameVersion, "全部版本");
        string loader = GetComboBoxValue(cbbLoader, "全部");
        _currentGameVer = gameVer;
        _currentLoader = loader;

        try
        {
            statusDot.Visibility = Visibility.Visible;
            txtStatusMsg.Text = "正在搜索 Modrinth...";
            lstModResult.Items.Clear();

            var facetGroups = new List<string> { $"[\"project_type:{_currentProjectType}\"]" };
            if (!string.IsNullOrWhiteSpace(gameVer))
                facetGroups.Add($"[\"versions:{gameVer}\"]");
            if (!string.IsNullOrWhiteSpace(loader) && HasLoaders())
                facetGroups.Add($"[\"categories:{loader}\"]");

            string rawFacet = "[" + string.Join(",", facetGroups) + "]";
            string facetEnc = Uri.EscapeDataString(rawFacet);
            string queryEnc = Uri.EscapeDataString(keyword);
            string sortParam = string.IsNullOrWhiteSpace(keyword) ? "&index=downloads" : "";
            string requestUrl = $"https://api.modrinth.com/v2/search?query={queryEnc}" +
                                $"&facets={facetEnc}&limit={PageSize}&offset={_currentOffset}{sortParam}";

            string jsonText = await _httpClient.GetStringAsync(requestUrl, ct);
            var searchResult = JsonSerializer.Deserialize<ModSearchResponse>(jsonText, SharedJsonOptions);
            _totalHits = searchResult?.TotalHits ?? 0;

            if (searchResult?.Hits != null && searchResult.Hits.Any())
            {
                foreach (var m in searchResult.Hits)
                {
                    TryMatchPendingByEnglish(m);
                    lstModResult.Items.Add(WithCachedIcon(ApplyTranslation(m)));
                }
                txtStatusMsg.Text = $"找到 {_totalHits} 个结果，第 {_currentOffset / PageSize + 1} 页";
            }
            else
            {
                txtStatusMsg.Text = "未查询到相关结果";
            }
        }
        catch (OperationCanceledException) { }
        catch (HttpRequestException httpErr)
        {
            AppStorage.Log($"Modrinth search failed: {httpErr.StatusCode} {httpErr.Message}");
            txtStatusMsg.Text = $"网络错误：{httpErr.StatusCode}";
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Modrinth search failed: {ex}");
            txtStatusMsg.Text = $"搜索异常：{ex.Message}";
        }
        finally
        {
            statusDot.Visibility = Visibility.Collapsed;
        }
    }

    private void TryMatchPendingByEnglish(ModSearchHit mod)
    {
        if (_pendingByEnglish.Count == 0) return;
        string normalized = NormalizeEnglishName(mod.Title);
        if (_pendingByEnglish.TryGetValue(normalized, out var tr))
        {
            _translations.TryAdd(mod.ProjectId.ToLowerInvariant(), tr);
            return;
        }
        if (!string.IsNullOrWhiteSpace(mod.Slug)
            && _pendingByEnglish.TryGetValue(NormalizeEnglishName(mod.Slug), out var tr2))
        {
            _translations.TryAdd(mod.ProjectId.ToLowerInvariant(), tr2);
        }
    }

    private ModSearchHit ApplyTranslation(ModSearchHit src)
    {
        if (_translations.TryGetValue(src.ProjectId.ToLowerInvariant(), out var tr)
            && !string.IsNullOrWhiteSpace(tr.ChineseTitle))
        {
            return new ModSearchHit
            {
                ProjectId = src.ProjectId,
                ProjectType = src.ProjectType,
                Slug = src.Slug,
                Title = tr.ChineseTitle,
                Description = string.IsNullOrWhiteSpace(tr.ChineseDesc) ? src.Description : tr.ChineseDesc,
                IconUrl = src.IconUrl,
                Downloads = src.Downloads,
                Followers = src.Followers,
                Author = src.Author,
                LatestVersion = src.LatestVersion,
                License = src.License,
                Categories = src.Categories,
                DisplayCategories = src.DisplayCategories,
                Versions = src.Versions,
                DateCreated = src.DateCreated,
                DateModified = src.DateModified,
                GameVersions = src.GameVersions,
                Loaders = src.Loaders,
                OriginalTitle = src.Title,
                OriginalDescription = src.Description
            };
        }
        return src;
    }

    private static List<MCModSearchHit> ParseMCModSearchHtml(string html)
    {
        var result = new List<MCModSearchHit>();
        var itemMatches = Regex.Matches(html,
            @"<div class=""result-item"">.*?<div class=""head"">.*?<a[^>]*href=""(https://www\.mcmod\.cn/class/\d+\.html)""[^>]*>(.*?)</a>.*?<div class=""body"">(.*?)</div>",
            RegexOptions.Singleline);

        foreach (Match m in itemMatches)
        {
            string url = m.Groups[1].Value;
            string rawTitle = m.Groups[2].Value;
            string desc = m.Groups[3].Value;

            string title = Regex.Replace(rawTitle, "<[^>]+>", "").Trim();
            desc = Regex.Replace(desc, "<[^>]+>", "").Trim();
            desc = Regex.Replace(desc, @"\s+", " ");
            if (desc.Length > 200) desc = desc[..200] + "...";

            result.Add(new MCModSearchHit
            {
                Url = url,
                McModId = MCModSearchHit.ExtractIdFromUrl(url),
                RawTitle = title,
                Title = title,
                EnglishName = MCModSearchHit.ExtractEnglishName(title),
                Description = desc
            });
        }
        return result;
    }

    private static bool ContainsChinese(string s)
        => !string.IsNullOrWhiteSpace(s) && Regex.IsMatch(s, @"[一-龥]");

    private static string NormalizeEnglishName(string name)
        => string.IsNullOrWhiteSpace(name)
            ? ""
            : Regex.Replace(name.ToLowerInvariant(), @"[^a-z0-9]+", "");

    private static string GetComboBoxValue(ComboBox cbb, string defaultValue)
    {
        if (cbb.SelectedItem is ComboBoxItem item && item.Content != null)
        {
            string content = item.Content.ToString()?.Trim() ?? "";
            return content == defaultValue ? "" : content;
        }
        if (cbb.IsEditable && !string.IsNullOrWhiteSpace(cbb.Text))
        {
            string text = cbb.Text.Trim();
            return text == defaultValue ? "" : text;
        }
        return "";
    }

    private string ResolveIconUrl(string url)
    {
        if (!IconCache.IsRemoteUrl(url)) return url;
        string? local = IconCache.TryGetLocalPath(url);
        if (local != null) return new Uri(local).AbsoluteUri;
        _ = CacheIconInBackground(url);
        return url;
    }

    private async Task CacheIconInBackground(string url)
    {
        try
        {
            await IconCache.GetLocalPathAsync(url, _httpClient, CancellationToken.None);
        }
        catch
        {
        }
    }

    private ModSearchHit WithCachedIcon(ModSearchHit hit)
    {
        hit.IconUrl = ResolveIconUrl(hit.IconUrl);
        return hit;
    }

    private void AnimateSearchContent()
    {
        if (lstModResult.RenderTransform is not TranslateTransform tt) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(380);
        lstModResult.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
        tt.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(18, 0, dur) { EasingFunction = ease });
    }

    private void LstModResult_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (lstModResult.SelectedItem is not ModSearchHit modHit) return;
        _selectedMod = modHit;
        ShowVersionDetail(modHit);
    }

    private void BtnPrevPage_Click(object sender, RoutedEventArgs e)
    {
        if (_currentOffset >= PageSize)
        {
            _currentOffset -= PageSize;
            DoSearch();
        }
    }

    private void BtnNextPage_Click(object sender, RoutedEventArgs e)
    {
        if (_currentOffset + PageSize < _totalHits)
        {
            _currentOffset += PageSize;
            DoSearch();
        }
    }

    #endregion

    #region 版本详情

    private async void ShowVersionDetail(ModSearchHit modHit)
    {
        _downloadProjectType = ProjectTypes.Contains(modHit.ProjectType)
            ? modHit.ProjectType
            : (ProjectTypes.Contains(_currentProjectType) ? _currentProjectType : "mod");
        SwitchPanel(panelVersionDetail, true);

        panelVersionDetail.DataContext = new { SelectedMod = modHit };
        btnOpenExternal.Content = "访问 Modrinth";

        try
        {
            string url = $"https://api.modrinth.com/v2/project/{modHit.ProjectId}/version";
            string json = await _httpClient.GetStringAsync(url);
            _currentVersions = JsonSerializer.Deserialize<List<ModVersion>>(json, SharedJsonOptions) ?? new();
            BuildVersionTags();
            FilterVersionsByTag(_currentGameVer);
        }
        catch (Exception ex)
        {
            txtStatusMsg.Text = $"加载失败：{ex.Message}";
        }
    }

    private void BuildVersionTags()
    {
        panelVersionTags.Children.Clear();
        var allGameVersions = _currentVersions
            .SelectMany(v => v.GameVersions)
            .Distinct()
            .OrderByDescending(v => v)
            .ToList();

        var btnAll = CreateTagButton("全部", string.IsNullOrWhiteSpace(_currentGameVer));
        btnAll.Click += (_, _) => FilterVersionsByTag("全部");
        panelVersionTags.Children.Add(btnAll);

        foreach (var ver in allGameVersions)
        {
            var btn = CreateTagButton(ver, ver == _currentGameVer);
            string captured = ver;
            btn.Click += (_, _) => FilterVersionsByTag(captured);
            panelVersionTags.Children.Add(btn);
        }
    }

    private Button CreateTagButton(string text, bool isActive)
    {
        var btn = new Button
        {
            Content = text,
            Width = 70,
            Height = 32,
            Margin = new Thickness(0, 0, 8, 0),
            BorderThickness = new Thickness(0),
            FontSize = 12,
            Style = (Style)FindResource("VersionTag")
        };

        if (isActive)
        {
            btn.SetResourceReference(Control.BackgroundProperty, "ThemeAccent");
            btn.Foreground = Brushes.White;
            btn.FontWeight = FontWeights.SemiBold;
        }
        return btn;
    }

    private void FilterVersionsByTag(string gameVerTag)
    {
        var filtered = string.IsNullOrWhiteSpace(gameVerTag) || gameVerTag == "全部"
            ? _currentVersions
            : _currentVersions.Where(v => v.GameVersions.Contains(gameVerTag)).ToList();

        itemsVersionGroups.ItemsSource = filtered.Select(v => new VersionDisplayItem(v)).ToList();
    }

    private void BtnBack_Click(object sender, RoutedEventArgs e)
    {
        SwitchPanel(panelSearch, false);
        _currentVersions.Clear();
        itemsVersionGroups.ItemsSource = null;
        lstModResult.SelectedIndex = -1;
    }

    private void BtnOpenModrinth_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedMod == null) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = $"https://modrinth.com/{_downloadProjectType}/{_selectedMod.ProjectId}",
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }

    private void BtnCopyName_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedMod == null) return;
        System.Windows.Clipboard.SetText(_selectedMod.Title);
        txtStatusMsg.Text = "已复制名称";
    }

    #endregion

    #region 下载确认与进度

    private void BtnDownloadVersion_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not VersionDisplayItem item) return;

        var mainFile = item.Version.Files.FirstOrDefault(f => f.IsPrimary)
            ?? item.Version.Files.FirstOrDefault();
        if (mainFile == null)
        {
            txtStatusMsg.Text = "该版本无可下载文件";
            return;
        }

        _pendingVersion = item;
        _pendingDownloadFile = mainFile;
        _pendingDownloadProjectType = _downloadProjectType;

        // 自动找与这个文件版本、加载器都匹配的实例文件夹。
        var match = FindInstanceFolder(_downloadProjectType, item.Version);
        if (match is { } found)
        {
            _downloadPath = found.Folder;
            _savePathChosen = true;
        }
        else if (_downloadProjectType == "modpack")
        {
            _downloadPath = DownloadIO.ResolveSaveDirectory(_settings, _downloadProjectType, out string dir)
                ? dir : DownloadIO.ResolveRoot(_settings);
            _savePathChosen = true;
        }
        else
        {
            // 没有匹配实例或文件夹：必须让用户选一个安装位置。
            _downloadPath = "";
            _savePathChosen = false;
        }

        if (_settings.SkipDownloadConfirm)
        {
            if (!_savePathChosen && !ChooseSaveFolder()) return;
            StartDownload(mainFile, _pendingDownloadProjectType);
            return;
        }

        txtSaveHint.Text = match switch
        {
            { } m => $"将保存到实例「{m.Name}」的 {Path.GetFileName(m.Folder)} 文件夹",
            _ when _downloadProjectType == "modpack" => "将保存到默认下载文件夹",
            _ => "未找到匹配此游戏版本和加载器的实例文件夹，请先选择安装位置"
        };
        txtDownloadPath.Text = string.IsNullOrWhiteSpace(_downloadPath) ? "未选择" : _downloadPath;
        txtDownloadFileName.Text = mainFile.FileName;
        txtDownloadVersionInfo.Text =
            $"版本: {item.Version.VersionNumber} | MC版本: {string.Join(", ", item.Version.GameVersions.Take(3))}";
        btnStartDownload.IsEnabled = _savePathChosen;
        SwitchPanel(panelDownloadConfirm, true);
    }

    /// <summary>
    /// 找与目标版本、加载器都匹配的实例，并确认对应的 mods / resourcepacks /
    /// datapacks / shaderpacks 文件夹存在。
    /// </summary>
    private (string Folder, string Name)? FindInstanceFolder(string projectType, ModVersion version)
    {
        if (projectType is not ("mod" or "resourcepack" or "shader" or "datapack"))
            return null;

        var candidates = AppServices.Instances.Items
            .Where(i => GameVersionMatches(i, version))
            .Where(i => projectType != "mod" || LoaderMatches(i, version))
            .OrderByDescending(i => i == AppServices.Instances.Selected)
            .ThenByDescending(i => i.LastPlayed);

        foreach (var instance in candidates)
        {
            string? folder = InstanceFolders.FolderFor(
                projectType, AppServices.Instances.GetGameDir(instance));
            if (folder != null && Directory.Exists(folder))
                return (folder, instance.Name);
        }

        return null;
    }

    private static bool GameVersionMatches(GameInstance instance, ModVersion version)
    {
        if (string.IsNullOrWhiteSpace(instance.GameVersion) || version.GameVersions.Count == 0)
            return false;

        return version.GameVersions.Any(v =>
            string.Equals(v, instance.GameVersion, StringComparison.OrdinalIgnoreCase) ||
            instance.GameVersion.StartsWith(v + ".", StringComparison.OrdinalIgnoreCase));
    }

    private static bool LoaderMatches(GameInstance instance, ModVersion version)
    {
        string loader = instance.Loader.ToLowerInvariant();
        if (loader is not ("fabric" or "forge" or "neoforge" or "quilt"))
            return false;

        return version.Loaders.Any(l =>
            string.Equals(l, loader, StringComparison.OrdinalIgnoreCase));
    }

    private void BtnBackFromDownload_Click(object sender, RoutedEventArgs e)
    {
        SwitchPanel(panelVersionDetail, false);
        _pendingDownloadFile = null;
        _pendingVersion = null;
        _pendingDownloadProjectType = "mod";
        _savePathChosen = false;
        _downloadPath = "";
    }

    private void BtnBrowseDownloadPath_Click(object sender, RoutedEventArgs e)
    {
        if (!ChooseSaveFolder()) return;
        txtSaveHint.Text = "已手动指定安装位置（仅本次）";
        btnStartDownload.IsEnabled = true;
    }

    private bool ChooseSaveFolder()
    {
        string start = string.IsNullOrWhiteSpace(_downloadPath)
            ? DownloadIO.ResolveRoot(_settings)
            : _downloadPath;
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择安装位置",
            FolderName = start
        };

        if (dialog.ShowDialog() != true) return false;
        _downloadPath = dialog.FolderName;
        _savePathChosen = true;
        if (txtDownloadPath != null)
            txtDownloadPath.Text = _downloadPath;
        return true;
    }

    private void BtnStartDownload_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingDownloadFile == null) return;
        if (!_savePathChosen && !ChooseSaveFolder()) return;
        StartDownload(_pendingDownloadFile, _pendingDownloadProjectType);
    }

    private void StartDownload(ModFile file, string projectType)
    {
        string saveDir = _downloadPath;
        if (string.IsNullOrWhiteSpace(saveDir) || !DownloadIO.TryCreateDirectory(saveDir))
        {
            txtStatusMsg.Text = "无法创建下载目录，请重新选择安装位置";
            return;
        }

        string fileName = DownloadIO.SanitizeFileName(file.FileName);
        var request = new DownloadRequest(
            file.Url,
            fileName,
            saveDir,
            _settings.OverwriteExistingFiles,
            _settings.OpenFolderAfterDownload,
            TypeLabel(projectType),
            file.Size,
            file.Sha1);

        _pendingDownloadFile = null;
        _pendingVersion = null;
        _pendingDownloadProjectType = "mod";
        _savePathChosen = false;
        SwitchPanel(panelVersionDetail, false);
        txtStatusMsg.Text = $"已加入任务管理：{fileName}";
        Notifications.Info($"已加入下载任务：{fileName}");
        AppServices.Downloads.EnqueueDownload(request);
    }

    private static string TypeLabel(string projectType) => projectType switch
    {
        "resourcepack" => "资源包",
        "shader" => "光影",
        "modpack" => "整合包",
        _ => "模组"
    };

    #endregion
}

public class VersionDisplayItem
{
    public ModVersion Version { get; }
    public string VersionNumber => Version.VersionNumber;
    public string LoadersDisplay => string.Join(", ", Version.Loaders);
    public string GameVersionsDisplay => string.Join(", ", Version.GameVersions);
    public string VersionInfo => $"支持MC: {GameVersionsDisplay} | Loaders: {LoadersDisplay}";
    public bool IsPreview => Version.VersionNumber.Contains("beta", StringComparison.OrdinalIgnoreCase)
        || Version.VersionNumber.Contains("alpha", StringComparison.OrdinalIgnoreCase)
        || Version.VersionNumber.Contains("rc", StringComparison.OrdinalIgnoreCase);
    public bool IsRelease => !IsPreview;

    public VersionDisplayItem(ModVersion version) => Version = version;
}
