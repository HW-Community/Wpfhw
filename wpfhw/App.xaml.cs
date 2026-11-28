using System.Windows;
using System.Windows.Threading;
using wpfhw.Services;

namespace wpfhw
{
    public partial class App : System.Windows.Application
    {
        private const string NoTraySwitch = "--no-tray";

        /// <summary>诊断开关：--no-tray 时不创建托盘组件。</summary>
        private bool _noTray;

        private TrayService? _tray;

        /// <summary>托盘是否已在主进程内创建成功。</summary>
        internal static bool TrayActive { get; private set; }

        /// <summary>托盘“退出”已请求退出：之后关闭窗口不再隐藏到托盘。</summary>
        internal static bool IsExitRequested { get; private set; }

        /// <summary>关闭主窗口时是否只隐藏到托盘（托盘启用且不是“退出”）。</summary>
        internal static bool ShouldHideMainWindowOnClose => TrayActive && !IsExitRequested;

        protected override void OnStartup(StartupEventArgs e)
        {
            try
            {
                OnStartupCore(e);
            }
            catch (Exception ex)
            {
                // 启动期异常不会被 Dispatcher 处理器捕获，这里兜底，避免“双击后什么都没有”。
                ReportFatal("程序启动失败，已中止。", ex,
                    "请把程序解压到有写入权限的文件夹（例如桌面或文档）后再试，并把日志发回给开发者。");
                Shutdown(1);
            }
        }

        private void OnStartupCore(StartupEventArgs e)
        {
            // 启动期异常默认会让进程静默退出，而且发生在任何 UI 之前。
            // 所以先挂全局处理器，再做其它事情，保证“死掉也有痕迹”。
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

            // 构建期/支持用的启动自检：不创建窗口，退出码 0=通过，3=失败。
            if (e.Args.Length > 0 &&
                string.Equals(e.Args[0], "--selftest", StringComparison.OrdinalIgnoreCase))
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                Shutdown(StartupSelfTest.Run(e.Args));
                return;
            }

            try
            {
                AppStorage.Initialize();
            }
            catch (Exception ex)
            {
                ReportFatal("无法初始化程序目录，启动已中止。", ex,
                    "请把程序解压到有写入权限的文件夹（例如桌面或文档）后再试。");
                Shutdown(1);
                return;
            }

            AppStorage.Log(
                $"startup: begin (exe={Environment.ProcessPath}, args={string.Join(' ', e.Args)})");

            base.OnStartup(e);

            // --no-tray：只用于诊断/临时规避，跳过托盘的创建，
            // 用来区分“主窗口起不来”是启动链路问题还是托盘问题。
            string[] cliArgs = e.Args
                .Where(arg => !string.Equals(arg, NoTraySwitch, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            _noTray = cliArgs.Length != e.Args.Length;
            if (_noTray)
            {
                AppStorage.Log("startup: --no-tray given, tray will not be started");
            }

            if (cliArgs.Length > 0)
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                int exitCode;
                try
                {
                    // CLI 会走异步网络/下载路径，放到线程池执行，避免阻塞 Dispatcher 造成死锁。
                    exitCode = Task.Run(() => CliRunner.RunAsync(cliArgs)).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    AppStorage.Log($"cli: failed to run: {ex}");
                    exitCode = 1;
                }

                Shutdown(exitCode);
                return;
            }

            // 先把 splash 显示出来，再加载设置/主题、在进程内创建托盘。
            // 这样即使后续某一步慢或失败，用户也能立刻看到程序确实在启动。
            var splash = new SplashScreen();
            splash.Show();
            AppStorage.Log("startup: splash shown");

            Dispatcher.BeginInvoke(new Action(StartBackgroundServices), DispatcherPriority.Background);
        }

        /// <summary>
        /// 在 splash 已经显示之后才执行的启动步骤：设置/服务、主题、托盘组件。
        /// 任何一步失败都只记录并提示，不阻止主窗口出现。
        /// </summary>
        private void StartBackgroundServices()
        {
            AppThemeMode mode = AppThemeMode.System;
            try
            {
                AppServices.Initialize();
                mode = AppServices.Settings.ThemeMode;
                AppStorage.Log("startup: services ready");
            }
            catch (Exception ex)
            {
                AppStorage.Log($"Load theme settings failed: {ex}");
                mode = AppThemeMode.Light;
            }

            try
            {
                ThemeManager.ApplyTheme(mode);
                AppStorage.Log("startup: theme applied");
            }
            catch (Exception ex)
            {
                AppStorage.Log($"Apply theme failed: {ex}");
                try
                {
                    ThemeManager.ApplyTheme(AppThemeMode.Light);
                }
                catch (Exception fallbackEx)
                {
                    AppStorage.Log($"Fallback theme failed: {fallbackEx}");
                }
            }

            StartTray();
        }

        private void StartTray()
        {
            try
            {
                if (_noTray)
                {
                    AppStorage.Log("startup: tray skipped (--no-tray)");
                    return;
                }

                _tray = new TrayService(ShowMainWindow, RequestExit);
                TrayActive = true;
                AppStorage.Log("startup: managed tray started");
            }
            catch (Exception ex)
            {
                // 托盘组件永远不应该阻止主界面显示。
                TrayActive = false;
                _tray = null;
                AppStorage.Log($"startup: managed tray failed: {ex}");
                MessageBox.Show(
                    $"托盘组件启动失败，主程序会继续运行，但关闭窗口后不会驻留托盘。\n\n{ex.GetType().Name}: {ex.Message}\n\n日志：{LogHint()}",
                    "Wpfhw 启动告警", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>
        /// 托盘“打开主界面”/双击：直接显示已经存在的主窗口，
        /// 不再走 Splash 或任何服务初始化，避免重新出现两三秒开屏。
        /// </summary>
        internal static void ShowMainWindow()
        {
            Application? app = Current;
            if (app is null) return;
            if (!app.Dispatcher.CheckAccess())
            {
                app.Dispatcher.BeginInvoke(new Action(ShowMainWindow));
                return;
            }

            if (IsExitRequested) return;

            MainWindow? main = app.Windows.OfType<MainWindow>().FirstOrDefault();
            if (main is not null)
            {
                main.ShowFromTray();
                return;
            }

            // 主窗口还没创建（仍在 splash 阶段）：把 splash 带回前台，
            // 由 splash 自己的启动流程继续，不重复创建窗口。
            SplashScreen? splash = app.Windows.OfType<SplashScreen>().FirstOrDefault();
            if (splash is not null)
            {
                if (splash.WindowState == WindowState.Minimized)
                {
                    splash.WindowState = WindowState.Normal;
                }

                splash.Show();
                splash.Activate();
            }

            AppStorage.Log("tray: open main requested before main window existed");
        }

        /// <summary>
        /// 托盘“退出”：先置退出标记，让主窗口关闭时不再隐藏，然后结束进程。
        /// </summary>
        internal static void RequestExit()
        {
            Application? app = Current;
            IsExitRequested = true;
            if (app is null) return;
            if (!app.Dispatcher.CheckAccess())
            {
                app.Dispatcher.BeginInvoke(new Action(RequestExit));
                return;
            }

            AppStorage.Log("tray: exit requested");
            try
            {
                foreach (Window window in app.Windows.Cast<Window>().ToArray())
                {
                    window.Close();
                }
            }
            catch (Exception ex)
            {
                AppStorage.Log($"tray: close windows failed: {ex}");
            }

            app.Shutdown(0);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                _tray?.Dispose();
            }
            catch (Exception ex)
            {
                AppStorage.Log($"tray: dispose failed: {ex}");
            }

            _tray = null;
            TrayActive = false;
            base.OnExit(e);
        }

        /// <summary>日志实际落盘的位置（首选路径写不了时会回退），用于错误提示里指路。</summary>
        private static string LogHint()
        {
            string? path = AppStorage.LastLogPath;
            if (string.IsNullOrEmpty(path)) path = AppStorage.LogFile;
            return string.IsNullOrEmpty(path) ? "(日志不可用)" : path;
        }

        private static void ReportFatal(string message, Exception ex, string hint)
        {
            AppStorage.Log($"startup failed: {message} {ex}");
            string logHint = LogHint();
            try
            {
                MessageBox.Show(
                    $"{message}\n\n{hint}\n\n{ex.GetType().Name}: {ex.Message}\n\n日志：{logHint}",
                    "Wpfhw 启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch
            {
                // 连提示框都弹不出来时，日志已经是最后的线索。
            }
        }

        private static void OnDispatcherUnhandledException(
            object sender, DispatcherUnhandledExceptionEventArgs args)
        {
            AppStorage.Log($"UI exception: {args.Exception}");
            string logHint = LogHint();
            try
            {
                MessageBox.Show(
                    $"程序遇到未处理的错误：\n{args.Exception.Message}\n\n日志：{logHint}",
                    "Wpfhw 出错", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch
            {
            }

            args.Handled = true;

            // 启动期就抛异常（例如主窗口构造失败）时，不能让用户只停留在 splash 上：
            // 有可见的主窗口就继续运行，否则明确退出，避免“卡住不动”的假象。
            try
            {
                bool hasMainWindow = Current != null &&
                    Current.Windows.OfType<MainWindow>().Any(w => w.IsVisible);
                if (!hasMainWindow)
                {
                    AppStorage.Log("startup: no main window after UI exception, shutting down");
                    Current?.Shutdown(1);
                }
            }
            catch
            {
            }
        }

        private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs args)
        {
            AppStorage.Log($"Unhandled exception: {args.ExceptionObject}");
        }

        private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs args)
        {
            AppStorage.Log($"Unobserved task exception: {args.Exception}");
            args.SetObserved();
        }
    }
}
