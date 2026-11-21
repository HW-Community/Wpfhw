using System.IO;

namespace wpfhw.Services;

/// <summary>
/// 实例目录结构。每个实例就是一份完整的游戏目录（和 .minecraft 同构），
/// 换一个实例目录就等于换了一份游戏文件，别的启动器也能直接识别。
/// </summary>
public static class InstanceFolders
{
    public const string Mods = "mods";
    public const string ResourcePacks = "resourcepacks";
    public const string Datapacks = "datapacks";
    public const string ShaderPacks = "shaderpacks";

    /// <summary>安装实例时补齐的标准目录；mods 只对能装 mod 的版本建。</summary>
    public static void EnsureCore(string gameDir, bool withMods)
    {
        try
        {
            Directory.CreateDirectory(gameDir);
            Directory.CreateDirectory(Path.Combine(gameDir, Datapacks));
            Directory.CreateDirectory(Path.Combine(gameDir, ResourcePacks));
            Directory.CreateDirectory(Path.Combine(gameDir, ShaderPacks));
            if (withMods)
                Directory.CreateDirectory(Path.Combine(gameDir, Mods));
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Create instance folders failed ({gameDir}): {ex.Message}");
        }
    }

    /// <summary>该类内容在实例里的固定目录；没有固定目录的类型返回 null。</summary>
    public static string? FolderFor(string projectType, string? gameDir)
    {
        if (string.IsNullOrWhiteSpace(gameDir)) return null;
        return projectType switch
        {
            Mods => Path.Combine(gameDir, Mods),
            ResourcePacks => Path.Combine(gameDir, ResourcePacks),
            Datapacks => Path.Combine(gameDir, Datapacks),
            ShaderPacks => Path.Combine(gameDir, ShaderPacks),
            _ => null
        };
    }
}
