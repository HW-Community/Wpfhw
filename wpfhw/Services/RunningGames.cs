using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Threading;

namespace wpfhw.Services;

/// <summary>
/// 一个已经启动、尚未退出的游戏进程。右侧扇形菜单按下标排序，
/// 每退出一个，后面的序号自动往前补。
/// </summary>
public sealed class RunningGame
{
    internal RunningGame(GameInstance instance, Process process)
    {
        Instance = instance;
        Process = process;
        StartedAt = DateTime.Now;
    }

    public GameInstance Instance { get; }
    public Process Process { get; }
    public DateTime StartedAt { get; }
    public string Name => Instance.Name;
}

/// <summary>记录本启动器启动过的游戏，用于右下角的关闭菜单。</summary>
public sealed class RunningGames
{
    private Dispatcher? _dispatcher;

    public ObservableCollection<RunningGame> Items { get; } = new();
    public event EventHandler? Changed;

    /// <summary>主窗口就绪后绑定 UI 线程（AppServices 初始化时还没有 Dispatcher 消息循环）。</summary>
    public void BindDispatcher(Dispatcher dispatcher) => _dispatcher = dispatcher;

    public void Track(GameInstance instance, Process process)
    {
        var game = new RunningGame(instance, process);
        Post(() =>
        {
            // 同一实例重复启动时只保留最新进程（旧进程通常已经退出）。
            var stale = Items.FirstOrDefault(g => g.Instance.Id == instance.Id);
            if (stale != null) Items.Remove(stale);
            Items.Add(game);
            Raise();
        });

        process.EnableRaisingEvents = true;
        if (!process.HasExited)
            process.Exited += (_, _) => Remove(game);
        else
            Remove(game);
    }

    public void Close(RunningGame game)
    {
        try
        {
            if (!game.Process.HasExited)
                game.Process.Kill(entireProcessTree: true);
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Close game failed: {ex.Message}");
            Remove(game);
        }
    }

    public void CloseAll()
    {
        foreach (var game in Items.ToList())
            Close(game);
    }

    private void Remove(RunningGame game) => Post(() =>
    {
        if (Items.Remove(game)) Raise();
    });

    public int OrderOf(RunningGame game)
    {
        int index = Items.IndexOf(game);
        return index < 0 ? 0 : index + 1;
    }

    private void Post(Action action)
    {
        try
        {
            var dispatcher = _dispatcher ?? System.Windows.Application.Current?.Dispatcher
                             ?? Dispatcher.CurrentDispatcher;
            if (dispatcher.CheckAccess()) action();
            else dispatcher.BeginInvoke(action);
        }
        catch
        {
        }
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}
