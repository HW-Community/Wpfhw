using System.Diagnostics;
using System.IO;
using System.Net.Http;

namespace wpfhw.Services;

public sealed record DownloadRequest(
    string FileUrl,
    string FileName,
    string SaveDir,
    bool OverwriteExisting,
    bool OpenFolderAfterDownload,
    string Kind = "下载");

/// <summary>
/// 文件下载引擎：统一管理连接并发、内容源回退（BMCLAPI ↔ 官方）、临时文件与重试。
/// 原版游戏安装、模组下载、整合包下载都走这里，并发数由设置页统一控制。
/// </summary>
public sealed class DownloadService
{
    private readonly HttpClient _http;
    private readonly TaskCenter _tasks;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _connections;
    private readonly object _lock = new();
    private int _maxConnections;

    public DownloadService(HttpClient http, int maxConnections, TaskCenter tasks)
    {
        _http = http;
        _tasks = tasks;
        _maxConnections = Math.Clamp(maxConnections, 1, 64);
        _connections = new SemaphoreSlim(_maxConnections, _maxConnections);
    }

    public TaskCenter Tasks => _tasks;

    /// <summary>最大并发连接（线程）数。</summary>
    public int MaxThreads => Volatile.Read(ref _maxConnections);

    public CancellationToken AppToken => _cts.Token;

    public void SetConcurrency(int value)
    {
        value = Math.Clamp(value, 1, 64);
        int old;
        lock (_lock)
        {
            old = _maxConnections;
            if (value == old) return;
            _maxConnections = value;
        }

        int diff = value - old;
        if (diff > 0)
        {
            try { _connections.Release(diff); }
            catch (SemaphoreFullException) { }
        }
    }

    public void CancelAll() => _cts.Cancel();

    /// <summary>
    /// 下载单个文件到指定目录（模组、整合包等）。在任务中心创建「下载」任务，可随时取消。
    /// 返回任务对象，调用方可通过 <see cref="TaskCenter.Cancel"/> 取消。
    /// </summary>
    public DownloadTask EnqueueDownload(DownloadRequest request, string? kind = null)
    {
        var task = _tasks.Add(request.FileName, kind ?? "下载");
        task.Report(0, $"保存到 {request.SaveDir}");
        var work = RunTask(task, async ct =>
        {
            var progress = new TaskProgress(task, 2, 98);
            string path = await DownloadFileAsync(
                new[] { request.FileUrl },
                request.SaveDir,
                DownloadIO.SanitizeFileName(request.FileName),
                expectedSize: -1,
                overwrite: request.OverwriteExisting,
                duplicateSuffix: true,
                progress,
                ct).ConfigureAwait(false);

            task.ResultDir = Path.GetDirectoryName(path);
            if (request.OpenFolderAfterDownload)
                DownloadIO.OpenContainingFolder(path);
        });

        // 观察异常：失败已由任务中心记录到任务详情，这里避免 UnobservedTaskException。
        Observe(work);
        return task;
    }

    private static void Observe(Task work)
    {
        work.ContinueWith(t =>
        {
            var ex = t.Exception;
            if (ex != null)
                AppStorage.Log($"Download work failed: {ex.GetBaseException().Message}");
        }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
    }

    /// <summary>
    /// 在任务中心执行一个带进度的工作单元（独立任务、可取消、可重试）。
    /// 工作抛出的异常会记录到任务详情里，不会波及任务中心。
    /// </summary>
    public Task RunTask(
        DownloadTask task,
        Func<CancellationToken, Task> body,
        bool exclusive = false,
        Func<CancellationToken, Task>? retry = null)
        => retry == null
            ? _tasks.Run(task, () => body(CancellationToken.None), exclusive)
            : _tasks.Run(task, () => body(CancellationToken.None), exclusive,
                () => retry(CancellationToken.None));

    /// <summary>把 <see cref="InstallProgress"/> 转成任务进度（支持子步骤）。</summary>
    public sealed class TaskProgress : IProgress<InstallProgress>
    {
        private readonly DownloadTask _task;
        private readonly double _start;
        private readonly double _end;
        private double _last = -1;

        public TaskProgress(DownloadTask task, double start = 0, double end = 100)
        {
            _task = task;
            _start = start;
            _end = end;
        }

        public void Report(InstallProgress value)
        {
            double percent = _start + (_end - _start) * Math.Clamp(value.Percent, 0, 100) / 100.0;
            double? shown = null;
            lock (this)
            {
                // 进度只增不减，避免并行阶段交替上报导致进度条回退。
                if (percent - _last >= 0.05 || string.IsNullOrEmpty(value.Sub))
                {
                    _last = Math.Max(_last, percent);
                    shown = _last;
                }
            }

            if (shown is double p)
                _task.Report(p, value.Message);
            if (value.Sub != null)
                _task.ReportSub(value.Sub);
        }
    }

    /// <summary>
    /// 确保文件存在且完整：已有且大小 / SHA-1 匹配直接返回；否则按顺序尝试多个源下载。
    /// 下载中途取消时，写入 .part 的进度会被保留（同一 URL 下次续传）。
    /// </summary>
    public async Task<string> EnsureFileAsync(
        IReadOnlyList<string> urls,
        string path,
        long expectedSize,
        string? sha1,
        CancellationToken ct)
    {
        if (IsReady(path, expectedSize, sha1))
            return path;

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Exception? last = null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            for (int i = 0; i < urls.Count; i++)
            {
                string url = urls[i];
                try
                {
                    string temp = partPath(path, url);
                    await TransferAsync(url, temp, expectedSize, ct).ConfigureAwait(false);
                    if (!IsReady(temp, expectedSize, sha1))
                        throw new IOException("文件校验失败");

                    if (File.Exists(path)) File.Delete(path);
                    File.Move(temp, path, overwrite: true);
                    return path;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    last = ex;
                    AppStorage.Log($"Download source failed ({url}): {ex.Message}");
                }
            }

            // 503/502/429 等临时错误：指数退避再试，镜像限流时别硬刚。
            if (attempt < 2)
                await Task.Delay(TimeSpan.FromMilliseconds(600 * (1 << attempt)), ct).ConfigureAwait(false);
        }

        throw new IOException($"下载失败：{Path.GetFileName(path)}（{last?.Message}）");
    }

    /// <summary>下载到指定目录，必要时自动重名，返回最终路径。</summary>
    public async Task<string> DownloadFileAsync(
        IReadOnlyList<string> urls,
        string saveDir,
        string fileName,
        long expectedSize,
        bool overwrite,
        bool duplicateSuffix,
        IProgress<InstallProgress>? progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(saveDir);
        string temp = Path.Combine(saveDir, $".{Guid.NewGuid():N}.part");
        try
        {
            Exception? last = null;
            foreach (string url in urls)
            {
                try
                {
                    await TransferAsync(url, temp, expectedSize, progress, ct).ConfigureAwait(false);
                    break;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    last = ex;
                    AppStorage.Log($"Download failed ({url}): {ex.Message}");
                    try { if (File.Exists(temp)) File.Delete(temp); }
                    catch { }
                }
            }

            if (!File.Exists(temp))
                throw new IOException($"下载失败：{last?.Message ?? "没有可用的下载源"}");

            return duplicateSuffix
                ? DownloadIO.CommitDownloadedFile(temp, saveDir, fileName, overwrite)
                : DownloadIO.CommitDownloadedFile(temp, saveDir, fileName, overwrite, ct: ct);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch { }
            throw;
        }
    }

    private static bool IsReady(string path, long expectedSize, string? sha1)
    {
        try
        {
            if (!File.Exists(path)) return false;
            long length = new FileInfo(path).Length;
            if (expectedSize > 0 && length != expectedSize) return false;
            if (expectedSize <= 0 && length <= 0) return false;
            if (!string.IsNullOrWhiteSpace(sha1) && length > 0 &&
                expectedSize > 0 && !Sha1Matches(path, sha1))
                return false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool Sha1Matches(string path, string sha1)
    {
        try
        {
            using var stream = File.OpenRead(path);
            byte[] hash = System.Security.Cryptography.SHA1.HashData(stream);
            return Convert.ToHexString(hash).Equals(sha1, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private async Task TransferAsync(string url, string temp, long expectedSize,
                                     IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        long existing = 0;
        if (expectedSize > 0 && File.Exists(temp))
        {
            existing = new FileInfo(temp).Length;
            if (existing >= expectedSize) existing = 0;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (existing > 0)
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existing, null);

        await _connections.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            headerCts.CancelAfter(TimeSpan.FromSeconds(60));
            using var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerCts.Token)
                .ConfigureAwait(false);

            if (existing > 0 && response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                // 服务端不支持断点续传：删掉旧的分片，下一轮从零开始。
                try { File.Delete(temp); } catch { }
                throw new IOException("断点续传失效，重新下载");
            }

            response.EnsureSuccessStatusCode();
            bool resumed = existing > 0 &&
                           response.StatusCode == System.Net.HttpStatusCode.PartialContent;

            long total = (response.Content.Headers.ContentLength ?? -1) + (resumed ? existing : 0);
            long received = resumed ? existing : 0;
            byte[] buffer = new byte[81920];

            headerCts.CancelAfter(Timeout.InfiniteTimeSpan);
            using var remote = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var local = new FileStream(
                temp,
                resumed ? FileMode.Append : FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                buffer.Length,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            var clock = Stopwatch.StartNew();
            double lastPercent = -1;
            int read;
            while ((read = await remote.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await local.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                received += read;

                if (total > 0)
                {
                    double percent = received * 100.0 / total;
                    if (progress != null && (percent - lastPercent >= 1 || clock.ElapsedMilliseconds >= 250))
                    {
                        lastPercent = percent;
                        clock.Restart();
                        progress.Report(new InstallProgress("下载中...", percent));
                    }
                }
            }
        }
        finally
        {
            _connections.Release();
        }
    }

    private async Task TransferAsync(string url, string temp, long expectedSize, CancellationToken ct)
        => await TransferAsync(url, temp, expectedSize, null, ct).ConfigureAwait(false);

    /// <summary>同一目标文件按 URL 生成稳定的 .part 文件，支持跨次启动续传。</summary>
    private static string partPath(string path, string url)
    {
        ulong hash = 1469598103934665603UL;
        foreach (char c in url)
        {
            hash ^= c;
            hash *= 1099511628211UL;
        }

        string dir = Path.GetDirectoryName(path)!;
        string name = Path.GetFileName(path);
        return Path.Combine(dir, $".{name}.{hash:x16}.part");
    }
}

public static class DownloadIO
{
    private const int MaxDuplicateSuffix = 1000;
    private const int MaxFileNameLength = 200;

    private static readonly HashSet<string> ReservedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static string GetDesktopDirectory()
        => Environment.GetFolderPath(Environment.SpecialFolder.Desktop);

    public static string? ResolveExistingDirectory(string? path)
        => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path) ? path : null;

    public static string ResolveRoot(AppSettings settings)
        => ResolveExistingDirectory(settings.DownloadPath) ?? GetDesktopDirectory();

    public static bool ResolveSaveDirectory(AppSettings settings, string projectType, out string saveDir)
    {
        string root = Path.GetFullPath(ResolveRoot(settings));
        saveDir = root;
        if (settings.CreateTypeSubfolder && !string.IsNullOrWhiteSpace(projectType))
        {
            string candidate = Path.GetFullPath(Path.Combine(root, projectType));
            if (IsSubPathOf(candidate, root))
                saveDir = candidate;
        }

        if (TryCreateDirectory(saveDir)) return true;
        if (TryCreateDirectory(root))
        {
            saveDir = root;
            return true;
        }

        string desktop = GetDesktopDirectory();
        if (TryCreateDirectory(desktop))
        {
            saveDir = desktop;
            return true;
        }

        saveDir = "";
        return false;
    }

    public static bool TryCreateDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    public static bool IsSubPathOf(string candidate, string root)
    {
        string prefix = Path.GetFullPath(root)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(candidate);
        return full.Equals(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    public static string SanitizeFileName(string fileName)
    {
        string name = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(name)) return "download.bin";

        char[] invalid = Path.GetInvalidFileNameChars();
        var chars = name.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (Array.IndexOf(invalid, chars[i]) >= 0)
                chars[i] = '_';
        }

        string sanitized = new string(chars).Trim('.', ' ');
        if (string.IsNullOrWhiteSpace(sanitized)) return "download.bin";

        int dot = sanitized.IndexOf('.');
        string stem = dot >= 0 ? sanitized[..dot] : sanitized;
        if (ReservedFileNames.Contains(stem))
            sanitized = "_" + sanitized;

        if (sanitized.Length > MaxFileNameLength)
        {
            string ext = Path.GetExtension(sanitized);
            string body = Path.GetFileNameWithoutExtension(sanitized);
            int keep = Math.Max(8, MaxFileNameLength - ext.Length - 9);
            if (keep > body.Length) keep = body.Length;
            sanitized = body[..keep] + "_" + Math.Abs(sanitized.GetHashCode()).ToString("x8")[..8] + ext;
        }

        return sanitized;
    }

    public static string CommitDownloadedFile(string tempPath, string saveDir, string fileName,
                                              bool overwriteExisting, CancellationToken ct = default)
    {
        string dest = Path.Combine(saveDir, fileName);
        if (overwriteExisting)
        {
            File.Move(tempPath, dest, overwrite: true);
            return dest;
        }

        string name = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int index = 0; index <= MaxDuplicateSuffix; index++)
        {
            ct.ThrowIfCancellationRequested();
            dest = index == 0
                ? Path.Combine(saveDir, fileName)
                : Path.Combine(saveDir, $"{name} ({index}){ext}");
            try
            {
                File.Move(tempPath, dest);
                return dest;
            }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) is 80 or 183)
            {
            }
        }

        throw new IOException("无法分配不冲突的文件名，目录中同名文件过多");
    }

    public static bool OpenFolder(string directory)
    {
        try
        {
            if (!Directory.Exists(directory)) return false;
            Process.Start(new ProcessStartInfo { FileName = directory, UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception
            or InvalidOperationException)
        {
            return false;
        }
    }

    public static bool OpenContainingFolder(string filePath)
    {
        try
        {
            string fullPath = Path.GetFullPath(filePath);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{fullPath}\"",
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception
            or InvalidOperationException)
        {
            return false;
        }
    }
}
