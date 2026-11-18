using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace wpfhw.Services;

public sealed class VersionManifest
{
    public LatestVersions? Latest { get; set; }
    public List<MinecraftVersionSummary> Versions { get; set; } = new();
}

public sealed class LatestVersions
{
    public string Release { get; set; } = "";
    public string Snapshot { get; set; } = "";
}

public sealed class MinecraftVersionSummary
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTime ReleaseTime { get; set; }
    public DateTime Time { get; set; }

    [JsonIgnore] public bool IsRelease => Type == "release";
    [JsonIgnore] public bool IsSnapshot => Type == "snapshot";
    [JsonIgnore] public bool Installed { get; set; }
    [JsonIgnore] public string ReleaseDisplay => ReleaseTime.ToLocalTime().ToString("yyyy-MM-dd");
    [JsonIgnore] public string TypeDisplay => Type switch
    {
        "release" => "正式版",
        "snapshot" => "快照",
        "old_beta" => "旧测试版",
        "old_alpha" => "旧预览版",
        _ => Type
    };
}

public sealed class MinecraftVersionJson
{
    public string Id { get; set; } = "";
    public string? InheritsFrom { get; set; }
    public string? MainClass { get; set; }
    public string? Type { get; set; }
    public string? Assets { get; set; }
    public AssetIndexInfo? AssetIndex { get; set; }
    public MinecraftDownloads? Downloads { get; set; }
    public List<MinecraftLibrary> Libraries { get; set; } = new();
    public MinecraftArguments? Arguments { get; set; }
    public string? MinecraftArguments { get; set; }
    public JavaVersionInfo? JavaVersion { get; set; }
    public MinecraftLogging? Logging { get; set; }
    public List<MinecraftLibrary>? MavenFiles { get; set; }
    public string? Jar { get; set; }
}

/// <summary>NeoForge 版本项（来自 maven-metadata.xml 的版本列表）。</summary>
public sealed class NeoForgeBuild
{
    public required string Version { get; init; }
    public required string McVersion { get; init; }
}

public sealed class MinecraftLogging
{
    public LoggingClient? Client { get; set; }
}

public sealed class LoggingClient
{
    public LoggingFile? File { get; set; }
}

public sealed class LoggingFile
{
    public string Id { get; set; } = "";
    public long Size { get; set; }
    public string? Url { get; set; }
}

public sealed class MinecraftDownloads
{
    public MinecraftArtifact? Client { get; set; }
    public MinecraftArtifact? Server { get; set; }
}

public sealed class MinecraftArtifact
{
    public string? Path { get; set; }
    public string? Sha1 { get; set; }
    public long Size { get; set; }
    public string? Url { get; set; }
}

public sealed class AssetIndexInfo
{
    public string Id { get; set; } = "";
    public string? Sha1 { get; set; }
    public long Size { get; set; }
    public long TotalSize { get; set; }
    public string? Url { get; set; }
}

public sealed class MinecraftLibrary
{
    public string Name { get; set; } = "";
    public string? Url { get; set; }
    public MinecraftLibraryDownloads? Downloads { get; set; }
    public Dictionary<string, string>? Natives { get; set; }
    public List<MinecraftRule>? Rules { get; set; }

    public string? ArtifactPath => Downloads?.Artifact?.Path ?? MavenPath(Name);

    public static string? MavenPath(string name)
    {
        string[] parts = name.Split(':');
        if (parts.Length < 3) return null;
        string group = parts[0].Replace('.', '/');
        string artifact = parts[1];
        string version = parts[2];
        string? classifier = parts.Length > 3 ? parts[3] : null;
        string file = classifier == null
            ? $"{artifact}-{version}.jar"
            : $"{artifact}-{version}-{classifier}.jar";
        return $"{group}/{artifact}/{version}/{file}";
    }
}

public sealed class MinecraftLibraryDownloads
{
    public MinecraftArtifact? Artifact { get; set; }
    public Dictionary<string, MinecraftArtifact>? Classifiers { get; set; }
}

public sealed class MinecraftArguments
{
    public List<JsonElement> Game { get; set; } = new();
    public List<JsonElement> Jvm { get; set; } = new();
}

public sealed class JavaVersionInfo
{
    public string? Component { get; set; }
    public int MajorVersion { get; set; }
}

public sealed class MinecraftRule
{
    public string? Action { get; set; }
    public MinecraftOsRule? Os { get; set; }
    public Dictionary<string, bool>? Features { get; set; }
}

public sealed class MinecraftOsRule
{
    public string? Name { get; set; }
    public string? Arch { get; set; }
    public string? Version { get; set; }
}

public static class MinecraftRules
{
    public const string CurrentOs = "windows";
    public const string CurrentArch = "x86_64";

    public static bool IsAllowed(List<MinecraftRule>? rules)
    {
        if (rules == null || rules.Count == 0) return true;

        bool allowed = false;
        foreach (var rule in rules)
        {
            if (Matches(rule))
                allowed = string.Equals(rule.Action, "allow", StringComparison.OrdinalIgnoreCase);
        }
        return allowed;
    }

    public static bool Matches(MinecraftRule rule)
    {
        if (rule.Os != null)
        {
            if (!string.IsNullOrWhiteSpace(rule.Os.Name) &&
                !string.Equals(rule.Os.Name, CurrentOs, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!string.IsNullOrWhiteSpace(rule.Os.Arch) &&
                !string.Equals(rule.Os.Arch, CurrentArch, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!string.IsNullOrWhiteSpace(rule.Os.Version))
            {
                try
                {
                    if (!Regex.IsMatch(Environment.OSVersion.VersionString, rule.Os.Version))
                        return false;
                }
                catch
                {
                    return false;
                }
            }
        }

        if (rule.Features != null)
        {
            foreach (var feature in rule.Features)
            {
                if (feature.Value)
                    return false;
            }
        }

        return true;
    }

    public static string? NativeClassifier(MinecraftLibrary library)
    {
        if (library.Natives == null) return null;
        if (!library.Natives.TryGetValue("windows", out string? key) || string.IsNullOrWhiteSpace(key))
            return null;
        return key.Replace("${arch}", "64");
    }
}
