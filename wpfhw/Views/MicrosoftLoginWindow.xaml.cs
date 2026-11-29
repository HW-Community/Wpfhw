using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using wpfhw.Services;

namespace wpfhw.Views;

public partial class MicrosoftLoginWindow : Window
{
    private const string RedirectUri = "https://login.live.com/oauth20_desktop.srf";

    private readonly string _authUrl;
    private readonly TaskCompletionSource<string?> _completion = new();
    private bool _finished;

    private MicrosoftLoginWindow(string authUrl)
    {
        InitializeComponent();
        _authUrl = authUrl;
        Loaded += OnLoaded;
        Closed += (_, _) => Finish(null);
    }

    public static async Task<string?> ShowAsync(string authUrl)
    {
        var window = new MicrosoftLoginWindow(authUrl);
        try
        {
            var main = Application.Current.MainWindow;
            if (main != null && !ReferenceEquals(main, window) && main.IsVisible)
                window.Owner = main;
        }
        catch
        {
        }
        window.Show();
        string? code = await window._completion.Task;
        window.Close();
        return code;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            string data = Path.Combine(AppStorage.RootDirectory, "webview");
            Directory.CreateDirectory(data);
            WebView2LoaderBootstrap.Ensure();
            var environment = await CoreWebView2Environment.CreateAsync(null, data);
            await web.EnsureCoreWebView2Async(environment);
            web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            web.CoreWebView2.Settings.AreDevToolsEnabled = false;
            web.Source = new Uri(_authUrl);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                $"无法启动 Microsoft 登录窗口：{ex.Message}\n请确认已安装 WebView2 Runtime。",
                "登录失败", MessageBoxButton.OK, MessageBoxImage.Error);
            Finish(null);
        }
    }

    private void Web_NavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!e.Uri.StartsWith(RedirectUri, StringComparison.OrdinalIgnoreCase)) return;

        e.Cancel = true;
        string? code = ReadQueryValue(e.Uri, "code");
        string? error = ReadQueryValue(e.Uri, "error");
        if (!string.IsNullOrWhiteSpace(error))
        {
            MessageBox.Show(this, ReadQueryValue(e.Uri, "error_description") ?? error,
                "Microsoft 登录", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        Finish(code);
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Finish(string? code)
    {
        if (_finished) return;
        _finished = true;
        _completion.TrySetResult(code);
        Dispatcher.BeginInvoke(Close);
    }

    private static string? ReadQueryValue(string url, string key)
    {
        int index = url.IndexOf('?');
        if (index < 0) return null;

        foreach (string pair in url[(index + 1)..].Split('&'))
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            if (string.Equals(pair[..eq], key, StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
        }
        return null;
    }
}
