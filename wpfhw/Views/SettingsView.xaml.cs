using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using wpfhw.Services;

namespace wpfhw.Views;

public partial class SettingsView : UserControl, INavPage
{
    private readonly AppSettings _settings = AppServices.Settings;
    private bool _suppress;

    public SettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyAll();
    }

    public void OnNavigatedTo() => ApplyAll();

    private void ApplyAll()
    {
        _suppress = true;
        try
        {
            txtDefaultDownloadPath.Text = DownloadIO.ResolveRoot(_settings);
            txtThreadCount.Text = AppServices.Downloads.MaxThreads.ToString();
            chkVersionIsolation.IsChecked = _settings.VersionIsolation;
            cbbDownloadSource.SelectedIndex =
                _settings.DownloadSource == DownloadSource.Bmclapi ? 0 : 1;
            chkCreateTypeSubfolder.IsChecked = _settings.CreateTypeSubfolder;
            chkOverwriteExisting.IsChecked = _settings.OverwriteExistingFiles;
            chkOpenFolderAfterDownload.IsChecked = _settings.OpenFolderAfterDownload;
            chkSkipDownloadConfirm.IsChecked = _settings.SkipDownloadConfirm;
        }
        finally
        {
            _suppress = false;
        }
        UpdateThemeButtons();
    }

    private void UpdateThemeButtons()
    {
        foreach (var btn in new[] { btnThemeLight, btnThemeDark, btnThemeSystem })
        {
            btn.SetResourceReference(Control.BackgroundProperty, "ThemeCardBackground");
            btn.SetResourceReference(Control.ForegroundProperty, "ThemePrimaryText");
            btn.FontWeight = FontWeights.Normal;
        }

        Button active = _settings.ThemeMode switch
        {
            AppThemeMode.Light => btnThemeLight,
            AppThemeMode.Dark => btnThemeDark,
            _ => btnThemeSystem
        };
        active.SetResourceReference(Control.BackgroundProperty, "ThemeAccent");
        active.Foreground = Brushes.White;
        active.FontWeight = FontWeights.SemiBold;
    }

    private void ThemeButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        _settings.ThemeMode = btn.Tag?.ToString() switch
        {
            "Light" => AppThemeMode.Light,
            "Dark" => AppThemeMode.Dark,
            _ => AppThemeMode.System
        };
        ThemeManager.ApplyTheme(_settings.ThemeMode);
        _settings.Save();
        UpdateThemeButtons();
    }

    private void BtnThreadMinus_Click(object sender, RoutedEventArgs e)
        => SetThreads(AppServices.Downloads.MaxThreads - 1);

    private void BtnThreadPlus_Click(object sender, RoutedEventArgs e)
        => SetThreads(AppServices.Downloads.MaxThreads + 1);

    private void SetThreads(int value)
    {
        value = Math.Clamp(value, 1, 64);
        AppServices.Downloads.SetConcurrency(value);
        _settings.MaxDownloadThreads = value;
        _settings.Save();
        txtThreadCount.Text = value.ToString();
    }

    private void BtnBrowseDefaultDownloadPath_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择默认下载文件夹",
            FolderName = DownloadIO.ResolveRoot(_settings)
        };
        if (dialog.ShowDialog() == true)
            SetDownloadPath(dialog.FolderName);
    }

    private void BtnResetDownloadPath_Click(object sender, RoutedEventArgs e)
        => SetDownloadPath(DownloadIO.GetDesktopDirectory());

    private void SetDownloadPath(string path)
    {
        _settings.DownloadPath = path;
        _settings.Save();
        txtDefaultDownloadPath.Text = path;
    }

    private void Isolation_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        _settings.VersionIsolation = chkVersionIsolation.IsChecked == true;
        _settings.Save();
    }

    private void DownloadSource_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        bool bmclapi = (cbbDownloadSource.SelectedItem as ComboBoxItem)?.Tag?.ToString()
                       != "Official";
        _settings.DownloadSource = bmclapi
            ? DownloadSource.Bmclapi : DownloadSource.Official;
        AppServices.Versions.InvalidateManifest();
        _settings.Save();
    }

    private void DownloadOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        _settings.CreateTypeSubfolder = chkCreateTypeSubfolder.IsChecked == true;
        _settings.OverwriteExistingFiles = chkOverwriteExisting.IsChecked == true;
        _settings.OpenFolderAfterDownload = chkOpenFolderAfterDownload.IsChecked == true;
        _settings.SkipDownloadConfirm = chkSkipDownloadConfirm.IsChecked == true;
        _settings.Save();
    }

    private void BtnGithub_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "https://github.com/HW-Community/Wpfhw",
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }
}
