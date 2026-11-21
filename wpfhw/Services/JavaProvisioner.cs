using System.IO;

namespace wpfhw.Services;

/// <summary>
/// Java 检查与自动补给：缺 Java 时加入任务管理，从清华 TUNA 镜像下载。
/// </summary>
public static class JavaProvisioner
{
    public const string TaskKind = "Java";

    private static readonly object QueueGate = new();
    private static readonly HashSet<int> Queued = new();
    private static readonly Dictionary<int, DownloadTask> Active = new();

    /// <summary>Java 任务状态变化（排队 / 完成 / 失败），供启动页刷新按钮。</summary>
    public static event EventHandler? Changed;

    /// <summary>某 Minecraft 版本建议使用的 Java 主版本。</summary>
    public static int RequiredForMinecraft(string? mcVersion)
    {
        if (Version.TryParse(mcVersion, out var version))
        {
            if (version >= new Version(1, 20, 5)) return 21;
            if (version >= new Version(1, 17)) return 17;
        }
        return 8;
    }

    public static bool HasSuitable(int major)
        => major <= 0 || JavaManager.FindMatching(major) != null;

    public static bool IsQueued(int major)
    {
        lock (QueueGate) return Queued.Contains(major);
    }

    /// <summary>没有合适 Java 时加入一个下载任务；已有同类任务则复用。</summary>
    public static void QueueIfMissing(int major)
    {
        if (major <= 0 || HasSuitable(major)) return;

        lock (QueueGate)
        {
            if (!Queued.Add(major)) return;
        }

        var task = AppServices.Tasks.Add($"Java {major}", TaskKind);
        task.Report(0, $"正在从清华镜像下载 Java {major}");
        lock (QueueGate) Active[major] = task;

        AppServices.Downloads.RunTask(task, async ct =>
        {
            try
            {
                var progress = new DownloadService.TaskProgress(task, 0, 100);
                var runtime = await JavaManager.EnsureAsync(major, progress, ct);
                string root = Path.GetDirectoryName(Path.GetDirectoryName(runtime.Path)!) ?? "";
                task.ResultDir = root;
                Notifications.Info($"Java {major} 已就绪");
            }
            finally
            {
                lock (QueueGate)
                {
                    Queued.Remove(major);
                    Active.Remove(major);
                }
                Changed?.Invoke(null, EventArgs.Empty);
            }
        });

        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>安装器运行前等待已排队的 Java 下载；没有则现场补一个。</summary>
    public static async Task<JavaRuntime> EnsureReadyAsync(int major,
                                                           IProgress<InstallProgress>? progress,
                                                           CancellationToken ct)
    {
        var runtime = JavaManager.FindMatching(major);
        if (runtime != null) return runtime;

        // 等待任务管理里正在下载的同版本 Java。
        DownloadTask? pending;
        lock (QueueGate) Active.TryGetValue(major, out pending);
        if (pending?.Work != null)
        {
            try
            {
                await pending.Work.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // 任务失败的信息已经由任务中心弹窗展示，这里继续尝试现场下载。
            }
        }

        runtime = JavaManager.FindMatching(major);
        if (runtime != null) return runtime;
        return await JavaManager.EnsureAsync(major, progress, ct).ConfigureAwait(false);
    }
}
