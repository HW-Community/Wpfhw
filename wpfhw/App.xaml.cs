using System.Windows;
using wpfhw.Services;

namespace wpfhw
{
    public partial class App : System.Windows.Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            AppStorage.Initialize();
            base.OnStartup(e);

            if (e.Args.Length > 0)
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                Shutdown(NativeBootstrap.RunCli(e.Args));
                return;
            }

            AppThemeMode mode = AppThemeMode.System;
            try
            {
                AppServices.Initialize();
                mode = AppServices.Settings.ThemeMode;
            }
            catch (Exception ex)
            {
                AppStorage.Log($"Load theme settings failed: {ex.Message}");
                mode = AppThemeMode.Light;
            }

            try
            {
                ThemeManager.ApplyTheme(mode);
            }
            catch (Exception ex)
            {
                AppStorage.Log($"Apply theme failed: {ex.Message}");
                try { ThemeManager.ApplyTheme(AppThemeMode.Light); }
                catch (Exception fallbackEx)
                {
                    AppStorage.Log($"Fallback theme failed: {fallbackEx.Message}");
                }
            }

            NativeBootstrap.EnsureTrayStarted();

            // 启动期异常（XAML 绑定、资源查找等）默认会让进程静默退出，这里先写日志再提示。
            DispatcherUnhandledException += (_, args) =>
            {
                AppStorage.Log($"UI exception: {args.Exception}");
                MessageBox.Show(args.Exception.Message, "Wpfhw 出错", MessageBoxButton.OK,
                    MessageBoxImage.Error);
                args.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
                AppStorage.Log($"Unhandled exception: {args.ExceptionObject}");

            var splash = new SplashScreen();
            splash.Show();
        }
    }
}