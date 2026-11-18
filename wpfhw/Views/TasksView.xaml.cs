using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using wpfhw.Services;

namespace wpfhw.Views;

/// <summary>任务管理：每个任务一张卡片，右上角是取消按钮。</summary>
public partial class TasksView : UserControl, INavPage
{
    private readonly TaskCenter _tasks = AppServices.Tasks;
    private bool _scheduled;

    public TasksView()
    {
        InitializeComponent();
        lstTasks.ItemsSource = _tasks.Tasks;
        _tasks.Changed += (_, _) => Schedule();
        Loaded += (_, _) => Refresh();
    }

    public event EventHandler? BackRequested;

    public void OnNavigatedTo() => Refresh();

    private void Schedule()
    {
        if (_scheduled || !IsLoaded) return;
        _scheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _scheduled = false;
            Refresh();
        });
    }

    private void Refresh()
    {
        int active = _tasks.ActiveCount;
        int done = _tasks.FinishedCount;
        txtSummary.Text = active + done == 0
            ? "没有进行中的任务"
            : $"{active} 个进行中 · {done} 个已结束";
        txtEmpty.Visibility = _tasks.Tasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BtnBack_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);

    private void CancelOne_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is DownloadTask task)
        {
            _tasks.Cancel(task);
            txtStatus.Text = $"已取消：{task.Name}";
        }
    }

    private void RemoveOne_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is DownloadTask task)
            _tasks.Remove(task);
    }

    private void Retry_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not DownloadTask task) return;
        if (!_tasks.ReRun(task)) return;
        txtStatus.Text = $"已重新加入任务队列：{task.Name}";
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not DownloadTask task) return;
        string? dir = task.ResultDir;
        if (string.IsNullOrWhiteSpace(dir) || !DownloadIO.OpenFolder(dir))
            txtStatus.Text = "这个任务没有可打开的结果文件夹";
    }

    private void ClearFinished_Click(object sender, RoutedEventArgs e)
    {
        _tasks.ClearFinished();
        Refresh();
    }

    private void CancelAll_Click(object sender, RoutedEventArgs e)
    {
        _tasks.CancelAll();
        Refresh();
    }
}
