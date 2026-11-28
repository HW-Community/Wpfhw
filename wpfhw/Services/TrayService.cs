using System.Drawing;
using System.Windows.Forms;

namespace wpfhw.Services;

/// <summary>
/// 主进程内的托盘实现：用 WinForms NotifyIcon 替代原来的 native 托盘子进程，
/// 托盘菜单/双击直接回调到主程序，不再需要跨进程查找主窗口。
/// </summary>
internal sealed class TrayService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private Icon? _icon;
    private bool _ownsIcon;
    private bool _disposed;

    public TrayService(Action openMainWindow, Action exitApplication)
    {
        ArgumentNullException.ThrowIfNull(openMainWindow);
        ArgumentNullException.ThrowIfNull(exitApplication);

        _menu = new ContextMenuStrip();
        var openItem = new ToolStripMenuItem("打开主界面");
        openItem.Click += (_, _) => openMainWindow();
        var exitItem = new ToolStripMenuItem("退出");
        exitItem.Click += (_, _) => exitApplication();
        _menu.Items.Add(openItem);
        _menu.Items.Add(exitItem);

        _icon = LoadIcon(out _ownsIcon);
        _notifyIcon = new NotifyIcon
        {
            Icon = _icon,
            Text = "Wpfhw",
            ContextMenuStrip = _menu,
        };
        _notifyIcon.DoubleClick += (_, _) => openMainWindow();
        _notifyIcon.Visible = true;
    }

    /// <summary>
    /// 托盘图标优先取主程序（exe）的关联图标，取不到时退回系统默认应用程序图标。
    /// </summary>
    private static Icon LoadIcon(out bool owned)
    {
        owned = false;
        string? exePath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exePath))
        {
            try
            {
                Icon? associated = Icon.ExtractAssociatedIcon(exePath);
                if (associated is not null)
                {
                    owned = true;
                    return associated;
                }

                AppStorage.Log($"tray: associated icon is empty ({exePath})");
            }
            catch (Exception ex)
            {
                AppStorage.Log($"tray: extract associated icon failed: {ex.GetType().Name}: {ex.Message}");
            }
        }
        else
        {
            AppStorage.Log("tray: process path unavailable, using system icon");
        }

        AppStorage.Log("tray: falling back to system application icon");
        return SystemIcons.Application;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        }
        catch
        {
            // 退出阶段托盘清理失败不应影响进程结束。
        }

        _menu.Dispose();
        if (_ownsIcon)
        {
            _icon?.Dispose();
        }

        _icon = null;
    }
}
