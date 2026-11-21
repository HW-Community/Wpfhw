using System.Windows;
using wpfhw.Views;

namespace wpfhw.Services;

public enum NoticeKind
{
    /// <summary>普通信息：使用当前主题强调色。</summary>
    Info,

    /// <summary>轻度错误：使用酒红色。</summary>
    Warning
}

public sealed record NoticeMessage(string Text, NoticeKind Kind);

/// <summary>
/// 全局提示：Info/Warning 是主窗口上方的轻提示；
/// Error 是带错误信息和日志路径的弹窗。所有调用都会切回 UI 线程。
/// </summary>
public static class Notifications
{
    private static bool _errorOpen;

    public static event EventHandler<NoticeMessage>? NoticeRequested;

    public static void Info(string message) => Raise(message, NoticeKind.Info);

    public static void Warn(string message) => Raise(message, NoticeKind.Warning);

    private static void Raise(string message, NoticeKind kind)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null) return;
        var notice = new NoticeMessage(message, kind);
        if (dispatcher.CheckAccess())
            NoticeRequested?.Invoke(null, notice);
        else
            dispatcher.BeginInvoke(() => NoticeRequested?.Invoke(null, notice));
    }

    public static void Error(string title, string message, string? logPath = null)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null) return;

        void Show()
        {
            if (_errorOpen)
            {
                AppStorage.Log($"Error dialog suppressed: {title}: {message}");
                return;
            }

            _errorOpen = true;
            try
            {
                var dialog = new ErrorDialog(title, message, logPath);
                if (Application.Current?.MainWindow is { IsLoaded: true } owner && !ReferenceEquals(owner, dialog))
                    dialog.Owner = owner;
                dialog.ShowDialog();
            }
            finally
            {
                _errorOpen = false;
            }
        }

        if (dispatcher.CheckAccess())
            Show();
        else
            dispatcher.BeginInvoke(Show);
    }
}
