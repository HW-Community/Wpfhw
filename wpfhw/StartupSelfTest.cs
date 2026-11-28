using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using wpfhw.Services;

namespace wpfhw;

/// <summary>
/// 启动自检：不创建任何窗口，只验证启动链路必需的前提条件
/// （程序目录/临时目录可写、日志可写、数据目录可建）。
/// 用法：Wpfhw.exe --selftest [报告文件]
/// 退出码 0 = 通过，3 = 失败。build.bat 在发布每个产物后都会跑一次，
/// 这样「进程在进入托管 Main 之前静默死亡」的问题会在构建阶段就暴露。
/// </summary>
internal static class StartupSelfTest
{
    private const uint AttachParentProcess = 0xFFFFFFFF;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint processId);

    public static int Run(string[] args)
    {
        string reportPath = args.Length > 1 && !string.IsNullOrWhiteSpace(args[1])
            ? Path.GetFullPath(args[1])
            : DefaultReportPath();

        var report = new StringBuilder();
        bool passed = true;

        void Pass(string name) => report.AppendLine($"[PASS] {name}");
        void Warn(string name, string reason) => report.AppendLine($"[WARN] {name}: {reason}");
        void Fail(string name, string reason)
        {
            passed = false;
            report.AppendLine($"[FAIL] {name}: {reason}");
        }
        void Info(string message) => report.AppendLine($"[INFO] {message}");

        try
        {
            string exePath = Environment.ProcessPath ?? "(unknown)";
            // 不用 Assembly.Location：单文件发布时它总是空字符串，会触发 IL3000 警告。
            string exeDirectory = Path.GetDirectoryName(exePath) ?? string.Empty;
            bool singleFile = !string.Equals(
                exeDirectory.TrimEnd(Path.DirectorySeparatorChar),
                AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
            string baseDirectory = AppContext.BaseDirectory;
            string programDirectory = AppStorage.ProgramDirectory;

            Info($"time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            Info($"exe: {exePath}");
            Info($"base directory: {baseDirectory}");
            Info($"single-file bundle: {singleFile}");
            Info($"program dir: {programDirectory}");
            Info($"temp: {Path.GetTempPath()}");
            Info($"bundle extract base dir: {Environment.GetEnvironmentVariable("DOTNET_BUNDLE_EXTRACT_BASE_DIR") ?? "(not set)"}");
            Info($"dotnet: {Environment.Version}");
            Info($"os: {Environment.OSVersion}");
            Info($"tray service: {typeof(TrayService).FullName}");
            Info($"cli runner: {typeof(CliRunner).FullName}");

            // 1) 程序目录必须可写（单文件版的主程序目录与数据目录都在这里）。
            if (ProbeWriting(programDirectory, out string? exeDirError))
            {
                Pass("exe directory is writable");
            }
            else
            {
                Fail("exe directory is writable", exeDirError ?? "unknown");
            }

            // 2) 单文件自解压依赖 %TEMP% 可写；目录版不需要。写不了只提示，不判失败。
            if (ProbeWriting(Path.GetTempPath(), out string? tempError))
            {
                Pass("temp directory is writable");
            }
            else
            {
                Warn("temp directory is writable",
                    $"{tempError ?? "unknown"} (single-file extraction needs it; folder builds do not)");
            }

            // 3) 数据目录：不可写时 AppStorage 会退回 LocalAppData。
            bool portableHomeExisted = Directory.Exists(Path.Combine(programDirectory, ".wpfhw"));
            bool portableMinecraftExisted = Directory.Exists(Path.Combine(programDirectory, ".minecraft"));
            try
            {
                AppStorage.Initialize();
                Pass($"storage initialized (root={AppStorage.RootDirectory}, portable={!AppStorage.UsingFallbackRoot})");
                if (AppStorage.UsingFallbackRoot)
                {
                    Info("program folder is not writable; data was redirected to LocalAppData");
                }
            }
            catch (Exception ex)
            {
                Fail("storage initialized", $"{ex.GetType().Name}: {ex.Message}");
            }

            if (AppStorage.RootDirectory.Length > 0)
            {
                if (ProbeWriting(AppStorage.RootDirectory, out string? rootError))
                {
                    Pass("storage directory is writable");
                }
                else
                {
                    Fail("storage directory is writable", rootError ?? "unknown");
                }

                try
                {
                    Directory.CreateDirectory(AppStorage.MinecraftDirectory);
                    Pass($"minecraft directory available ({AppStorage.MinecraftDirectory})");
                }
                catch (Exception ex)
                {
                    Fail("minecraft directory available", $"{ex.GetType().Name}: {ex.Message}");
                }
            }

            // 4) 日志必须真的写得进去（之前的实现用 catch{} 静默吞掉了写入失败）。
            // 主日志路径可能因权限/策略被拒，AppStorage 会回退到程序目录或 TEMP，
            // 所以这里以「实际写入成功的文件」为准，而不是只看首选路径。
            const string marker = "selftest: log marker";
            AppStorage.Log(marker);
            string? actualLogPath = AppStorage.LastLogPath;
            if (actualLogPath is not null &&
                File.Exists(actualLogPath) &&
                File.ReadAllText(actualLogPath).Contains(marker, StringComparison.Ordinal))
            {
                Pass($"log file is writable ({actualLogPath})");
                if (!string.Equals(actualLogPath, AppStorage.PreferredLogFile, StringComparison.OrdinalIgnoreCase))
                {
                    Info($"preferred log path {AppStorage.PreferredLogFile} is not writable; logs went to {actualLogPath}");
                }
            }
            else
            {
                Fail("log file is writable",
                    AppStorage.LastLogError ?? $"{AppStorage.PreferredLogFile} missing or not readable");
            }

            // 5) WebView2 只在 Microsoft 登录窗口用到，缺失不算启动失败，但要写进报告。
            Info($"webview2 runtime: {DescribeWebView2()}");

            if (!AppStorage.UsingFallbackRoot)
            {
                CleanupDirectory(Path.Combine(programDirectory, ".wpfhw"), portableHomeExisted);
                CleanupDirectory(Path.Combine(programDirectory, ".minecraft"), portableMinecraftExisted);
            }
        }
        catch (Exception ex)
        {
            passed = false;
            report.AppendLine($"[FAIL] selftest crashed: {ex}");
        }

        report.AppendLine(passed ? "RESULT: PASS" : "RESULT: FAIL");
        string text = report.ToString();

        TryWriteReport(reportPath, text);
        TryWriteConsole(text);
        AppStorage.Log($"selftest: {(passed ? "PASS" : "FAIL")} (report={reportPath})");
        return passed ? 0 : 3;
    }

    /// <summary>
    /// 不带报告路径时写在 exe 旁边（单文件版不能用 AppContext.BaseDirectory，
    /// 那是 %TEMP% 自解压目录，进程退出就被删了），方便用户把发布目录整个发回来排查；
    /// 写不进去（只读目录）时再退回 LocalAppData。
    /// </summary>
    private static string DefaultReportPath()
        => Path.Combine(AppStorage.ProgramDirectory, "selftest.log");

    private static bool ProbeWriting(string directory, out string? error)
    {
        error = null;
        try
        {
            Directory.CreateDirectory(directory);
            string probe = Path.Combine(directory, $".write-probe-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "probe");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    /// <summary>只删除自检自己创建的空目录，绝不动用户已有数据。</summary>
    private static void CleanupDirectory(string directory, bool existedBefore)
    {
        if (existedBefore)
        {
            return;
        }

        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
        catch
        {
            // 清理失败不影响自检结论。
        }
    }

    private static string DescribeWebView2()
    {
        try
        {
            const string key = @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
            using var hklm = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(key);
            string? version = hklm?.GetValue("pv") as string;
            if (!string.IsNullOrWhiteSpace(version))
            {
                return version;
            }

            using var hkcu = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}");
            version = hkcu?.GetValue("pv") as string;
            return string.IsNullOrWhiteSpace(version) ? "not found (only needed for Microsoft login)" : version;
        }
        catch (Exception ex)
        {
            return $"unknown ({ex.GetType().Name})";
        }
    }

    private static void TryWriteReport(string path, string text)
    {
        if (TryWriteReportFile(path, text))
        {
            return;
        }

        string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localApp))
        {
            TryWriteReportFile(Path.Combine(localApp, "Wpfhw", "selftest.log"), text);
        }
    }

    private static bool TryWriteReportFile(string path, string text)
    {
        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, text, new UTF8Encoding(false));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void TryWriteConsole(string text)
    {
        try
        {
            if (!AttachConsole(AttachParentProcess))
            {
                return;
            }

            using var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false))
            {
                AutoFlush = true
            };
            writer.WriteLine(text);
        }
        catch
        {
        }
    }
}
