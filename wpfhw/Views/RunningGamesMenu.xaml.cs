using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using wpfhw.Controls;
using wpfhw.Services;

namespace wpfhw.Views;

/// <summary>扇形菜单里的一项：已启动实例 + 启动顺序。</summary>
public sealed class RunningMenuItem
{
    public required RunningGame Game { get; init; }
    public required int Order { get; init; }
    public required double Left { get; init; }
    public required double Top { get; init; }

    public string Name => Game.Name;
}

/// <summary>
/// 主窗口右下角的关闭图标：鼠标悬停时向左上方展开扇形菜单，
/// 按启动顺序列出已启动的实例，点击某一项就关闭对应的游戏。
/// </summary>
public partial class RunningGamesMenu : UserControl
{
    private readonly RunningGames _running = AppServices.Running;
    private readonly ObservableCollection<RunningMenuItem> _items = new();

    private const double FanWidth = 340;
    private const double ButtonSize = 46;
    private const double ItemWidth = 168;
    private const double ItemHeight = 40;
    private const double ItemStep = 48;
    private const double FanLeaning = 60;

    private bool _open;
    private DispatcherTimer? _closeTimer;
    private int _token;

    public RunningGamesMenu()
    {
        InitializeComponent();
        fanItems.ItemsSource = _items;
        _running.Changed += (_, _) => Dispatcher.BeginInvoke(Refresh);
        btnClose.MouseEnter += (_, _) => Open();
        Loaded += (_, _) => Refresh();
    }

    private void Refresh()
    {
        bool any = _running.Items.Count > 0;
        Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (!any)
        {
            Close();
            return;
        }

        BuildItems();
        if (_open)
        {
            fanCanvas.Visibility = Visibility.Visible;
            Animate(false);
        }
    }

    private void BuildItems()
    {
        _items.Clear();
        int count = _running.Items.Count;
        if (count == 0) return;

        // 菜单从下往上排，启动顺序 1 在最下面，越新的越靠上，整体向左弯成扇形。
        double height = ButtonSize + 24 + count * ItemStep + 8;
        fanCanvas.Width = FanWidth;
        fanCanvas.Height = height;
        fanItems.Width = FanWidth;
        fanItems.Height = height;

        double baseX = FanWidth - ButtonSize - 18 - ItemWidth;
        double baseY = height - ButtonSize - 16 - ItemHeight;

        for (int i = 0; i < count; i++)
        {
            double t = count == 1 ? 0 : i / (double)(count - 1);
            _items.Add(new RunningMenuItem
            {
                Game = _running.Items[i],
                Order = i + 1,
                Left = baseX - FanLeaning * Math.Sin(t * Math.PI / 2),
                Top = baseY - i * ItemStep
            });
        }
    }

    #region 展开 / 收起

    private void Open()
    {
        _closeTimer?.Stop();
        if (_running.Items.Count == 0) return;
        if (_open) return;

        _open = true;
        BuildItems();
        fanCanvas.Visibility = Visibility.Visible;
        Animate(true);
    }

    private void Animate(bool animate)
    {
        _token++;
        if (!animate)
        {
            fanCanvas.Opacity = 1;
            fanScale.ScaleX = 1;
            fanScale.ScaleY = 1;
            fanShift.X = 0;
            return;
        }

        var ease = NavMotion.Ease;
        var duration = TimeSpan.FromMilliseconds(240);

        fanCanvas.Opacity = 0;
        fanScale.ScaleX = 0.94;
        fanScale.ScaleY = 0.94;
        fanShift.X = 24;

        fanCanvas.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        fanScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0.94, 1, duration) { EasingFunction = ease });
        fanScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0.94, 1, duration) { EasingFunction = ease });
        fanShift.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty,
            new DoubleAnimation(24, 0, duration) { EasingFunction = ease });
    }

    private async void Close()
    {
        if (!_open) return;
        _open = false;
        int token = ++_token;

        fanCanvas.BeginAnimation(OpacityProperty,
            new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(130)));
        await Task.Delay(140);
        if (token != _token || _open) return;

        fanCanvas.BeginAnimation(OpacityProperty, null);
        fanCanvas.Opacity = 1;
        fanCanvas.Visibility = Visibility.Collapsed;
    }

    private void Root_MouseLeave(object sender, MouseEventArgs e)
    {
        _closeTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(240) };
        _closeTimer.Stop();
        _closeTimer.Tick -= OnCloseTick;
        _closeTimer.Tick += OnCloseTick;
        _closeTimer.Start();
    }

    private void OnCloseTick(object? sender, EventArgs e)
    {
        _closeTimer?.Stop();
        if (!root.IsMouseOver) Close();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        // 点击图标也能展开，方便触屏或鼠标不易悬停的情况。
        if (_open) Close();
        else Open();
    }

    private void CloseGame_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not RunningGame game) return;
        _running.Close(game);
        Refresh();
    }

    #endregion
}
