using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace wpfhw.Services;

/// <summary>
/// 把实例写进 .minecraft/launcher_profiles.json，官方启动器和其他读取该文件的启动器
/// 能直接看到这个实例，并按实例目录启动。
/// </summary>
public static class LauncherProfiles
{
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true
    };

    public static void Sync(GameInstance instance)
    {
        if (string.IsNullOrWhiteSpace(instance.VersionId)) return;

        lock (Gate)
        {
            SyncCore(instance);
        }
    }

    private static void SyncCore(GameInstance instance)
    {
        try
        {
            AppStorage.Initialize();
            string path = Path.Combine(AppStorage.MinecraftDirectory, "launcher_profiles.json");

            JsonObject root;
            if (File.Exists(path))
            {
                root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? NewRoot();
            }
            else
            {
                root = NewRoot();
            }

            if (root["profiles"] is not JsonObject profiles)
            {
                profiles = new JsonObject();
                root["profiles"] = profiles;
            }

            string key = "wpfhw-" + instance.Id;
            profiles[key] = new JsonObject
            {
                ["name"] = instance.Name,
                ["type"] = "custom",
                ["lastVersionId"] = instance.VersionId,
                ["gameDir"] = instance.GameDir
            };

            root["settings"] ??= new JsonObject();
            root["version"] ??= 3;

            File.WriteAllText(path, root.ToJsonString(WriteOptions));
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Sync launcher_profiles.json failed: {ex.Message}");
        }
    }

    private static JsonObject NewRoot() => new()
    {
        ["profiles"] = new JsonObject(),
        ["settings"] = new JsonObject(),
        ["version"] = 3
    };
}
