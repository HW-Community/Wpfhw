using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace wpfhw.Services;

/// <param name="Message">主进度文字，例如「下载资源文件」。</param>
/// <param name="Percent">整体百分比（0-100）。</param>
/// <param name="Sub">子步骤文字，例如「资源文件 1234/5678」。</param>
public sealed record InstallProgress(string Message, double Percent, string? Sub = null);

/// <summary>原版安装过程中的一个下载片段，用于并行分块调度与进度统计。</summary>
internal sealed record InstallJob(IReadOnlyList<string> Urls, string Path, long Size, string? Sha1,
                                  double Weight, string Category, Action Tick);

public sealed class AssetIndexFile
{
    public Dictionary<string, AssetObject> Objects { get; set; } = new();
}

public sealed class AssetObject
{
    public string Hash { get; set; } = "";
    public long Size { get; set; }
}

public sealed class FabricLoaderEntry
{
    public FabricLoaderInfo Loader { get; set; } = new();
}

public sealed class FabricLoaderInfo
{
    public string Version { get; set; } = "";
    public bool Stable { get; set; }
}

public sealed class ForgePromotions
{
    public Dictionary<string, string> Promos { get; set; } = new();
}

public sealed class ForgeBuildEntry
{
    public string Version { get; set; } = "";
    public long Build { get; set; }
    public string McVersion { get; set; } = "";
}

public sealed class OptiFineBuildEntry
{
    [JsonPropertyName("_id")]
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public string Patch { get; set; } = "";
    public string Filename { get; set; } = "";
    public string Forge { get; set; } = "";
    public string McVersion { get; set; } = "";

    public string DisplayVersion => $"{Type}_{Patch}";
}

public sealed partial class MinecraftVersionService
{
    private const string OfficialManifest = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";
    private const string BmclapiRoot = "https://bmclapi2.bangbang93.com";
    private const string BmclapiManifest = BmclapiRoot + "/mc/game/version_manifest_v2.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    private readonly HttpClient _http;
    private readonly AppSettings _settings;
    private readonly DownloadService _downloads;
    private VersionManifest? _manifest;
    private DownloadSource _manifestSource;

    public string GameRoot => AppStorage.MinecraftDirectory;
    public string VersionsRoot => Path.Combine(GameRoot, "versions");
    public string LibrariesRoot => Path.Combine(GameRoot, "libraries");
    public string AssetsRoot => Path.Combine(GameRoot, "assets");

    private bool UseBmclapi => _settings.DownloadSource == DownloadSource.Bmclapi;

    public MinecraftVersionService(HttpClient http, AppSettings settings, DownloadService downloads)
    {
        _http = http;
        _settings = settings;
        _downloads = downloads;
    }

    public void InvalidateManifest() => _manifest = null;

    public async Task<VersionManifest> GetManifestAsync(CancellationToken ct = default)
    {
        if (_manifest != null && _manifestSource == _settings.DownloadSource)
            return _manifest;

        string primary = UseBmclapi ? BmclapiManifest : OfficialManifest;
        string fallback = UseBmclapi ? OfficialManifest : BmclapiManifest;
        AppStorage.Log($"Version manifest source: {primary}");
        string json;
        try
        {
            json = await GetStringWithTimeoutAsync(primary, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            AppStorage.Log($"Version manifest fallback: {primary} -> {fallback}");
            json = await GetStringWithTimeoutAsync(fallback, ct);
        }

        _manifest = JsonSerializer.Deserialize<VersionManifest>(json, JsonOptions)
                    ?? new VersionManifest();
        _manifestSource = _settings.DownloadSource;
        return _manifest;
    }

    private async Task<string> GetStringWithTimeoutAsync(string url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        return await _http.GetStringAsync(url, timeout.Token);
    }

    public async Task<MinecraftVersionJson> GetVersionJsonAsync(string versionId, CancellationToken ct = default)
    {
        string path = Path.Combine(VersionsRoot, versionId, $"{versionId}.json");
        if (!File.Exists(path))
        {
            var manifest = await GetManifestAsync(ct);
            var summary = manifest.Versions.FirstOrDefault(v => v.Id == versionId)
                          ?? throw new InvalidOperationException($"未找到版本 {versionId}");
            string bmclapi = $"{BmclapiRoot}/version/{Uri.EscapeDataString(versionId)}/json";
            await _downloads.EnsureFileAsync(Mirrors(summary.Url, bmclapi), path, 0, null, ct);
        }

        string json = await File.ReadAllTextAsync(path, ct);
        return JsonSerializer.Deserialize<MinecraftVersionJson>(json, JsonOptions)
               ?? throw new InvalidOperationException($"版本 JSON 无效：{versionId}");
    }

    public IEnumerable<string> GetInstalledVersionIds()
    {
        if (!Directory.Exists(VersionsRoot)) yield break;
        foreach (string dir in Directory.EnumerateDirectories(VersionsRoot))
        {
            string id = Path.GetFileName(dir);
            if (IsInstalled(id))
                yield return id;
        }
    }

    public bool IsInstalled(string versionId)
    {
        if (string.IsNullOrWhiteSpace(versionId)) return false;
        string dir = Path.Combine(VersionsRoot, versionId);
        string jsonPath = Path.Combine(dir, $"{versionId}.json");
        if (!File.Exists(Path.Combine(dir, ".installed")) || !File.Exists(jsonPath))
            return false;
        if (File.Exists(Path.Combine(dir, $"{versionId}.jar")))
            return true;

        try
        {
            var version = JsonSerializer.Deserialize<MinecraftVersionJson>(
                File.ReadAllText(jsonPath), JsonOptions);
            return !string.IsNullOrWhiteSpace(version?.InheritsFrom)
                   && IsInstalled(version.InheritsFrom);
        }
        catch
        {
            return false;
        }
    }



    public async Task<bool> InstallFabricApiAsync(string gameVersion, string gameDir,
                                                  IProgress<InstallProgress>? progress,
                                                  CancellationToken ct)
    {
        progress?.Report(new InstallProgress("正在查找适配的 Fabric API...", 98));
        string versions = Uri.EscapeDataString($"[\"{gameVersion}\"]");
        string loaders = Uri.EscapeDataString("[\"fabric\"]");
        string url = $"https://api.modrinth.com/v2/project/fabric-api/version" +
                     $"?game_versions={versions}&loaders={loaders}";

        List<ModVersion>? list;
        try
        {
            string json = await GetStringWithTimeoutAsync(url, ct);
            list = JsonSerializer.Deserialize<List<ModVersion>>(json, JsonOptions);
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Fabric API lookup failed: {ex.Message}");
            return false;
        }

        var version = list?.FirstOrDefault();
        var file = version?.Files.FirstOrDefault(f => f.IsPrimary)
                   ?? version?.Files.FirstOrDefault();
        if (file == null)
            return false;

        string mods = Path.Combine(gameDir, "mods");
        Directory.CreateDirectory(mods);
        foreach (string old in Directory.EnumerateFiles(mods, "fabric-api-*.jar"))
        {
            try { File.Delete(old); } catch { }
        }
        string dest = Path.Combine(mods, DownloadIO.SanitizeFileName(file.FileName));
        progress?.Report(new InstallProgress("下载 Fabric API...", 99));
        await _downloads.EnsureFileAsync(new[] { file.Url }, dest, 0, null, ct);
        progress?.Report(new InstallProgress($"Fabric API 已安装：{file.FileName}", 100));
        return true;
    }

    public async Task<List<ForgeBuildEntry>> GetForgeVersionsAsync(
        string minecraftVersion, CancellationToken ct)
    {
        string json = await GetStringWithTimeoutAsync(
            $"{BmclapiRoot}/forge/minecraft/{Uri.EscapeDataString(minecraftVersion)}", ct);
        var list = JsonSerializer.Deserialize<List<ForgeBuildEntry>>(json, JsonOptions)
                   ?? new List<ForgeBuildEntry>();
        return list.OrderByDescending(x => x.Build).ToList();
    }

    public async Task<List<OptiFineBuildEntry>> GetOptiFineVersionsAsync(
        string minecraftVersion, CancellationToken ct)
    {
        string json = await GetStringWithTimeoutAsync(
            $"{BmclapiRoot}/optifine/{Uri.EscapeDataString(minecraftVersion)}", ct);
        var list = JsonSerializer.Deserialize<List<OptiFineBuildEntry>>(json, JsonOptions)
                   ?? new List<OptiFineBuildEntry>();
        return list.OrderByDescending(x => x.Id, StringComparer.Ordinal).ToList();
    }
}
