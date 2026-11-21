using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using wpfhw.Services;

namespace wpfhw.Views;

/// <summary>
/// 右下角的任务入口：有任务时显示，点击打开完整的“任务管理”页面。
/// 不再用浮层遮挡主界面。
/// </summary>
public partial class TaskCenterWidget : UserControl
{
    private readonly TaskCenter _tasks = AppServices.Tasks;

    public TaskCenterWidget()
    {
        InitializeComponent();
        _tasks.Changed += (_, _) => Dispatcher.BeginInvoke(Refresh);
        Loaded += (_, _) => Refresh();
    }

    private void Refresh()
    {
        int total = _tasks.Tasks.Count;
        int active = _tasks.ActiveCount;

        Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (total == 0) return;

        txtTaskCount.Text = active > 0 ? $"任务 {active}" : "任务";
        statusDot.Fill = (Brush)FindResource(active > 0 ? "ThemeAccent" : "ThemeTertiaryText");
    }

    private void OpenTasks_Click(object sender, RoutedEventArgs e)
    {
        AppServices.OpenTasks?.Invoke();
    }
}
