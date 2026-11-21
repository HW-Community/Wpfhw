using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace wpfhw.Services;

public sealed class GameInstance : INotifyPropertyChanged
{
    private string _name = "新实例";
    private string _versionId = "";
    private string _loader = "vanilla";
    private string _gameVersion = "";
    private string? _javaPath;
    private int? _memoryMb;
    private string? _extraJvmArgs;
    private DateTime _lastPlayed;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name
    {
        get => _name;
        set { _name = value; OnPropertyChanged(); }
    }

    public string VersionId
    {
        get => _versionId;
        set
        {
            _versionId = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(VersionDisplay));
        }
    }

    public string Loader
    {
        get => _loader;
        set
        {
            _loader = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(VersionDisplay));
        }
    }

    /// <summary>实例对应的 Minecraft 版本号，例如 1.20.1；用于匹配下载内容。</summary>
    public string GameVersion
    {
        get => _gameVersion;
        set
        {
            _gameVersion = value ?? "";
            OnPropertyChanged();
        }
    }

    public string GameDir { get; set; } = "";

    public string? JavaPath
    {
        get => _javaPath;
        set { _javaPath = value; OnPropertyChanged(); OnPropertyChanged(nameof(JavaDisplay)); }
    }

    public int? MemoryMb
    {
        get => _memoryMb;
        set { _memoryMb = value; OnPropertyChanged(); OnPropertyChanged(nameof(MemoryDisplay)); }
    }

    public string? ExtraJvmArgs
    {
        get => _extraJvmArgs;
        set { _extraJvmArgs = value; OnPropertyChanged(); }
    }

    public DateTime LastPlayed
    {
        get => _lastPlayed;
        set { _lastPlayed = value; OnPropertyChanged(); OnPropertyChanged(nameof(LastPlayedDisplay)); }
    }

    [JsonIgnore]
    public string VersionDisplay => string.IsNullOrWhiteSpace(VersionId)
        ? "未安装版本" : $"{VersionId} · {Loader}";

    [JsonIgnore]
    public string MemoryDisplay => MemoryMb is int m ? $"{m} MB" : "跟随全局";

    [JsonIgnore]
    public string JavaDisplay => string.IsNullOrWhiteSpace(JavaPath) ? "跟随全局" : JavaPath;

    [JsonIgnore]
    public string LastPlayedDisplay => LastPlayed == default
        ? "尚未启动" : LastPlayed.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class InstanceStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly AppSettings _settings;
    private readonly string _file;

    public ObservableCollection<GameInstance> Items { get; } = new();
    public GameInstance? Selected { get; private set; }

    /// <summary>关闭版本隔离时所有实例共用的 game 目录。</summary>
    public string SharedGameDir => AppStorage.MinecraftDirectory;

    public event EventHandler? Changed;

    public InstanceStore(AppSettings settings)
    {
        _settings = settings;
        _file = Path.Combine(AppStorage.RootDirectory, "instances.json");
    }

    public void Load()
    {
        AppStorage.Initialize();
        Directory.CreateDirectory(SharedGameDir);
        try
        {
            if (File.Exists(_file))
            {
                var list = JsonSerializer.Deserialize<List<GameInstance>>(
                    File.ReadAllText(_file), JsonOptions) ?? new();
                foreach (var instance in list)
                {
                    if (string.IsNullOrWhiteSpace(instance.GameDir))
                        instance.GameDir = CreateGameDir();
                    if (string.IsNullOrWhiteSpace(instance.GameVersion))
                        instance.GameVersion = InferGameVersion(instance.Name, instance.VersionId);
                    Directory.CreateDirectory(instance.GameDir);
                    Items.Add(instance);
                }
            }
        }
        catch
        {
        }

        Selected = Items.FirstOrDefault(i => i.Id == _settings.SelectedInstanceId)
                   ?? Items.FirstOrDefault();
        if (Selected != null)
            _settings.SelectedInstanceId = Selected.Id;

        // 让官方启动器也能看到这些实例（版本 + 实例 gameDir）。
        foreach (var instance in Items)
            LauncherProfiles.Sync(instance);

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>当前设置下实例实际使用的 game 目录。</summary>
    public string GetGameDir(GameInstance instance)
    {
        string dir = _settings.VersionIsolation && !string.IsNullOrWhiteSpace(instance.GameDir)
            ? instance.GameDir
            : SharedGameDir;
        try { Directory.CreateDirectory(dir); }
        catch { }
        return dir;
    }

    public void Select(GameInstance? instance)
    {
        Selected = instance;
        _settings.SelectedInstanceId = instance?.Id ?? "";
        _settings.Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public GameInstance Create(string name, string versionId, string loader = "vanilla",
                               string gameVersion = "")
    {
        string dir = CreateGameDir();
        Directory.CreateDirectory(dir);
        string cleanName = string.IsNullOrWhiteSpace(name) ? "新实例" : name.Trim();
        var instance = new GameInstance
        {
            Name = cleanName,
            VersionId = versionId,
            Loader = string.IsNullOrWhiteSpace(loader) ? "vanilla" : loader,
            GameVersion = string.IsNullOrWhiteSpace(gameVersion)
                ? InferGameVersion(cleanName, versionId)
                : gameVersion,
            GameDir = dir
        };
        Items.Add(instance);
        Select(instance);
        Save();
        LauncherProfiles.Sync(instance);
        return instance;
    }

    public GameInstance EnsureForVersion(string versionId)
        => EnsureForProfile($"{versionId} 原版", versionId, "vanilla", versionId);

    public GameInstance EnsureForProfile(string name, string versionId, string loader,
                                         string gameVersion = "")
    {
        var existing = Items.FirstOrDefault(i =>
            i.VersionId == versionId &&
            string.Equals(i.Loader, loader, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            if (string.IsNullOrWhiteSpace(existing.GameVersion) && !string.IsNullOrWhiteSpace(gameVersion))
            {
                existing.GameVersion = gameVersion;
                Save();
            }
            Select(existing);
            LauncherProfiles.Sync(existing);
            return existing;
        }
        return Create(name, versionId, loader, gameVersion);
    }

    /// <summary>旧实例没有记录游戏版本时，从实例名或版本 ID 推断。</summary>
    private static string InferGameVersion(string name, string versionId)
    {
        var named = System.Text.RegularExpressions.Regex.Match(
            name ?? "", @"\b(\d+\.\d+(?:\.\d+)?)\b");
        if (named.Success) return named.Groups[1].Value;

        string id = versionId ?? "";

        // Fabric 的 profile ID 把加载器版本放在前面，游戏版本在最后。
        var all = System.Text.RegularExpressions.Regex.Matches(id, @"\d+\.\d+(?:\.\d+)?");
        if (all.Count == 0) return "";
        if (id.StartsWith("fabric-loader-", StringComparison.OrdinalIgnoreCase))
            return all[^1].Value;

        // NeoForge 的新版本号 21.1.x 对应游戏 1.21.1。
        if (id.StartsWith("neoforge-", StringComparison.OrdinalIgnoreCase))
        {
            var pair = System.Text.RegularExpressions.Regex.Match(id, @"neoforge-(\d+)\.(\d+)");
            if (pair.Success && int.TryParse(pair.Groups[1].Value, out int major))
            {
                // 47.x 是 NeoForge 在 1.20.1 上的旧编号。
                if (major == 47) return "1.20.1";
                if (major is >= 20 and < 47) return $"1.{major}.{pair.Groups[2].Value}";
            }
            return "";
        }

        // Forge / 原版 / OptiFine 的 ID 都以游戏版本开头。
        return all[0].Value;
    }

    public void Remove(GameInstance instance, bool deleteFiles = false)
    {
        if (deleteFiles)
        {
            try
            {
                if (Directory.Exists(instance.GameDir))
                    Directory.Delete(instance.GameDir, true);
            }
            catch (Exception ex)
            {
                AppStorage.Log($"Delete instance folder failed: {ex.Message}");
            }
        }

        Items.Remove(instance);
        if (Selected == instance)
            Select(Items.FirstOrDefault());
        else
            Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>实例使用的 Java 主版本要求（沿 inheritsFrom 找到原版版本 JSON），未知时为 0。</summary>
    public int RequiredJava(GameInstance instance)
        => ReadRequiredJava(instance.VersionId, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    private static int ReadRequiredJava(string versionId, HashSet<string> seen)
    {
        if (string.IsNullOrWhiteSpace(versionId) || !seen.Add(versionId)) return 0;
        try
        {
            string json = Path.Combine(AppServices.Versions.VersionsRoot, versionId,
                versionId + ".json");
            if (!File.Exists(json)) return 0;

            using var doc = JsonDocument.Parse(File.ReadAllText(json));
            var root = doc.RootElement;
            if (root.TryGetProperty("javaVersion", out var java) &&
                java.TryGetProperty("majorVersion", out var major))
                return major.GetInt32();

            if (root.TryGetProperty("inheritsFrom", out var parent))
                return ReadRequiredJava(parent.GetString() ?? "", seen);
        }
        catch
        {
        }
        return 0;
    }

    /// <summary>实例图标，跟随实例目录存放，删实例时一起删掉。</summary>
    private static string IconFile(GameInstance instance)
        => Path.Combine(instance.GameDir, "wpfhw-icon.png");

    public string? GetIcon(GameInstance instance)
    {
        try
        {
            string path = IconFile(instance);
            return File.Exists(path) ? path : null;
        }
        catch
        {
            return null;
        }
    }

    public void SetIconFromFile(GameInstance instance, string source)
    {
        try
        {
            Directory.CreateDirectory(instance.GameDir);
            File.Copy(source, IconFile(instance), true);
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Copy instance icon failed: {ex.Message}");
        }
    }

    public void Save()
    {
        try
        {
            AppStorage.Initialize();
            File.WriteAllText(_file, JsonSerializer.Serialize(Items, JsonOptions));
            _settings.SelectedInstanceId = Selected?.Id ?? "";
            _settings.Save();
        }
        catch
        {
        }
    }

    private static string CreateGameDir()
        => Path.Combine(AppStorage.MinecraftDirectory, "instances", Guid.NewGuid().ToString("N"));
}
