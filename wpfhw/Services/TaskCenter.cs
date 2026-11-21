using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;

namespace wpfhw.Services;

public enum TaskStatus { Queued, Running, Completed, Failed, Canceled }

/// <summary>
/// 任务中心里的一个任务。所有状态改动都通过 <see cref="TaskCenter"/> 投递到 UI 线程，
/// 因此后台下载在任意线程上报进度都是安全的。
/// </summary>
public sealed class DownloadTask : INotifyPropertyChanged
{
    private readonly TaskCenter _center;
    private readonly DateTime _clockStart = DateTime.UtcNow;
    private double _percent;
    private string _detail = "等待中";
    private string _subDetail = "";
    private TaskStatus _status = TaskStatus.Queued;
    private DateTime? _finishedAt;
    private CancellationTokenSource? _registeredCts;

    internal DownloadTask(TaskCenter center, int id, string name, string kind)
    {
        _center = center;
        Id = id;
        Name = name;
        Kind = kind;
        CreatedAt = DateTime.Now;
    }

    public int Id { get; }
    public string Name { get; }

    /// <summary>原版 / Fabric / Forge / 下载 / 整合包 等分类标签。</summary>
    public string Kind { get; }

    public DateTime CreatedAt { get; }
    public Task? Work { get; private set; }

    /// <summary>任务完成后可以打开的目录（例如整合包导入出的实例目录）。</summary>
    public string? ResultDir { get; internal set; }

    /// <summary>任务的重执行入口，用于失败 / 取消后直接「重试」。</summary>
    internal Func<Task>? RetryFactory { get; set; }

    internal bool Exclusive { get; set; }

    public double Percent => _percent;
    public string Detail => _detail;
    public string SubDetail => _subDetail;
    public TaskStatus Status => _status;
    public DateTime? FinishedAt => _finishedAt;

    public bool IsQueued => _status == TaskStatus.Queued;
    public bool IsRunning => _status == TaskStatus.Running;
    public bool IsFinished => _status is TaskStatus.Completed or TaskStatus.Failed or TaskStatus.Canceled;
    public bool IsCompleted => _status == TaskStatus.Completed;
    public bool IsFailed => _status == TaskStatus.Failed;
    public bool IsCanceled => _status == TaskStatus.Canceled;

    /// <summary>进行中（排队或执行）才显示取消按钮。</summary>
    public bool CanCancel => !IsFinished;

    public bool HasSubDetail => _subDetail.Length > 0;
    public string PercentText => IsFinished
        ? IsCompleted ? "100%" : ""
        : IsRunning ? $"{_percent:F0}%" : "";

    /// <summary>已取整到秒的计时，每秒由 TaskCenter 刷新一次。</summary>
    public string ElapsedText
    {
        get
        {
            DateTime end = _finishedAt ?? DateTime.UtcNow;
            double seconds = Math.Max(0, (end - _clockStart).TotalSeconds);
            return seconds >= 3600
                ? $"{(int)(seconds / 3600)}:{((int)(seconds / 60)) % 60:00}:{(int)seconds % 60:00}"
                : $"{(int)seconds / 60:00}:{(int)seconds % 60:00}";
        }
    }

    public string StatusText => _status switch
    {
        TaskStatus.Queued => "排队中",
        TaskStatus.Running => "进行中",
        TaskStatus.Completed => "已完成",
        TaskStatus.Failed => "失败",
        _ => "已取消"
    };

    internal void Attach(CancellationTokenSource cts, Task work)
    {
        _registeredCts = cts;
        Work = work;
    }

    internal void Start(string detail) => Update(() =>
    {
        if (_status is TaskStatus.Completed or TaskStatus.Failed or TaskStatus.Canceled) return;
        _status = TaskStatus.Running;
        _detail = detail;
        _subDetail = "";
    });

    internal void Report(double percent, string detail) => Update(() =>
    {
        if (_status is TaskStatus.Completed or TaskStatus.Failed or TaskStatus.Canceled) return;
        if (percent > _percent) _percent = Math.Clamp(percent, 0, 100);
        if (!string.IsNullOrEmpty(detail)) _detail = detail;
    });

    /// <summary>子步骤进度，例如“资源文件 1234/5678”。</summary>
    internal void ReportSub(string sub) => Update(() =>
    {
        if (_status != TaskStatus.Running || _subDetail == sub) return;
        _subDetail = sub;
        Notify(nameof(SubDetail));
        Notify(nameof(HasSubDetail));
    });

    internal void Complete(string? detail) => Finish(() =>
    {
        _percent = 100;
        _status = TaskStatus.Completed;
        _subDetail = "";
        _detail = string.IsNullOrWhiteSpace(detail) ? "已完成" : detail;
    });

    internal void Fail(string error) => Finish(() =>
    {
        _status = TaskStatus.Failed;
        _subDetail = "";
        _detail = string.IsNullOrWhiteSpace(error) ? "失败" : $"失败：{error}";
    });

    internal void Canceled() => Finish(() =>
    {
        _status = TaskStatus.Canceled;
        _subDetail = "";
        _detail = "已取消";
    });

    /// <summary>已结束的任务重新开始（沿用同一实例目录，断点续传）。</summary>
    internal void Reset() => Update(() =>
    {
        _percent = 0;
        _status = TaskStatus.Queued;
        _subDetail = "";
        _detail = "等待中";
        _finishedAt = null;
        _registeredCts = null;
        Work = null;
        ResultDir = null;
    });

    internal CancellationTokenSource? TakeCts()
    {
        var cts = _registeredCts;
        _registeredCts = null;
        return cts;
    }

    private void Finish(Action mutate) => Update(() =>
    {
        if (IsFinished) return;
        mutate();
        _finishedAt = DateTime.UtcNow;
        Notify(nameof(FinishedAt));
    });

    private void Update(Action mutate)
    {
        _center.Post(() =>
        {
            mutate();
            Notify(nameof(Percent));
            Notify(nameof(Detail));
            Notify(nameof(PercentText));
            Notify(nameof(Status));
            Notify(nameof(StatusText));
            Notify(nameof(IsQueued));
            Notify(nameof(IsRunning));
            Notify(nameof(IsFinished));
            Notify(nameof(IsCompleted));
            Notify(nameof(IsFailed));
            Notify(nameof(IsCanceled));
            Notify(nameof(CanCancel));
            Notify(nameof(ElapsedText));
        });
        _center.RaiseChanged();
    }

    internal void RefreshElapsed() => _center.Post(NotifyElapsed);

    private void NotifyElapsed() => Notify(nameof(ElapsedText));

    private void Notify(string name)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>全局任务中心：原版游戏安装、模组/整合包下载等所有后台任务都在这里排队与展示。</summary>
public sealed class TaskCenter
{
    /// <summary>同时进行（真正干活）的任务上限。其余任务排队等待，保证界面和带宽不被挤爆。</summary>
    public const int MaxParallelTasks = 3;

    private SynchronizationContext? _ui = SynchronizationContext.Current;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _slots = new(MaxParallelTasks, MaxParallelTasks);
    private readonly List<TaskCompletionSource> _exclusive = new();
    private int _id;

    public ObservableCollection<DownloadTask> Tasks { get; } = new();
    public event EventHandler? Changed;

    public TaskCenter()
    {
        // 计时文本每秒刷新一次，只对进行中的任务生效。
        _timer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _timer.Tick += (_, _) =>
        {
            foreach (var task in Tasks)
            {
                if (task.IsRunning)
                    task.RefreshElapsed();
            }
        };
    }

    private readonly System.Windows.Threading.DispatcherTimer _timer;

    /// <summary>窗口加载完成后启动计时刷新（构造时还没有 Dispatcher 消息循环）。</summary>
    public void StartClock()
    {
        if (!_timer.IsEnabled) _timer.Start();
    }

    public int ActiveCount => Tasks.Count(t => !t.IsFinished);
    public int RunningCount => Tasks.Count(t => t.IsRunning);
    public int QueuedCount => Tasks.Count(t => t.IsQueued);
    public int FinishedCount => Tasks.Count(t => t.IsFinished);

    public DownloadTask Add(string name, string kind)
    {
        var task = new DownloadTask(this, Interlocked.Increment(ref _id), name, kind);
        Post(() =>
        {
            Tasks.Insert(0, task);
            RaiseChangedCore();
        });
        return task;
    }

    /// <summary>
    /// 把任务加入执行队列。返回的 Task 在任务结束（成功 / 失败 / 取消）时完成，不会抛异常。
    /// </summary>
    /// <param name="exclusive">独占任务执行期间不再启动其他任务（例如需要运行 Forge 安装器时）。</param>
    /// <param name="retryFactory">失败 / 取消后「重试」要重新执行的工作。</param>
    public Task Run(
        DownloadTask task,
        Func<Task> factory,
        bool exclusive = false,
        Func<Task>? retryFactory = null)
    {
        if (retryFactory != null)
            task.RetryFactory = retryFactory;
        task.Exclusive = exclusive;

        var cts = new CancellationTokenSource();
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        task.Attach(cts, tcs.Task);

        _ = Task.Run(async () =>
        {
            bool acquired = false;
            try
            {
                await AcquireAsync(cts.Token, exclusive).ConfigureAwait(false);
                acquired = true;

                if (cts.IsCancellationRequested)
                    throw new OperationCanceledException(cts.Token);

                task.Start(exclusive ? "准备中..." : "进行中...");
                await factory().ConfigureAwait(false);
                if (cts.IsCancellationRequested)
                    throw new OperationCanceledException(cts.Token);

                task.Complete("已完成");
                tcs.TrySetResult();
            }
            catch (OperationCanceledException)
            {
                task.Canceled();
                tcs.TrySetCanceled();
            }
            catch (Exception ex)
            {
                AppStorage.Log($"Task #{task.Id} ({task.Name}) failed: {ex}");
                task.Fail(ex.Message);
                Notifications.Error($"任务失败：{task.Name}", ex.ToString(), AppStorage.LogFile);
                tcs.TrySetException(ex);
            }
            finally
            {
                // 只有真正拿到并发槽的任务才释放，避免排队期间取消导致槽位计数错乱。
                if (acquired) Release(exclusive);
                Post(RaiseChangedCore);
            }
        });

        return tcs.Task;
    }

    private async Task AcquireAsync(CancellationToken ct, bool exclusive)
    {
        if (exclusive)
        {
            // 独占任务先把前面的独占任务排完，再占满所有并发槽。
            Task? previous;
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lock)
            {
                previous = _exclusive.LastOrDefault()?.Task;
                _exclusive.Add(tcs);
            }

            bool registered = false;
            try
            {
                if (previous != null)
                    await previous.WaitAsync(ct).ConfigureAwait(false);

                for (int i = 0; i < MaxParallelTasks; i++)
                    await _slots.WaitAsync(ct).ConfigureAwait(false);
                registered = true;
            }
            finally
            {
                if (!registered)
                {
                    // 排队期间被取消：从独占队列摘掉自己，让后面的独占任务继续。
                    lock (_lock) _exclusive.Remove(tcs);
                    tcs.TrySetResult();
                }
            }
        }
        else
        {
            await _slots.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    private void Release(bool exclusive)
    {
        _slots.Release(exclusive ? MaxParallelTasks : 1);
        if (!exclusive) return;

        lock (_lock)
        {
            var first = _exclusive.FirstOrDefault();
            if (first != null) _exclusive.Remove(first);
            first?.TrySetResult();
        }
    }

    public void Cancel(DownloadTask task)
    {
        if (task.IsFinished) return;
        var cts = task.TakeCts();
        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        // 还在排队、从未真正开始的任务，直接标记为取消。
        if (task.IsQueued)
            task.Canceled();
    }

    public void CancelAll()
    {
        foreach (var task in Tasks.Where(t => !t.IsFinished).ToList())
            Cancel(task);
    }

    /// <summary>重新执行一个已结束的任务（失败 / 取消的任务可直接重试）。</summary>
    public bool ReRun(DownloadTask task)
    {
        if (!task.IsFinished || task.RetryFactory == null) return false;

        var factory = task.RetryFactory;
        task.Reset();
        _ = Run(task, factory, task.Exclusive);
        return true;
    }

    /// <summary>
    /// 绑定 UI 线程的调度器。TaskCenter 在 MainWindow 构造前（SplashScreen 阶段）就可能被创建，
    /// 那时 SynchronizationContext.Current 为 null；这里在窗口就绪后补上，避免后台线程直接改集合。
    /// </summary>
    public void BindDispatcher(System.Windows.Threading.Dispatcher dispatcher)
    {
        _ui = new System.Windows.Threading.DispatcherSynchronizationContext(dispatcher);
    }

    /// <summary>当前绑定的 UI 上下文（供任务对象判断是否需要切线程）。</summary>
    internal SynchronizationContext? UiContext => _ui;

    internal void Post(Action action)
    {
        try
        {
            var ui = _ui;
            if (ui == null || SynchronizationContext.Current == ui)
                action();
            else
                ui.Post(_ => action(), null);
        }
        catch
        {
        }
    }

    public void ClearFinished()
    {
        Post(() =>
        {
            for (int i = Tasks.Count - 1; i >= 0; i--)
            {
                if (Tasks[i].IsFinished)
                    Tasks.RemoveAt(i);
            }
            RaiseChangedCore();
        });
    }

    public void Remove(DownloadTask task)
    {
        if (!task.IsFinished) return;
        Post(() =>
        {
            Tasks.Remove(task);
            RaiseChangedCore();
        });
    }

    internal void RaiseChanged() => Post(RaiseChangedCore);

    /// <summary>请求主窗口在右下角提示任务管理（拖入整合包等操作后）。</summary>
    public void SignalAttention() => AttentionRequested?.Invoke(this, EventArgs.Empty);

    public event EventHandler? AttentionRequested;

    private void RaiseChangedCore() => Changed?.Invoke(this, EventArgs.Empty);
}
