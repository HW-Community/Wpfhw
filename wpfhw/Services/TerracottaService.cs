using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace wpfhw.Services;

/// <summary>联机组件相关的可读错误（消息直接展示给用户）。</summary>
public sealed class TerracottaException : Exception
{
    public TerracottaException(string message) : base(message)
    {
    }

    public TerracottaException(string message, Exception inner) : base(message, inner)
    {
    }
}

public sealed record TerracottaProfile(string MachineId, string Name, string Vendor, string Kind)
{
    /// <summary>成员列表里显示的角色。</summary>
    public string Role => Kind switch
    {
        "HOST" => "房主",
        "LOCAL" => "你",
        _ => "成员"
    };
}

/// <summary>陶瓦联机 /state 的一次快照。</summary>
public sealed record TerracottaSnapshot(
    string State,
    long Index,
    string? Room,
    int ProfileIndex,
    IReadOnlyList<TerracottaProfile> Profiles,
    string? Url,
    string? Difficulty,
    int Type)
{
    public static TerracottaSnapshot Empty { get; } = new(
        "waiting", -1, null, 0, Array.Empty<TerracottaProfile>(), null, null, 0);

    public static TerracottaSnapshot Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("状态数据格式不正确");

        var profiles = new List<TerracottaProfile>();
        if (TryGet(root, "profiles", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                profiles.Add(new TerracottaProfile(
                    GetString(item, "machine_id", "machineId") ?? "",
                    GetString(item, "name") ?? "玩家",
                    GetString(item, "vendor") ?? "",
                    (GetString(item, "kind") ?? "").ToUpperInvariant()));
            }
        }

        return new TerracottaSnapshot(
            (GetString(root, "state") ?? "waiting").ToLowerInvariant(),
            GetLong(root, "index"),
            GetString(root, "room"),
            (int)GetLong(root, "profile_index", "profileIndex"),
            profiles,
            GetString(root, "url"),
            GetString(root, "difficulty"),
            (int)GetLong(root, "type"));
    }

    private static bool TryGet(JsonElement obj, string name, out JsonElement value)
        => obj.TryGetProperty(name, out value);

    private static string? GetString(JsonElement obj, params string[] names)
    {
        foreach (string name in names)
        {
            if (!obj.TryGetProperty(name, out var value)) continue;
            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => null
            };
        }
        return null;
    }

    private static long GetLong(JsonElement obj, params string[] names)
    {
        foreach (string name in names)
        {
            if (!obj.TryGetProperty(name, out var value)) continue;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number))
                return number;
            if (value.ValueKind == JsonValueKind.String &&
                long.TryParse(value.GetString(), out long parsed))
                return parsed;
        }
        return 0;
    }
}

/// <summary>
/// 陶瓦联机（Terracotta v0.4.2）组件管理：按需下载、校验、启动本地进程，
/// 并通过它的本地接口创建/加入房间、读取状态。
/// </summary>
public sealed class TerracottaService : IDisposable
{
    public const string Version = "0.4.2";
    public const long PackageSize = 8_135_914;
    public const string PackageSha256 = "07EBE139E3CA5F74576E58B1A96EFE59ABDFBE148D3F1A49BFDCA8B6F70745F0";
    public const string ExeName = "terracotta-0.4.2-windows-x86_64.exe";
    public const long ExeSize = 9_402_880;
    public const string ExeSha256 = "74C10568A7FEA9C1D38CF8D2D4CA90BAF1517F8E5A26C63D3349DB70BC449796";
    public const string VcruntimeName = "VCRUNTIME140.DLL";
    public const long VcruntimeSize = 97_656;

    private const string GiteeUrl =
        "https://gitee.com/burningtnt/Terracotta/releases/download/v0.4.2/terracotta-0.4.2-windows-x86_64-pkg.tar.gz";
    private const string GitHubUrl =
        "https://github.com/burningtnt/Terracotta/releases/download/v0.4.2/terracotta-0.4.2-windows-x86_64-pkg.tar.gz";

    private static string InstallDirectory => Path.Combine(AppStorage.RootDirectory, "terracotta", Version);
    public static string ExecutablePath => Path.Combine(InstallDirectory, ExeName);
    private static string VcruntimePath => Path.Combine(InstallDirectory, VcruntimeName);
    private static string PackagePath => Path.Combine(InstallDirectory, "terracotta-pkg.tar.gz");
    private static string PortFile => Path.Combine(InstallDirectory, "port.json");
    private static string TempDirectory => Path.Combine(Path.GetTempPath(), "terracotta");
    private static string LockFile => Path.Combine(TempDirectory, "terracotta.lock");
    private static string LogFile => Path.Combine(InstallDirectory, "terracotta.log");

    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly object _sync = new();
    private readonly DispatcherWake _wake = new();

    private HttpClient? _api;
    private Process? _process;
    private bool _reused;
    private bool _ready;
    private volatile bool _pageVisible = true;
    private CancellationTokenSource? _pollCts;
    private Task? _pollTask;
    private long _lastIndex = -1;

    /// <summary>轮询到比上次更新的状态时触发（在后台线程上）。</summary>
    public event Action<TerracottaSnapshot>? StateChanged;

    /// <summary>连续请求失败、组件疑似退出时触发（在后台线程上）。</summary>
    public event Action<string>? ComponentExited;

    public bool IsReady => _ready;

    /// <summary>组件文件（exe 与 VCRUNTIME140.DLL）是否已在本地完整存在，可用于跳过下载准备界面。</summary>
    public static bool IsComponentInstalled
    {
        get
        {
            try
            {
                var exe = new FileInfo(ExecutablePath);
                var dll = new FileInfo(VcruntimePath);
                return exe.Exists && exe.Length == ExeSize && dll.Exists && dll.Length == VcruntimeSize;
            }
            catch
            {
                return false;
            }
        }
    }

    public void SetPageVisible(bool visible)
    {
        _pageVisible = visible;
        if (visible) _wake.Wake();
    }

    /// <summary>页面重新可见时请求立刻刷新一次。</summary>
    public void RequestRefresh() => _wake.Wake();

    /// <summary>
    /// 确保组件已下载、校验并启动，且本地接口可用。进度为 0-100。
    /// </summary>
    public async Task EnsureStartedAsync(IProgress<double>? progress = null, CancellationToken ct = default)
    {
        await _startGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_ready && _api != null)
            {
                progress?.Report(100);
                return;
            }

            _lastIndex = -1;
            progress?.Report(0);

            await EnsureComponentAsync(progress, ct).ConfigureAwait(false);

            int port;
            if (TryReadLockPort(out int lockPort) && await IsMetaAliveAsync(lockPort, ct).ConfigureAwait(false))
            {
                port = lockPort;
                _reused = true;
                _process = null;
            }
            else
            {
                port = await LaunchAndWaitAsync(ct).ConfigureAwait(false);
                _reused = false;
            }

            string? version = await ReadMetaVersionAsync(port, ct).ConfigureAwait(false);
            if (!string.Equals(version, Version, StringComparison.OrdinalIgnoreCase))
            {
                if (!_reused) KillProcessTree(_process);
                throw new TerracottaException("联机组件版本不匹配，请重试。");
            }

            _api = new HttpClient
            {
                BaseAddress = new Uri($"http://127.0.0.1:{port}/"),
                Timeout = TimeSpan.FromSeconds(5)
            };
            _ready = true;
            progress?.Report(100);
            StartPolling();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (TerracottaException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new TerracottaException("联机组件启动失败，请重试。", ex);
        }
        finally
        {
            _startGate.Release();
        }
    }

    public Task CreateRoomAsync(string player, CancellationToken ct = default)
        => SendAsync($"/state/scanning?player={Uri.EscapeDataString(player)}", ct);

    public Task JoinRoomAsync(string roomCode, string player, CancellationToken ct = default)
        => SendAsync(
            $"/state/guesting?room={Uri.EscapeDataString(NormalizeRoomCode(roomCode))}" +
            $"&player={Uri.EscapeDataString(player)}", ct);

    public Task BackToIdleAsync(CancellationToken ct = default) => SendAsync("/state/ide", ct);

    public static string NormalizeRoomCode(string? code)
        => (code ?? "").Trim().ToUpperInvariant();

    #region 下载与校验

    private static async Task EnsureComponentAsync(IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(InstallDirectory);

        if (await IsFileValidAsync(ExecutablePath, ExeSize, ExeSha256, ct).ConfigureAwait(false))
        {
            var dll = new FileInfo(VcruntimePath);
            if (dll.Exists && dll.Length == VcruntimeSize)
            {
                progress?.Report(80);
                TryDelete(PackagePath);
                TryDelete(PackagePath + ".part");
                return;
            }
        }

        TryDelete(PackagePath);
        TryDelete(PackagePath + ".part");

        Exception? lastError = null;
        foreach (string url in new[] { GiteeUrl, GitHubUrl })
        {
            try
            {
                await DownloadPackageAsync(url, PackagePath + ".part", progress, ct).ConfigureAwait(false);
                string hash = await ComputeSha256Async(PackagePath + ".part", ct).ConfigureAwait(false);
                if (!string.Equals(hash, PackageSha256, StringComparison.OrdinalIgnoreCase))
                    throw new TerracottaException("联机组件校验失败，请重试。");

                progress?.Report(88);
                await ExtractPackageAsync(PackagePath + ".part", ct).ConfigureAwait(false);

                if (!await IsFileValidAsync(ExecutablePath, ExeSize, ExeSha256, ct).ConfigureAwait(false))
                    throw new TerracottaException("联机组件校验失败，请重试。");

                var dll = new FileInfo(VcruntimePath);
                if (!dll.Exists || dll.Length != VcruntimeSize)
                    throw new TerracottaException("联机组件解压失败，请重试。");

                progress?.Report(96);
                TryDelete(PackagePath + ".part");
                TryDelete(PackagePath);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (TerracottaException ex)
            {
                lastError = ex;
            }
            catch (OperationCanceledException ex)
            {
                // HttpClient 超时也表现为取消；继续尝试下一个下载源。
                lastError = ex;
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        TryDelete(PackagePath + ".part");
        TryDelete(PackagePath);
        throw new TerracottaException("联机组件下载失败，请检查网络后重试。", lastError!);
    }

    private static async Task DownloadPackageAsync(
        string url, string partPath, IProgress<double>? progress, CancellationToken ct)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await client
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
            throw new TerracottaException("联机组件下载失败，请检查网络后重试。");

        long? total = response.Content.Headers.ContentLength;
        await using Stream input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var output = new FileStream(
            partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        byte[] buffer = new byte[81920];
        long received = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            received += read;
            if (total is > 0)
            {
                // 下载占准备阶段的 0-84%，解压与启动占剩余部分。
                double percent = Math.Min(84, received * 84.0 / total.Value);
                progress?.Report(percent);
            }
        }

        if (received == 0)
            throw new TerracottaException("联机组件下载失败，请检查网络后重试。");
        if (received != PackageSize)
        {
            // 大小不对也交给哈希校验给出统一提示，这里只记录一个明确异常。
            throw new TerracottaException("联机组件校验失败，请重试。");
        }
    }

    private static async Task ExtractPackageAsync(string packagePath, CancellationToken ct)
    {
        Directory.CreateDirectory(InstallDirectory);
        await using var file = File.OpenRead(packagePath);
        await using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new TarReader(gzip);

        bool foundExe = false;
        bool foundDll = false;
        while (await reader.GetNextEntryAsync(cancellationToken: ct).ConfigureAwait(false) is { } entry)
        {
            string fileName = Path.GetFileName(entry.Name);
            if (string.Equals(fileName, ExeName, StringComparison.OrdinalIgnoreCase))
            {
                await WriteEntryAsync(entry, ExecutablePath, ct).ConfigureAwait(false);
                foundExe = true;
            }
            else if (string.Equals(fileName, VcruntimeName, StringComparison.OrdinalIgnoreCase))
            {
                await WriteEntryAsync(entry, VcruntimePath, ct).ConfigureAwait(false);
                foundDll = true;
            }

            if (foundExe && foundDll) break;
        }

        if (!foundExe || !foundDll)
            throw new TerracottaException("联机组件解压失败，请重试。");
    }

    private static async Task WriteEntryAsync(TarEntry entry, string destination, CancellationToken ct)
    {
        if (entry.DataStream == null)
            throw new TerracottaException("联机组件解压失败，请重试。");

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string temp = destination + ".tmp";
        try
        {
            await using (var output = new FileStream(
                temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await entry.DataStream.CopyToAsync(output, ct).ConfigureAwait(false);
            }
            File.Move(temp, destination, overwrite: true);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private static async Task<bool> IsFileValidAsync(
        string path, long expectedSize, string expectedHash, CancellationToken ct)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != expectedSize) return false;
            string hash = await ComputeSha256Async(path, ct).ConfigureAwait(false);
            return string.Equals(hash, expectedHash, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
        }
    }

    #endregion

    #region 启动与端口

    private static bool TryReadLockPort(out int port)
    {
        port = 0;
        try
        {
            if (!File.Exists(LockFile)) return false;
            byte[] data = File.ReadAllBytes(LockFile);
            if (data.Length < 2) return false;
            port = (data[0] << 8) | data[1];
            return port > 0;
        }
        catch
        {
            return false;
        }
    }

    private static int TryReadPortFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return 0;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return 0;
            if (!doc.RootElement.TryGetProperty("port", out var value)) return 0;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int port))
                return port > 0 ? port : 0;
            if (value.ValueKind == JsonValueKind.String &&
                int.TryParse(value.GetString(), out port))
                return port > 0 ? port : 0;
        }
        catch
        {
        }
        return 0;
    }

    private static async Task<bool> IsMetaAliveAsync(int port, CancellationToken ct)
    {
        return await ReadMetaVersionAsync(port, ct).ConfigureAwait(false) != null;
    }

    private static async Task<string?> ReadMetaVersionAsync(int port, CancellationToken ct)
    {
        if (port <= 0) return null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
                using var response = await client
                    .GetAsync($"http://127.0.0.1:{port}/meta", ct)
                    .ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                        doc.RootElement.TryGetProperty("version", out var value) &&
                        value.ValueKind == JsonValueKind.String)
                    {
                        return value.GetString();
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
            }

            if (attempt < 2) await Task.Delay(300, ct).ConfigureAwait(false);
        }
        return null;
    }

    private async Task<int> LaunchAndWaitAsync(CancellationToken ct)
    {
        TryDelete(PortFile);
        TryDelete(PortFile + ".tmp");
        TryDelete(LogFile);

        // 组件要求这个目录已存在（它自己创建时会直接失败退出），必须提前建好。
        Directory.CreateDirectory(TempDirectory);

        var startInfo = new ProcessStartInfo
        {
            FileName = ExecutablePath,
            // 0.4.2 的 --hmcl 引导进程只等 8 秒端口文件，而组件首次取得全局锁约需 10 秒，
            // 引导进程必然在拿到端口前崩溃。--hmcl2 是它内部实际使用的工作模式，
            // 直接启动可以避开这段必然失败的等待，并同样写出 port.json。
            Arguments = $"--hmcl2 \"{PortFile}\"",
            WorkingDirectory = InstallDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        try
        {
            _process = Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            throw new TerracottaException("联机组件启动失败，请重试。", ex);
        }

        if (_process == null)
            throw new TerracottaException("联机组件启动失败，请重试。");

        // 组件在无控制台时会把日志写到标准输出，必须持续读走，避免缓冲区被写满。
        _ = DrainAsync(_process.StandardOutput);
        _ = DrainAsync(_process.StandardError);

        // 取得全局锁要等约 10 秒，首次启动再叠加解压 easytier 的时间，留足 30 秒。
        for (int i = 0; i < 300; i++)
        {
            ct.ThrowIfCancellationRequested();
            int port = TryReadPortFile(PortFile);
            if (port > 0) return port;
            await Task.Delay(100, ct).ConfigureAwait(false);
        }

        if (TryReadLockPort(out int fallback) &&
            await IsMetaAliveAsync(fallback, ct).ConfigureAwait(false))
            return fallback;

        KillProcessTree(_process);
        throw new TerracottaException("联机组件启动超时，请重试。");
    }

    private static async Task DrainAsync(StreamReader reader)
    {
        while (true)
        {
            string? line;
            try
            {
                line = await reader.ReadLineAsync().ConfigureAwait(false);
            }
            catch
            {
                break;
            }
            if (line == null) break;
            try
            {
                // 诊断日志只落盘，不进入界面，用于排查组件自身的启动问题。
                File.AppendAllText(LogFile, line + Environment.NewLine);
            }
            catch
            {
            }
        }
    }

    #endregion

    #region 状态轮询

    private void StartPolling()
    {
        lock (_sync)
        {
            if (_pollTask is { IsCompleted: false }) return;
            _pollCts = new CancellationTokenSource();
            var token = _pollCts.Token;
            _pollTask = Task.Run(() => PollLoopAsync(token), token);
        }
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        int failures = 0;
        while (!ct.IsCancellationRequested)
        {
            if (_ready && _api != null)
            {
                try
                {
                    string json = await _api.GetStringAsync("/state", ct).ConfigureAwait(false);
                    failures = 0;
                    var snapshot = TerracottaSnapshot.Parse(json);
                    if (snapshot.Index > _lastIndex)
                    {
                        _lastIndex = snapshot.Index;
                        try
                        {
                            StateChanged?.Invoke(snapshot);
                        }
                        catch
                        {
                        }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    failures++;
                    if (failures >= 5)
                    {
                        OnComponentExited();
                        break;
                    }
                }
            }

            try
            {
                Task wake;
                lock (_sync) wake = _wake.Task;
                int delay = _pageVisible ? 500 : 15000;
                await Task.WhenAny(Task.Delay(delay, ct), wake).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void OnComponentExited()
    {
        if (!_ready) return;
        _ready = false;
        var api = _api;
        _api = null;
        try
        {
            api?.Dispose();
        }
        catch
        {
        }
        try
        {
            ComponentExited?.Invoke("联机组件已退出，请重试。");
        }
        catch
        {
        }
    }

    #endregion

    #region 请求与关闭

    private async Task SendAsync(string relative, CancellationToken ct)
    {
        HttpClient? api = _api;
        if (api == null)
            throw new TerracottaException("联机组件尚未准备好，请稍后重试。");

        try
        {
            using var response = await api.GetAsync(relative, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new TerracottaException("联机请求失败，请重试。");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException)
        {
            throw new TerracottaException("联机请求超时，请重试。");
        }
        catch (TerracottaException)
        {
            throw;
        }
        catch
        {
            throw new TerracottaException("联机请求失败，请检查联机组件是否正常运行。");
        }
    }

    /// <summary>
    /// 应用退出时调用。自己启动的实例会先请求安静退出再结束进程；
    /// 复用他人实例时只让它回到待机状态。同步执行，最多约 2 秒。
    /// </summary>
    public void Shutdown()
    {
        try
        {
            _pollCts?.Cancel();
        }
        catch
        {
        }

        HttpClient? api;
        Process? process;
        bool own;
        lock (_sync)
        {
            api = _api;
            process = _process;
            own = !_reused && process != null;
        }

        _ready = false;
        _api = null;

        if (api != null)
        {
            try
            {
                using var cts = new CancellationTokenSource(
                    TimeSpan.FromSeconds(own ? 2 : 1));
                string path = own ? "/panic?peaceful=true" : "/state/ide";
                using var request = new HttpRequestMessage(HttpMethod.Get, path);
                using var response = api.Send(
                    request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            }
            catch (HttpRequestException)
            {
                // 对端直接断开连接，同样说明退出请求已经送达。
            }
            catch
            {
            }
        }

        if (own) KillProcessTree(process);

        try
        {
            api?.Dispose();
        }
        catch
        {
        }
    }

    private static void KillProcessTree(Process? process)
    {
        // 组件会在临时目录里释放 easytier 工作进程，它们不在我们的进程树里，
        // 需要按路径一并结束；再短暂复查几轮，避免刚退出就又被拉起。
        for (int pass = 0; pass < 3; pass++)
        {
            bool killed = KillProcessesOnce(process);
            if (!killed) break;
            if (pass < 2) Thread.Sleep(200);
        }
    }

    private static bool KillProcessesOnce(Process? process)
    {
        bool killed = false;

        try
        {
            if (process is { HasExited: false })
            {
                process.Kill(entireProcessTree: true);
                killed = true;
            }
        }
        catch
        {
        }

        // 引导进程会先退出，真正的工作进程按可执行文件路径再找一遍。
        try
        {
            foreach (var item in Process.GetProcessesByName(
                         Path.GetFileNameWithoutExtension(ExeName)))
            {
                try
                {
                    if (!string.Equals(item.MainModule?.FileName, ExecutablePath,
                            StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (item.HasExited) continue;
                    item.Kill(entireProcessTree: true);
                    killed = true;
                }
                catch
                {
                }
                finally
                {
                    item.Dispose();
                }
            }
        }
        catch
        {
        }

        foreach (string name in new[] { "easytier-core", "easytier" })
        {
            try
            {
                foreach (var item in Process.GetProcessesByName(name))
                {
                    try
                    {
                        string? fileName = item.MainModule?.FileName;
                        if (fileName == null || !fileName.StartsWith(
                                TempDirectory, StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (item.HasExited) continue;
                        item.Kill(entireProcessTree: true);
                        killed = true;
                    }
                    catch
                    {
                    }
                    finally
                    {
                        item.Dispose();
                    }
                }
            }
            catch
            {
            }
        }

        return killed;
    }

    public void Dispose()
    {
        Shutdown();
        _startGate.Dispose();
        _wake.Dispose();
    }

    /// <summary>可被页面切回立刻唤醒的等待器。</summary>
    private sealed class DispatcherWake : IDisposable
    {
        private TaskCompletionSource _source =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Task
        {
            get
            {
                lock (this)
                    return _source.Task;
            }
        }

        public void Wake()
        {
            TaskCompletionSource old;
            lock (this)
            {
                old = _source;
                _source = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
            }
            old.TrySetResult();
        }

        public void Dispose() => Wake();
    }

    #endregion
}
