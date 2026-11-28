using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using wpfhw.Controls;
using wpfhw.Services;
using wpfhw.Views;

namespace wpfhw;

public partial class MainWindow : Window
{
    private AppSettings _settings = null!;
    private FrameworkElement[] _pages = null!;
    private int _pageIndex;
    private int _pageAnimToken;
    private int _overlayAnimToken;
    private bool _primaryReady;
    private bool _isClosing;
    private DropShadowEffect? _windowShadow;
    private FrameworkElement? _subPage;
    private int _toastToken;

    public MainWindow()
    {
        AppServices.Initialize();
        InitializeComponent();
        Application.Current.MainWindow = this;

        _settings = AppServices.Settings;
        // 子页面写在这里：实例选择、任务管理、实例设置，各自独立，打开时盖在原页面上。
        _pages = new FrameworkElement[] { pageLaunch, pageDownload, pageSettings };
        _subPages = new FrameworkElement[] { pageInstances, pageTasks, pageInstanceSettings };
        _windowShadow = windowChrome.Effect as DropShadowEffect;

        if (_settings.WindowWidth >= 640) Width = _settings.WindowWidth;
        if (_settings.WindowHeight >= 480) Height = _settings.WindowHeight;

        Rect work = SystemParameters.WorkArea;
        Width = Math.Min(Width, Math.Max(720, work.Width - 24));
        Height = Math.Min(Height, Math.Max(520, work.Height - 24));

        ThemeManager.ApplyTheme(_settings.ThemeMode);

        // 任务中心可能早于本窗口创建（当时没有 UI 上下文），这里补绑到本窗口的 Dispatcher。
        AppServices.BindDispatcher(Dispatcher);

        AppServices.OpenInstancePicker = () => ShowSubPage(pageInstances);
        AppServices.OpenTasks = () => ShowSubPage(pageTasks);
        AppServices.OpenInstanceSettings = (instance, editable) => ShowInstanceSettings(instance);
        AppServices.GoDownload = tag => SwitchToDownload(tag);

        Notifications.NoticeRequested += (_, notice) =>
            Dispatcher.BeginInvoke(() => ShowToast(notice));

        pageInstances.BackRequested += (_, _) => CloseSubPage();
        pageTasks.BackRequested += (_, _) => CloseSubPage();
        pageInstanceSettings.BackRequested += (_, _) => CloseSubPage();

        // 拖入整合包后自动打开任务管理。
        AppServices.Tasks.AttentionRequested += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (_subPage == null) ShowSubPage(pageTasks);
        });

        Loaded += (_, _) => AppServices.Tasks.StartClock();

        Closed += (_, _) =>
        {
            SaveSettings();
            AppServices.Running.CloseAll();
            AppServices.Tasks.CancelAll();
            AppServices.Downloads.CancelAll();
        };
    }

    private readonly FrameworkElement[] _subPages;
private void SaveSettings()
    {
        _settings.WindowWidth = Width;
        _settings.WindowHeight = Height;
        _settings.Save();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void BtnMinimize_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        NavMotion.Select(primaryNavPanel.Children, navLaunch, NavAxis.Horizontal,
            primaryNavPanel, primaryIndicator, false);
        _primaryReady = true;

        try
        {
            windowChrome.Effect = null;
            ((Storyboard)FindResource("WindowEnter")).Begin(this, true);
        }
        catch
        {
            windowChrome.Effect = _windowShadow;
            ShowWindowWithoutAnimation();
            (pageLaunch as INavPage)?.OnNavigatedTo();
            return;
        }

        var guard = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(650)
        };
        guard.Tick += (_, _) =>
        {
            guard.Stop();
            windowChrome.Effect = _windowShadow;
            NavMotion.Select(primaryNavPanel.Children, navLaunch, NavAxis.Horizontal,
                primaryNavPanel, primaryIndicator, false);
            if (Opacity < 0.05 && !_isClosing)
                ShowWindowWithoutAnimation();
            if (!_isClosing)
                (pageLaunch as INavPage)?.OnNavigatedTo();
        };
        guard.Start();
    }

    private async void ShowToast(NoticeMessage notice)
    {
        if (string.IsNullOrWhiteSpace(notice.Text)) return;

        int token = ++_toastToken;
        txtToast.Text = notice.Text;
        toastAccent.Background = notice.Kind == NoticeKind.Warning
            ? new SolidColorBrush(Color.FromRgb(0x8B, 0x2E, 0x3F))
            : (Brush)FindResource("ThemeAccent");
        toastHost.Visibility = Visibility.Visible;
        toastHost.BeginAnimation(OpacityProperty, null);
        toastShift.BeginAnimation(TranslateTransform.YProperty, null);
        toastHost.Opacity = 0;
        toastShift.Y = -8;

        var ease = NavMotion.Ease;
        toastHost.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        toastShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(-8, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });

        await Task.Delay(2600);
        if (token != _toastToken) return;

        toastHost.BeginAnimation(OpacityProperty,
            new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(180)));
        await Task.Delay(190);
        if (token != _toastToken) return;

        toastHost.Visibility = Visibility.Collapsed;
        toastHost.Opacity = 0;
    }

    private void ShowWindowWithoutAnimation()
    {
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
        windowScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        windowScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        windowScale.ScaleX = 1;
        windowScale.ScaleY = 1;
    }

    private async void Window_Closing(object sender, CancelEventArgs e)
    {
        if (_isClosing) return;

        // 托盘“退出”已经置位：不再拦截，让窗口真正关闭，Closed 里做清理。
        if (App.IsExitRequested) return;

        e.Cancel = true;
        _isClosing = true;
        SaveSettings();

        // 托盘启用时关闭窗口只隐藏，保留窗口实例与后台任务，进程继续驻留。
        if (App.ShouldHideMainWindowOnClose)
        {
            await HideToTrayAsync();
            _isClosing = false;
            return;
        }

        try
        {
            windowChrome.Effect = null;
            var board = (Storyboard)FindResource("WindowExit");
            var tcs = new TaskCompletionSource();
            EventHandler? handler = null;
            handler = (_, _) =>
            {
                board.Completed -= handler;
                tcs.TrySetResult();
            };
            board.Completed += handler;
            board.Begin(this, true);
            await Task.WhenAny(tcs.Task, Task.Delay(400));
        }
        catch
        {
        }

        Close();
    }

    /// <summary>
    /// 关闭主窗口时隐藏到托盘：播放退出动画后隐藏窗口，但不关闭窗口、不结束进程，
    /// 因此后台下载/任务不会被取消。
    /// </summary>
    private async Task HideToTrayAsync()
    {
        try
        {
            windowChrome.Effect = null;
            var board = (Storyboard)FindResource("WindowExit");
            var tcs = new TaskCompletionSource();
            EventHandler? handler = null;
            handler = (_, _) =>
            {
                board.Completed -= handler;
                tcs.TrySetResult();
            };
            board.Completed += handler;
            board.Begin(this, true);
            await Task.WhenAny(tcs.Task, Task.Delay(400));
        }
        catch
        {
        }

        // 动画期间如果已经点了托盘“退出”，交给关闭流程处理，不要再隐藏。
        if (App.IsExitRequested) return;

        try
        {
            // 退出动画把透明度/缩放压到 0，隐藏前先复位，下次显示才不会透明或缩小。
            ShowWindowWithoutAnimation();
            windowChrome.Effect = _windowShadow;
            Hide();
            AppStorage.Log("window: hidden to tray");
        }
        catch (InvalidOperationException)
        {
            // 窗口已被关闭，忽略。
        }
    }

    /// <summary>
    /// 从托盘恢复主窗口：直接显示已存在的窗口并恢复正常状态，不重建窗口、不重走 Splash/服务初始化。
    /// </summary>
    internal void ShowFromTray()
    {
        if (App.IsExitRequested) return;

        try
        {
            ShowInTaskbar = true;
            WindowState = WindowState.Normal;

            // 先复位退出动画留下的透明度/缩放，避免显示后看不见。
            ShowWindowWithoutAnimation();
            windowChrome.Effect = _windowShadow;

            Show();
            Activate();
            Topmost = true;
            Topmost = false;
            Focus();
            AppStorage.Log("window: restored from tray");
        }
        catch (Exception ex)
        {
            AppStorage.Log($"window: restore from tray failed: {ex}");
        }
    }

    #region 一级页面

    private void PrimaryNav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        int index = (btn.Tag as string) switch
        {
            "download" => 1,
            "settings" => 2,
            _ => 0
        };

        NavMotion.Select(primaryNavPanel.Children, btn, NavAxis.Horizontal,
            primaryNavPanel, primaryIndicator, _primaryReady);
        _primaryReady = true;
        if (_subPage != null) CloseSubPageCore();
        SwitchPage(index);
    }

    private async void SwitchPage(int index)
    {
        if (index == _pageIndex) return;

        int token = ++_pageAnimToken;
        int dir = index > _pageIndex ? 1 : -1;
        _pageIndex = index;

        var target = _pages[index];
        var leaving = _pages
            .Where(p => p.Visibility == Visibility.Visible && p != target)
            .ToList();
        var duration = TimeSpan.FromMilliseconds(320);
        var ease = NavMotion.Ease;

        target.Visibility = Visibility.Visible;
        target.Opacity = 0;
        var enter = NavMotion.Slide(target);
        enter.X = 28 * dir;

        foreach (var old in leaving)
        {
            old.CacheMode = new BitmapCache();
            old.BeginAnimation(OpacityProperty,
                new DoubleAnimation(1, 0, duration) { EasingFunction = ease });
            NavMotion.Slide(old).BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(0, -18 * dir, duration) { EasingFunction = ease });
        }

        target.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        enter.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(28 * dir, 0, duration) { EasingFunction = ease });

        (target as INavPage)?.OnNavigatedTo();

        await Task.Delay(360);
        if (token != _pageAnimToken) return;
        ResetPages(target);
    }

    private void ResetPages(FrameworkElement target)
    {
        foreach (var page in _pages)
        {
            page.BeginAnimation(OpacityProperty, null);
            page.CacheMode = null;
            var slide = NavMotion.Slide(page);
            slide.BeginAnimation(TranslateTransform.XProperty, null);
            slide.X = 0;
            page.Opacity = 1;
            page.Visibility = page == target ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>从其它页面跳到下载页的指定分类。</summary>
    private void SwitchToDownload(string tag)
    {
        if (_subPage != null) CloseSubPageCore();
        NavMotion.Select(primaryNavPanel.Children, navDownload, NavAxis.Horizontal,
            primaryNavPanel, primaryIndicator, _primaryReady);
        _primaryReady = true;
        pageDownload.NavigateTo(tag);
        SwitchPage(1);
    }

    #endregion

    #region 子页面

    private void ShowInstanceSettings(GameInstance instance)
    {
        pageInstanceSettings.Show(instance);
        ShowSubPage(pageInstanceSettings);
    }

    private async void ShowSubPage(FrameworkElement page)
    {
        if (_subPage == page) return;
        if (_subPage != null) CloseSubPageCore(false);

        _subPage = page;
        int token = ++_overlayAnimToken;
        var ease = NavMotion.Ease;
        var duration = TimeSpan.FromMilliseconds(260);

        overlayHost.Visibility = Visibility.Visible;
        page.Visibility = Visibility.Visible;
        page.Opacity = 0;
        var slide = NavMotion.Slide(page);
        slide.Y = 24;

        overlayHost.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        page.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        slide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(24, 0, duration) { EasingFunction = ease });

        (page as INavPage)?.OnNavigatedTo();

        await Task.Delay((int)duration.TotalMilliseconds + 20);
        if (token != _overlayAnimToken) return;
        page.Opacity = 1;
        slide.Y = 0;
    }

    private async void CloseSubPage() => await CloseSubPageAsync();

    private void CloseSubPageCore(bool animate = true) => _ = CloseSubPageAsync(animate);

    private async Task CloseSubPageAsync(bool animate = true)
    {
        var page = _subPage;
        if (page == null) return;

        _subPage = null;
        int token = ++_overlayAnimToken;
        var ease = NavMotion.Ease;
        var duration = TimeSpan.FromMilliseconds(animate ? 200 : 0);

        page.BeginAnimation(OpacityProperty,
            new DoubleAnimation(page.Opacity, 0, duration) { EasingFunction = ease });
        NavMotion.Slide(page).BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, 16, duration) { EasingFunction = ease });
        overlayHost.BeginAnimation(OpacityProperty,
            new DoubleAnimation(overlayHost.Opacity, 0, duration));

        await Task.Delay((int)duration.TotalMilliseconds + 20);
        if (token != _overlayAnimToken) return;

        foreach (var sub in _subPages)
        {
            sub.BeginAnimation(OpacityProperty, null);
            NavMotion.Slide(sub).BeginAnimation(TranslateTransform.YProperty, null);
            NavMotion.Slide(sub).Y = 0;
            sub.Opacity = 1;
            sub.Visibility = Visibility.Collapsed;
        }

        overlayHost.Visibility = Visibility.Collapsed;
        overlayHost.BeginAnimation(OpacityProperty, null);
        overlayHost.Opacity = 1;
}

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && _subPage != null)
        {
            CloseSubPage();
            e.Handled = true;
        }
    }

    #endregion
}
