using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;

namespace wpfhw.Services;

public static class AppServices
{
    private static bool _initialized;

    public static AppSettings Settings { get; private set; } = null!;
    public static HttpClient Http { get; private set; } = null!;
    public static HttpClient DownloadHttp { get; private set; } = null!;
    public static InstanceStore Instances { get; private set; } = null!;
    public static TaskCenter Tasks { get; private set; } = null!;
    public static DownloadService Downloads { get; private set; } = null!;
    public static MinecraftVersionService Versions { get; private set; } = null!;
    public static MicrosoftAuthService Auth { get; private set; } = null!;
    public static LaunchService Launcher { get; private set; } = null!;
    public static RunningGames Running { get; private set; } = null!;
    public static ModpackInstaller Modpacks { get; private set; } = null!;
    public static TerracottaService Terracotta { get; private set; } = null!;

    /// <summary>这些入口由主窗口在初始化时接上，页面只负责调用。</summary>
    public static Action? OpenInstancePicker { get; set; }
    public static Action<GameInstance, bool>? OpenInstanceSettings { get; set; }
    public static Action<string>? GoDownload { get; set; }
    public static Action? OpenTasks { get; set; }

    /// <summary>
    /// 判断异常是否是「调用方主动取消」。HttpClient.Timeout 到期同样抛
    /// OperationCanceledException，若要区分这两者，应使用传入的 token 判断，
    /// 而不是异常类型本身。见 <see cref="IsCallerCancellation"/>。
    /// </summary>
    public static bool IsCallerCancellation(Exception ex, CancellationToken token)
        => ex is OperationCanceledException && token.IsCancellationRequested;

    /// <summary>
    /// 带超时的 HTTP 请求（供非下载场景使用），超时统一转成 <see cref="TimeoutException"/>，
    /// 这样上层就不会把「超时」误判成「用户取消」。
    /// </summary>
    public static async Task<HttpResponseMessage> SendWithTimeoutAsync(
        HttpClient client, HttpRequestMessage request, TimeSpan timeout, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            return await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"请求超时（{timeout.TotalSeconds:F0} 秒）：{request.RequestUri}", 
                new OperationCanceledException());
        }
    }

    public static void Initialize()
    {
        if (_initialized) return;

        AppStorage.Initialize();
        Settings = AppSettings.Load();

        Http = CreateHttpClient(TimeSpan.FromSeconds(30));
        Http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Wpfhw/1.0 (https://github.com/HW-Community/Wpfhw)");

        DownloadHttp = CreateHttpClient(Timeout.InfiniteTimeSpan);
        DownloadHttp.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Wpfhw/1.0 (https://github.com/HW-Community/Wpfhw)");

        Instances = new InstanceStore(Settings);
        Tasks = new TaskCenter();
        Downloads = new DownloadService(DownloadHttp, Settings.MaxDownloadThreads, Tasks);
        Versions = new MinecraftVersionService(DownloadHttp, Settings, Downloads);
        Auth = new MicrosoftAuthService(Http);
        Launcher = new LaunchService(Settings, Versions);
        Running = new RunningGames();
        Modpacks = new ModpackInstaller();
        Terracotta = new TerracottaService();

        Instances.Load();
        _initialized = true;
    }

    /// <summary>页面离开后由主窗口补绑运行中游戏的 UI 线程。</summary>
    public static void BindDispatcher(System.Windows.Threading.Dispatcher dispatcher)
    {
        Tasks.BindDispatcher(dispatcher);
        Running.BindDispatcher(dispatcher);
    }

    private static HttpClient CreateHttpClient(TimeSpan timeout)
    {
        // 使用 .NET 默认的连接/代理/TLS 行为，避免自己实现 ConnectCallback 时
        // 绕过系统代理，导致部分网络环境下所有下载都连不上。
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            MaxConnectionsPerServer = 64,
            EnableMultipleHttp2Connections = true
        };
        return new HttpClient(handler)
        {
            Timeout = timeout,
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
    }
}
