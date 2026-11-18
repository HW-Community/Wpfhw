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

    public GameInstance Create(string name, string versionId, string loader = "vanilla")
    {
        string dir = CreateGameDir();
        Directory.CreateDirectory(dir);
        var instance = new GameInstance
        {
            Name = string.IsNullOrWhiteSpace(name) ? "新实例" : name.Trim(),
            VersionId = versionId,
            Loader = string.IsNullOrWhiteSpace(loader) ? "vanilla" : loader,
            GameDir = dir
        };
        Items.Add(instance);
        Select(instance);
        Save();
        LauncherProfiles.Sync(instance);
        return instance;
    }

    public GameInstance EnsureForVersion(string versionId)
        => EnsureForProfile($"{versionId} 原版", versionId, "vanilla");

    public GameInstance EnsureForProfile(string name, string versionId, string loader)
    {
        var existing = Items.FirstOrDefault(i =>
            i.VersionId == versionId &&
            string.Equals(i.Loader, loader, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            Select(existing);
            LauncherProfiles.Sync(existing);
            return existing;
        }
        return Create(name, versionId, loader);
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

    /// <summary>实例使用的 Java 主版本要求（来自版本 JSON），未知时为 0。</summary>
    public int RequiredJava(GameInstance instance)
    {
        try
        {
            string json = Path.Combine(AppServices.Versions.VersionsRoot, instance.VersionId,
                instance.VersionId + ".json");
            if (!File.Exists(json)) return 0;
            using var doc = JsonDocument.Parse(File.ReadAllText(json));
            if (doc.RootElement.TryGetProperty("javaVersion", out var java) &&
                java.TryGetProperty("majorVersion", out var major))
                return major.GetInt32();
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
