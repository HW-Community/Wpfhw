using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace wpfhw.Views;

/// <summary>统一错误弹窗：完整错误信息 + 日志路径，都能直接复制。</summary>
public partial class ErrorDialog : Window
{
    public ErrorDialog(string title, string message, string? logPath)
    {
        InitializeComponent();

        txtTitle.Text = string.IsNullOrWhiteSpace(title) ? "出错了" : title;
        txtMessage.Text = string.IsNullOrWhiteSpace(message) ? "未知错误" : message;

        string path = string.IsNullOrWhiteSpace(logPath) ? AppStorage.LogFile : logPath;
        txtLogPath.Text = path;
        btnCopyPath.IsEnabled = !string.IsNullOrWhiteSpace(path);
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void CopyMessage_Click(object sender, RoutedEventArgs e)
        => Copy(txtMessage.Text, btnCopyMessage);

    private void CopyPath_Click(object sender, RoutedEventArgs e)
        => Copy(txtLogPath.Text, btnCopyPath);

    private static void Copy(string text, Button button)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            Clipboard.SetText(text);
            button.Content = "已复制";
        }
        catch
        {
            button.Content = "复制失败";
        }
    }
}
