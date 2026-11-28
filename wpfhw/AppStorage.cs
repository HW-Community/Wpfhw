using System.Diagnostics;
using System.IO;

namespace wpfhw;

public static class AppStorage
{
    public static string RootDirectory { get; private set; } = "";
    public static string MinecraftDirectory { get; private set; } = "";
    public static string SettingsFile { get; private set; } = "";
    public static string CacheDirectory { get; private set; } = "";
    public static string IconCacheDirectory { get; private set; } = "";

    private static string _preferredLogFile = "";

    /// <summary>
    /// 日志文件的实际落盘位置：写成功后就是真正写入的文件（首选路径写不了时会回退），
    /// 还没写过日志时返回首选路径。提示用户“日志在哪”时不要用 PreferredLogFile。
    /// </summary>
    public static string LogFile => LastLogPath ?? _preferredLogFile;

    /// <summary>首选日志路径（LocalAppData\Wpfhw\app.log）。</summary>
    public static string PreferredLogFile => _preferredLogFile;

    /// <summary>
    /// 程序所在目录不可写（例如从只读的压缩包临时目录、只读介质或受策略限制的目录启动）时，
    /// 数据目录会退回到 LocalAppData，而不是让整个程序在启动期静默退出。
    /// </summary>
    public static bool UsingFallbackRoot { get; private set; }

    /// <summary>最近一次日志写入失败的原因；为空表示日志可以正常写入。</summary>
    public static string? LastLogError { get; private set; }

    /// <summary>最近一次实际写入成功的日志文件路径（可能不是 LogFile，例如回退到程序目录或 TEMP）。</summary>
    public static string? LastLogPath { get; private set; }

    /// <summary>
    /// exe 真正所在的目录。单文件发布时 AppContext.BaseDirectory 指向
    /// %TEMP% 里的自解压临时目录（退出即删），用它存数据会导致设置/实例每次启动都丢失，
    /// 所以这里统一取进程真实路径所在目录。
    /// </summary>
    public static string ProgramDirectory { get; } = ResolveProgramDirectory();

    private static string ResolveProgramDirectory()
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath))
            {
                string? exeDir = Path.GetDirectoryName(exePath);
                string exeName = Path.GetFileNameWithoutExtension(exePath);
                // 用 "dotnet wpfhw.dll" 调试运行时，程序目录仍是输出目录。
                if (!string.IsNullOrEmpty(exeDir) &&
                    !string.Equals(exeName, "dotnet", StringComparison.OrdinalIgnoreCase))
                {
                    return exeDir;
                }
            }
        }
        catch
        {
        }

        return AppContext.BaseDirectory;
    }

    private static readonly List<string> LogPaths = new();
    private static string? _pendingWarning;
    private static bool _initialized;
    private static bool _initializing;

    public static void Initialize()
    {
        if (_initialized) return;

        string baseDirectory = ProgramDirectory;
        string portableRoot = Path.Combine(baseDirectory, ".wpfhw");
        string portableMinecraft = Path.Combine(baseDirectory, ".minecraft");

        string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string fallbackRoot = string.IsNullOrEmpty(localApp)
            ? Path.Combine(Path.GetTempPath(), "Wpfhw", "data")
            : Path.Combine(localApp, "Wpfhw", "data");

        _initializing = true;
        try
        {
            UsingFallbackRoot = !TryPreparePortable(portableRoot, portableMinecraft);

            RootDirectory = UsingFallbackRoot ? fallbackRoot : portableRoot;
            MinecraftDirectory = UsingFallbackRoot
                ? Path.Combine(fallbackRoot, ".minecraft")
                : portableMinecraft;
            SettingsFile = Path.Combine(RootDirectory, "settings.json");
            CacheDirectory = Path.Combine(RootDirectory, "cache");
            IconCacheDirectory = Path.Combine(CacheDirectory, "icons");

            string logDir = string.IsNullOrEmpty(localApp)
                ? RootDirectory
                : Path.Combine(localApp, "Wpfhw");
            _preferredLogFile = Path.Combine(logDir, "app.log");

            LogPaths.Clear();
            LogPaths.Add(_preferredLogFile);
            LogPaths.Add(Path.Combine(RootDirectory, "app.log"));
            LogPaths.Add(Path.Combine(Path.GetTempPath(), "Wpfhw", "app.log"));

            Directory.CreateDirectory(RootDirectory);
            Directory.CreateDirectory(MinecraftDirectory);
            Directory.CreateDirectory(CacheDirectory);
            Directory.CreateDirectory(IconCacheDirectory);
            try
            {
                Directory.CreateDirectory(logDir);
            }
            catch
            {
                // 真正的写入失败会由 Log() 回退到其它路径并在 Launcher 自检里报告。
            }

            _initialized = true;
        }
        finally
        {
            _initializing = false;
        }

        Log($"startup: storage initialized (root={RootDirectory}, portable={!UsingFallbackRoot}, log={LogFile})");
        if (_pendingWarning is not null)
        {
            Log(_pendingWarning);
        }
    }

    /// <summary>
    /// 返回 true 表示程序目录可写，数据仍按便携方式保存在 exe 旁边。
    /// 任何失败都退回 LocalAppData，绝不因为目录不可写就把启动掐死。
    /// </summary>
    private static bool TryPreparePortable(string portableRoot, string portableMinecraft)
    {
        try
        {
            Directory.CreateDirectory(portableRoot);
            Directory.CreateDirectory(portableMinecraft);
            string probe = Path.Combine(portableRoot, $".write-probe-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "probe");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex)
        {
            _pendingWarning =
                $"startup: program folder is not writable, using LocalAppData instead ({ex.GetType().Name}: {ex.Message})";
            return false;
        }
    }

    public static void Log(string message)
    {
        string safe = (message ?? "").Replace("\r", " ").Replace("\n", " ");
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {safe}{Environment.NewLine}";

        if (!_initialized && !_initializing)
        {
            try
            {
                Initialize();
            }
            catch
            {
                // 初始化失败时仍然尝试下面不依赖字段的候选路径。
            }
        }

        IEnumerable<string> candidates = _initialized ? LogPaths : FallbackLogPaths();
        foreach (string path in candidates)
        {
            try
            {
                string? directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.AppendAllText(path, line);
                LastLogError = null;
                LastLogPath = path;
                return;
            }
            catch (Exception ex)
            {
                LastLogError = $"{path}: {ex.GetType().Name}: {ex.Message}";
            }
        }

        // 所有磁盘路径都写不了（例如全盘只读）：至少留给调试器，不让日志反过来拖死程序。
        try
        {
            Trace.WriteLine(line.TrimEnd());
        }
        catch
        {
        }
    }

    private static IEnumerable<string> FallbackLogPaths()
    {
        string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localApp))
        {
            yield return Path.Combine(localApp, "Wpfhw", "app.log");
        }

        string baseDirectory = ProgramDirectory;
        if (!string.IsNullOrEmpty(baseDirectory))
        {
            yield return Path.Combine(baseDirectory, ".wpfhw", "app.log");
        }

        yield return Path.Combine(Path.GetTempPath(), "Wpfhw", "app.log");
    }
}
