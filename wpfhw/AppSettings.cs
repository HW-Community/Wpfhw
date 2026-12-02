using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace wpfhw;

/// <summary>主题模式：浅色 / 深色 / 跟随系统</summary>
public enum AppThemeMode
{
    Light,
    Dark,
    System
}

public enum LoginMode
{
    Microsoft,
    Offline
}

public enum DownloadSource
{
    Bmclapi,
    Official
}

public class AppSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    static AppSettings()
    {
        JsonOptions.Converters.Add(new JsonStringEnumConverter());
    }

    public string DownloadPath { get; set; } = "";
    public string LastProjectType { get; set; } = "mod";
    public double WindowWidth { get; set; } = 1080;
    public double WindowHeight { get; set; } = 720;

    /// <summary>主题模式，默认跟随系统</summary>
    public AppThemeMode ThemeMode { get; set; } = AppThemeMode.System;

    /// <summary>多线程下载数（同时下载的文件数，1-64），默认 8</summary>
    public int MaxDownloadThreads { get; set; } = 8;

    /// <summary>下载时将按资源类型（mod / resourcepack 等）创建子文件夹</summary>
    public bool CreateTypeSubfolder { get; set; }

    /// <summary>目标文件已存在时直接覆盖；否则自动重命名</summary>
    public bool OverwriteExistingFiles { get; set; }

    /// <summary>下载完成后自动打开所在文件夹</summary>
    public bool OpenFolderAfterDownload { get; set; }

    /// <summary>点击下载后跳过确认页，直接开始下载</summary>
    public bool SkipDownloadConfirm { get; set; }

    public string SelectedInstanceId { get; set; } = "";
    public LoginMode LoginMode { get; set; } = LoginMode.Offline;
    public string OfflineUsername { get; set; } = "Player";

    /// <summary>联机页使用的显示名，留空时沿用当前离线用户名。</summary>
    public string MultiplayerPlayerName { get; set; } = "";

    /// <summary>用过的离线游戏名，最新的排在前面。</summary>
    public List<string> OfflineUsernames { get; set; } = new();
    public string JavaPath { get; set; } = "";
    public int MemoryMb { get; set; } = 4096;
    public string JvmArgs { get; set; } = "";

    /// <summary>安装 Fabric 时一并装 Fabric API（多数模组需要）。</summary>
    public bool InstallFabricApiWithLoader { get; set; } = true;

    /// <summary>每个实例使用独立 game 目录；关闭后所有实例共用全局目录。</summary>
    public bool VersionIsolation { get; set; } = true;

    /// <summary>原版游戏安装的首选下载源，失败时自动回退另一个源。</summary>
    public DownloadSource DownloadSource { get; set; } = DownloadSource.Bmclapi;

    public static AppSettings Load()
    {
        AppStorage.Initialize();

        try
        {
            if (File.Exists(AppStorage.SettingsFile))
            {
                string json = File.ReadAllText(AppStorage.SettingsFile);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded != null)
                {
                    loaded.MaxDownloadThreads = Math.Clamp(loaded.MaxDownloadThreads, 1, 64);
                    loaded.MemoryMb = Math.Clamp(loaded.MemoryMb, 512, 32768);
                    if (!Enum.IsDefined(loaded.ThemeMode))
                        loaded.ThemeMode = AppThemeMode.System;
                    if (!Enum.IsDefined(loaded.LoginMode))
                        loaded.LoginMode = LoginMode.Offline;
                    if (!Enum.IsDefined(loaded.DownloadSource))
                        loaded.DownloadSource = DownloadSource.Bmclapi;
                    if (string.IsNullOrWhiteSpace(loaded.OfflineUsername))
                        loaded.OfflineUsername = "Player";
                    loaded.MultiplayerPlayerName ??= "";
                    loaded.OfflineUsernames ??= new List<string>();
                    return loaded;
                }
            }
        }
        catch
        {
        }

        return new AppSettings();
    }

    /// <summary>记住离线游戏名，最多保留 8 个。</summary>
    public void RememberOfflineUser(string name)
    {
        if (!Services.OfflineIdentity.IsValidName(name)) return;
        OfflineUsernames.RemoveAll(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        OfflineUsernames.Insert(0, name);
        while (OfflineUsernames.Count > 8)
            OfflineUsernames.RemoveAt(OfflineUsernames.Count - 1);
    }

    public void Save()
    {
        AppStorage.Initialize();

        try
        {
            string json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(AppStorage.SettingsFile, json);
        }
        catch
        {
        }
    }
}
