using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace wpfhw.Services;

/// <summary>
/// 进程内 CLI（原 native CLI 的 C# 实现）。带参数启动时不创建任何 WPF 窗口，
/// 结果写到父进程控制台 / 新分配的控制台 / 已重定向的标准输出。
/// 退出码：0 成功，1 运行失败，2 用法错误。
/// </summary>
internal static class CliRunner
{
    private const int ExitSuccess = 0;
    private const int ExitFailure = 1;
    private const int ExitUsage = 2;

    public static int Run(string[] args) => RunAsync(args).GetAwaiter().GetResult();

    public static async Task<int> RunAsync(string[] args)
    {
        CliConsole.Open();
        try
        {
            // 复用主程序的服务容器：HttpClient（系统代理/TLS/HTTP2 配置）与下载引擎
            // 都与 GUI 保持一致，CLI 不再自己 new HttpClient。
            AppServices.Initialize();
            return await RunCoreAsync(args).ConfigureAwait(false);
        }
        catch (CliUsageException ex)
        {
            WriteError(ex.Message);
            WriteError(UsageText);
            return ExitUsage;
        }
        catch (ModrinthCliException ex)
        {
            WriteError(ex.Message);
            return ExitFailure;
        }
        catch (Exception ex)
        {
            AppStorage.Log($"cli: unhandled error: {ex}");
            WriteError($"error: {ex.Message}");
            return ExitFailure;
        }
        finally
        {
            CliConsole.Flush();
        }
    }

    private static async Task<int> RunCoreAsync(string[] args)
    {
        if (args.Length == 0)
        {
            WriteLine(UsageText);
            return ExitSuccess;
        }

        string command = args[0];
        switch (command)
        {
            case "help":
            case "--help":
            case "-h":
                WriteLine(UsageText);
                return ExitSuccess;

            case "version":
            case "--version":
            case "-v":
                WriteLine($"Wpfhw {GetVersion()}");
                return ExitSuccess;

            case "search":
                return await SearchAsync(args).ConfigureAwait(false);

            case "info":
                return await InfoAsync(args).ConfigureAwait(false);

            case "versions":
                return await VersionsAsync(args).ConfigureAwait(false);

            case "download":
                return await DownloadAsync(args).ConfigureAwait(false);

            default:
                throw new CliUsageException($"unknown command: {command}");
        }
    }

    private static async Task<int> SearchAsync(string[] args)
    {
        int limit = ParseLimit(args, 1, fallback: 5);
        string keyword = CollectPositional(args, 1);
        if (string.IsNullOrWhiteSpace(keyword))
        {
            throw new CliUsageException("missing keyword");
        }

        var client = new ModrinthCliClient(AppServices.Http);
        IReadOnlyList<ModSearchHit> hits = await client
            .SearchAsync(keyword, limit, "downloads", CancellationToken.None)
            .ConfigureAwait(false);

        if (hits.Count == 0)
        {
            WriteLine("no results");
            return ExitSuccess;
        }

        for (int i = 0; i < hits.Count; i++)
        {
            ModSearchHit hit = hits[i];
            string slug = string.IsNullOrWhiteSpace(hit.Slug) ? string.Empty : $"  [{hit.Slug}]";
            WriteLine($"{i + 1}. {hit.Title}{slug}  " +
                      $"downloads={FormatDownloads(hit.Downloads)} ({hit.Downloads})");
        }

        return ExitSuccess;
    }

    private static async Task<int> InfoAsync(string[] args)
    {
        string name = CollectPositional(args, 1);
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new CliUsageException("missing project name");
        }

        var client = new ModrinthCliClient(AppServices.Http);
        string project = await ResolveProjectAsync(client, name).ConfigureAwait(false);
        ModrinthProjectInfo info = await client
            .GetProjectAsync(project, CancellationToken.None)
            .ConfigureAwait(false);

        WriteLine($"title: {(string.IsNullOrWhiteSpace(info.Title) ? project : info.Title)}");
        WriteLine($"slug: {(string.IsNullOrWhiteSpace(info.Slug) ? project : info.Slug)}");
        WriteLine($"type: {info.ProjectType}");
        WriteLine($"downloads: {FormatDownloads(info.Downloads)} ({info.Downloads})");
        if (!string.IsNullOrWhiteSpace(info.Description))
        {
            WriteLine("description:");
            WriteLine(info.Description);
        }

        return ExitSuccess;
    }

    private static async Task<int> VersionsAsync(string[] args)
    {
        int limit = ParseLimit(args, 1, fallback: 10);
        string name = CollectPositional(args, 1);
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new CliUsageException("missing project name");
        }

        var client = new ModrinthCliClient(AppServices.Http);
        string project = await ResolveProjectAsync(client, name).ConfigureAwait(false);
        IReadOnlyList<ModrinthCliVersion> versions = await client
            .GetVersionsAsync(project, CancellationToken.None)
            .ConfigureAwait(false);

        if (versions.Count == 0)
        {
            WriteLine("no versions");
            return ExitSuccess;
        }

        int shown = Math.Min(limit, versions.Count);
        WriteLine($"project: {project} ({versions.Count} versions)");
        for (int i = 0; i < shown; i++)
        {
            ModrinthCliVersion version = versions[i];
            WriteLine($"{i + 1}. {version.VersionNumber}  [{version.VersionType}]  " +
                      $"{FormatDate(version.DatePublished)}");
        }

        if (shown < versions.Count)
        {
            WriteLine($"... {versions.Count - shown} more");
        }

        return ExitSuccess;
    }

    private static async Task<int> DownloadAsync(string[] args)
    {
        string? requestedDir = null;
        var nameParts = new List<string>();
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--dir")
            {
                if (i + 1 >= args.Length)
                {
                    throw new CliUsageException("--dir requires a directory");
                }

                requestedDir = args[++i];
                continue;
            }

            nameParts.Add(args[i]);
        }

        string name = string.Join(' ', nameParts).Trim();
        if (name.Length == 0)
        {
            throw new CliUsageException("missing project name");
        }

        var client = new ModrinthCliClient(AppServices.Http);
        string project = await ResolveProjectAsync(client, name).ConfigureAwait(false);
        WriteLine($"using project: {project}");

        IReadOnlyList<ModrinthCliVersion> versions = await client
            .GetVersionsAsync(project, CancellationToken.None)
            .ConfigureAwait(false);
        (ModrinthCliVersion? version, ModFile? file) = PickLatestFile(versions);
        if (version is null || file is null || string.IsNullOrWhiteSpace(file.Url) ||
            string.IsNullOrWhiteSpace(file.FileName))
        {
            throw new ModrinthCliException($"no downloadable file for {project}");
        }

        if (!file.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            throw new ModrinthCliException("refusing non-https download url");
        }

        string saveDir = string.IsNullOrWhiteSpace(requestedDir)
            ? ResolveDefaultDownloadDirectory()
            : Path.GetFullPath(requestedDir);

        try
        {
            Directory.CreateDirectory(saveDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            throw new ModrinthCliException($"cannot create save directory: {saveDir} ({ex.Message})");
        }

        string fileName = SafeFileName(file.FileName);
        string savePath = Path.Combine(saveDir, fileName);
        string versionText = string.IsNullOrWhiteSpace(version.VersionNumber)
            ? "?"
            : version.VersionNumber;
        WriteLine($"latest version: {versionText}");
        WriteLine($"downloading {fileName} ...");

        try
        {
            // 复用 GUI 同一套下载引擎：断点续传、镜像重试、大小/SHA-1 校验都在 EnsureFileAsync 里。
            string finalPath = await AppServices.Downloads
                .EnsureFileAsync(new[] { file.Url }, savePath, file.Size, file.Sha1,
                    CancellationToken.None)
                .ConfigureAwait(false);
            WriteLine($"saved: {finalPath}");
        }
        catch (Exception ex) when (ex is not ModrinthCliException and not CliUsageException)
        {
            throw new ModrinthCliException($"download failed: {ex.Message}");
        }

        return ExitSuccess;
    }

    private static async Task<string> ResolveProjectAsync(ModrinthCliClient client, string name)
    {
        string? project = await client.ResolveProjectAsync(name, CancellationToken.None)
            .ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(project)
            ? throw new ModrinthCliException($"project not found: {name}")
            : project;
    }

    private static (ModrinthCliVersion? Version, ModFile? File) PickLatestFile(
        IReadOnlyList<ModrinthCliVersion> versions)
    {
        if (versions.Count == 0)
        {
            return (null, null);
        }

        ModrinthCliVersion latest = versions[0];
        for (int i = 1; i < versions.Count; i++)
        {
            if ((versions[i].DatePublished ?? DateTimeOffset.MinValue) >
                (latest.DatePublished ?? DateTimeOffset.MinValue))
            {
                latest = versions[i];
            }
        }

        ModFile? file = latest.Files.FirstOrDefault(item => item.IsPrimary)
                        ?? latest.Files.FirstOrDefault();
        return (latest, file);
    }

    private static string ResolveDefaultDownloadDirectory()
    {
        // 与 native CLI 一致：桌面 → 下载 → TEMP，哪个能写就用哪个。
        string? desktop = GetKnownFolder(FolderDesktop);
        if (TryUseDirectory(desktop, out string desktopPath))
        {
            return desktopPath;
        }

        string? downloads = GetKnownFolder(FolderDownloads);
        if (TryUseDirectory(downloads, out string downloadsPath))
        {
            return downloadsPath;
        }

        try
        {
            string temp = Path.GetTempPath();
            if (!string.IsNullOrWhiteSpace(temp))
            {
                Directory.CreateDirectory(temp);
                return temp;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or ArgumentException)
        {
        }

        throw new ModrinthCliException("cannot resolve save directory");
    }

    private static bool TryUseDirectory(string? path, out string resolved)
    {
        resolved = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            Directory.CreateDirectory(path);
            resolved = path;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static string? GetKnownFolder(Guid id)
    {
        IntPtr buffer = IntPtr.Zero;
        try
        {
            Guid folder = id;
            if (SHGetKnownFolderPath(ref folder, 0, IntPtr.Zero, out buffer) != 0 ||
                buffer == IntPtr.Zero)
            {
                return null;
            }

            return Marshal.PtrToStringUni(buffer);
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(buffer);
            }
        }
    }

    /// <summary>过滤 Windows 文件名非法字符，去掉首尾点/空格，超长截断到 180 字符。</summary>
    private static string SafeFileName(string name)
    {
        var builder = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            if (c is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|' or '\0')
            {
                continue;
            }

            builder.Append(c);
        }

        string result = builder.ToString().TrimStart('.', ' ').TrimEnd(' ', '.');
        if (result.Length == 0)
        {
            return "download.bin";
        }

        return result.Length > 180 ? result[..180] : result;
    }

    private static int ParseLimit(string[] args, int start, int fallback)
    {
        for (int i = start; i < args.Length; i++)
        {
            if (args[i] != "--limit")
            {
                continue;
            }

            if (i + 1 >= args.Length)
            {
                throw new CliUsageException("--limit requires a value");
            }

            if (!int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out int value))
            {
                throw new CliUsageException($"invalid --limit value: {args[i + 1]}");
            }

            return Math.Clamp(value, 1, 50);
        }

        return fallback;
    }

    /// <summary>把参数里的位置参数拼回一个名字（保留空格），跳过 --limit 及其值。</summary>
    private static string CollectPositional(string[] args, int start)
    {
        var parts = new List<string>();
        for (int i = start; i < args.Length; i++)
        {
            if (args[i] == "--limit")
            {
                i++;
                continue;
            }

            parts.Add(args[i]);
        }

        return string.Join(' ', parts).Trim();
    }

    private static string FormatDownloads(long count)
    {
        if (count >= 100_000_000)
        {
            return (count / 100_000_000.0).ToString("F1", CultureInfo.InvariantCulture) + "亿";
        }

        if (count >= 10_000)
        {
            return (count / 10_000.0).ToString("F1", CultureInfo.InvariantCulture) + "万";
        }

        if (count >= 1_000)
        {
            return (count / 1_000.0).ToString("F1", CultureInfo.InvariantCulture) + "千";
        }

        return count.ToString(CultureInfo.InvariantCulture);
    }

    private static string FormatDate(DateTimeOffset? date)
        => date?.ToUniversalTime()
               .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
           ?? string.Empty;

    private static string GetVersion()
    {
        Version? version = typeof(App).Assembly.GetName().Version;
        return version is null ? "1.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
    }

    private static string UsageText =>
        $"Wpfhw {GetVersion()}\n" +
        "Usage:\n" +
        "  Wpfhw.exe\n" +
        "  Wpfhw.exe help | version\n" +
        "  Wpfhw.exe search <keyword> [--limit N]\n" +
        "  Wpfhw.exe info <project>\n" +
        "  Wpfhw.exe versions <project> [--limit N]\n" +
        "  Wpfhw.exe download <project> [--dir <directory>]";

    private static void WriteLine(string text) => CliConsole.WriteLine(text);

    private static void WriteError(string text) => CliConsole.WriteLineError(text);

    private static readonly Guid FolderDesktop =
        new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641");

    private static readonly Guid FolderDownloads =
        new("374DE290-123F-4565-9164-39C4925E467B");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(
        ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    private sealed class CliUsageException : Exception
    {
        public CliUsageException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// 控制台接入：GUI 子进程没有自己的控制台，优先附着到父进程控制台；
    /// 没有父控制台且输出没有被重定向时新建一个。重定向（管道/文件）时直接复用继承的句柄。
    /// </summary>
    private static class CliConsole
    {
        private const uint AttachParentProcess = 0xFFFFFFFF;
        private const int StdOutputHandle = -11;
        private const int StdErrorHandle = -12;

        private static bool _initialized;
        private static TextWriter? _stdout;
        private static TextWriter? _stderr;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AllocConsole();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int nStdHandle);

        public static void Open()
        {
            if (_initialized)
            {
                return;
            }

            _initialized = true;
            try
            {
                if (!AttachConsole(AttachParentProcess) && !HasRedirectedOutput())
                {
                    _ = AllocConsole();
                }

                var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
                try
                {
                    Console.OutputEncoding = utf8;
                }
                catch (IOException)
                {
                }
                catch (PlatformNotSupportedException)
                {
                }

                _stdout = new StreamWriter(Console.OpenStandardOutput(), utf8)
                {
                    AutoFlush = true
                };
                _stderr = new StreamWriter(Console.OpenStandardError(), utf8)
                {
                    AutoFlush = true
                };
                Console.SetOut(_stdout);
                Console.SetError(_stderr);
            }
            catch
            {
                // 控制台不可用不影响退出码；GUI 启动路径根本不会走到这里。
            }
        }

        public static void WriteLine(string text) => Write(Console.Out, text);

        public static void WriteLineError(string text) => Write(Console.Error, text);

        public static void Flush()
        {
            try
            {
                _stdout?.Flush();
            }
            catch (IOException)
            {
            }

            try
            {
                _stderr?.Flush();
            }
            catch (IOException)
            {
            }
        }

        private static void Write(TextWriter writer, string text)
        {
            try
            {
                writer.WriteLine(text);
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private static bool HasRedirectedOutput()
        {
            IntPtr stdout = GetStdHandle(StdOutputHandle);
            IntPtr stderr = GetStdHandle(StdErrorHandle);
            return IsValidHandle(stdout) || IsValidHandle(stderr);
        }

        private static bool IsValidHandle(IntPtr handle)
            => handle != IntPtr.Zero && handle != new IntPtr(-1);
    }
}
