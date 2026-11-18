using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using wpfhw.Controls;
using wpfhw.Services;

namespace wpfhw.Views;

public partial class DownloadView : UserControl, INavPage
{
    private bool _subReady;
    private int _subAnimToken;
    private Button _subButton = null!;
    private bool _inLoader;
    private string _currentTab = "vanilla";

    public DownloadView()
    {
        InitializeComponent();
        _subButton = subVanilla;
        viewVanilla.VersionSelected += (_, summary) => OpenLoader(summary);
        viewLoader.RequestBack += (_, _) => ExitLoader();
    }

    /// <summary>从其它页面跳到下载页的某个分类。</summary>
    public void NavigateTo(string tag)
    {
        var button = subNavPanel.Children.OfType<Button>()
            .FirstOrDefault(b => (b.Tag as string) == tag) ?? subVanilla;
        ApplySub(button);
    }

    public void OnNavigatedTo()
    {
        if (!_subReady)
        {
            NavMotion.Select(subNavPanel.Children, subVanilla, NavAxis.Vertical,
                subNavPanel, subIndicator, false);
            _subReady = true;
        }

        viewVanilla.OnActivated();
        viewModrinth.OnActivated();
    }

    private void SubNav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        ApplySub(btn);
    }

    private void ApplySub(Button btn)
    {
        string tag = btn.Tag as string ?? "vanilla";

        if (_inLoader)
        {
            // 从加载器页面返回主列表时，恢复侧边栏。
            _inLoader = false;
            ShowNav(true);
        }

        NavMotion.Select(subNavPanel.Children, btn, NavAxis.Vertical,
            subNavPanel, subIndicator, _subReady);
        _subReady = true;

        FrameworkElement target = tag == "vanilla" ? viewVanilla : viewModrinth;
        if (tag == "vanilla")
            viewVanilla.OnActivated();
        else
            viewModrinth.SetProjectType(tag);

        _ = Switch(target, 1);
    }

    /// <summary>点版本号进入加载器页面：侧边栏收起，给加载器卡片更多空间。</summary>
    private void OpenLoader(MinecraftVersionSummary summary)
    {
        _inLoader = true;
        viewLoader.Load(summary);
        ShowNav(false);
        _ = Switch(viewLoader, 1);
    }

    /// <summary>加载器页面点“返回”后回到原版列表。</summary>
    public void ExitLoader()
    {
        _inLoader = false;
        ShowNav(true);
        NavMotion.Select(subNavPanel.Children, subVanilla, NavAxis.Vertical,
            subNavPanel, subIndicator, _subReady);
        _ = Switch(viewVanilla, -1);
    }

    private void ShowNav(bool show)
    {
        navHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show)
            Dispatcher.BeginInvoke(() => NavMotion.MovePill(subIndicator, _subButton, subNavPanel,
                NavAxis.Vertical, false), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private FrameworkElement[] Views => new FrameworkElement[] { viewVanilla, viewModrinth, viewLoader };

    private async Task Switch(FrameworkElement target, int direction)
    {
        foreach (var view in Views)
            view.BeginAnimation(OpacityProperty, null);
        foreach (var view in Views)
            view.Visibility = view == target ? Visibility.Visible : Visibility.Collapsed;

        int token = ++_subAnimToken;
        var olds = Views.Where(v => v.Visibility == Visibility.Visible && v != target).ToList();
        var duration = TimeSpan.FromMilliseconds(300);
        var ease = NavMotion.Ease;

        target.Visibility = Visibility.Visible;
        target.Opacity = 0;
        var enter = NavMotion.Slide(target);
        enter.Y = 24 * direction;

        foreach (var old in olds)
        {
            old.CacheMode = new BitmapCache();
            old.BeginAnimation(OpacityProperty,
                new DoubleAnimation(1, 0, duration) { EasingFunction = ease });
            NavMotion.Slide(old).BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(0, -16 * direction, duration) { EasingFunction = ease });
        }

        target.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        enter.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(24 * direction, 0, duration) { EasingFunction = ease });

        await Task.Delay(320);
        if (token != _subAnimToken) return;

        foreach (var view in Views)
        {
            view.BeginAnimation(OpacityProperty, null);
            view.CacheMode = null;
            var slide = NavMotion.Slide(view);
            slide.BeginAnimation(TranslateTransform.YProperty, null);
            slide.Y = 0;
            view.Opacity = 1;
            view.Visibility = view == target ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
