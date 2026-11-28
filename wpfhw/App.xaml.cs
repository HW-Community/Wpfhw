using System.Windows;
using System.Windows.Threading;
using wpfhw.Services;

namespace wpfhw
{
    public partial class App : System.Windows.Application
    {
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

            AppStorage.Log($"startup: begin (exe={Environment.ProcessPath})");

            base.OnStartup(e);

            // 先把 splash 显示出来，再加载设置/主题。
            // 这样即使后续某一步慢或失败，用户也能立刻看到程序确实在启动。
            var splash = new SplashScreen();
            splash.Show();
            AppStorage.Log("startup: splash shown");

            Dispatcher.BeginInvoke(new Action(StartBackgroundServices), DispatcherPriority.Background);
        }

        /// <summary>
        /// 在 splash 已经显示之后才执行的启动步骤：设置/服务、主题。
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
