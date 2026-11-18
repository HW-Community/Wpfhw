using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using wpfhw.Controls;
using wpfhw.Services;

namespace wpfhw.Views;

/// <summary>
/// 主界面右下角的任务面板：有任务时出现，鼠标悬停（或点击）展开任务列表。
/// 任务为空时整个控件不参与命中测试，不挡下面的关闭图标。
/// </summary>
public partial class TaskCenterWidget : UserControl
{
    private readonly TaskCenter _tasks = AppServices.Tasks;
    private bool _panelOpen;
    private int _panelToken;
    private System.Windows.Threading.DispatcherTimer? _hoverTimer;

    public TaskCenterWidget()
    {
        InitializeComponent();
        lstTasks.ItemsSource = _tasks.Tasks;
        _tasks.Changed += (_, _) => Dispatcher.BeginInvoke(Refresh);
        Loaded += (_, _) => Refresh();

        panelCard.MouseLeave += (_, _) => ScheduleClose();
    }

    private void PanelCard_MouseEnter(object sender, MouseEventArgs e) => _hoverTimer?.Stop();

    private void Root_MouseEnter(object sender, MouseEventArgs e) => OpenPanel();

    private void Refresh()
    {
        int total = _tasks.Tasks.Count;
        int active = _tasks.ActiveCount;
        int running = _tasks.RunningCount;
        int queued = _tasks.QueuedCount;

        txtTaskSummary.Text = active > 0
            ? queued > 0 ? $"{running} 进行中 · {queued} 排队" : $"{running} 个进行中"
            : total > 0 ? "任务已全部结束" : "暂无任务";

        txtEmpty.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
        Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        root.Background = total > 0 ? new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) : null;

        if (total == 0) ClosePanel();
    }

    private void DismissLayer_Click(object sender, MouseButtonEventArgs e) => ClosePanel();

    private void ClearFinished_Click(object sender, RoutedEventArgs e)
        => _tasks.ClearFinished();

    private void CancelAll_Click(object sender, RoutedEventArgs e)
        => _tasks.CancelAll();

    private void CancelOne_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is DownloadTask task)
            _tasks.Cancel(task);
    }

    private void OpenPanel()
    {
        if (_panelOpen) return;
        _panelOpen = true;
        _panelToken++;
        panelCard.MaxHeight = Math.Min(460, Math.Max(240, ActualHeight - 80));

        panelDismissLayer.Visibility = Visibility.Visible;
        panelCard.Visibility = Visibility.Visible;

        var ease = NavMotion.Ease;
        panelCard.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        panelTranslate.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
    }

    private void ScheduleClose()
    {
        _hoverTimer ??= new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(260)
        };
        _hoverTimer.Stop();
        _hoverTimer.Tick -= OnCloseTick;
        _hoverTimer.Tick += OnCloseTick;
        _hoverTimer.Start();
    }

    private void OnCloseTick(object? sender, EventArgs e)
    {
        _hoverTimer?.Stop();
        if (!panelCard.IsMouseOver) ClosePanel();
    }

    private async void ClosePanel()
    {
        if (!_panelOpen) return;
        _panelOpen = false;
        int token = ++_panelToken;

        var ease = NavMotion.Ease;
        var duration = TimeSpan.FromMilliseconds(150);
        panelCard.BeginAnimation(OpacityProperty,
            new DoubleAnimation(1, 0, duration) { EasingFunction = ease });
        panelTranslate.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, 8, duration) { EasingFunction = ease });

        await Task.Delay(160);
        if (token != _panelToken) return;

        panelCard.Visibility = Visibility.Collapsed;
        panelDismissLayer.Visibility = Visibility.Collapsed;
        panelCard.BeginAnimation(OpacityProperty, null);
        panelTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        panelCard.Opacity = 0;
        panelTranslate.Y = 8;
    }
}
