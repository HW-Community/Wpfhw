using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace wpfhw.Services;

/// <summary>整合包声明的加载器依赖。</summary>
public sealed record ModpackLoader(string Kind, string Version)
{
    public bool IsVanilla => Kind == "vanilla";
    public string Display => Kind switch
    {
        "fabric" => $"Fabric {Version}",
        "forge" => $"Forge {Version}",
        "neoforge" => $"NeoForge {Version}",
        "quilt" => $"Quilt {Version}",
        _ => ""
    };
}

/// <summary>
/// 整合包导入。支持 .mrpack（Modrinth）、CurseForge 导出包、MultiMC/PCL 导出的整合包，
/// 以及任何带 mods / config / .minecraft 的普通压缩包；都不是时再提示用户。
/// 整个过程放在任务管理里执行，可以取消、可以重试。
/// </summary>
public sealed class ModpackInstaller
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    public DownloadTask Import(string archivePath)
    {
        var task = AppServices.Tasks.Add(Path.GetFileName(archivePath), "整合包");
        var work = AppServices.Downloads.RunTask(
            task,
            ct => InstallAsync(archivePath, task, ct),
            exclusive: false,
            retry: ct => InstallAsync(archivePath, task, ct));

        work.ContinueWith(t =>
        {
            if (t.Exception != null)
                AppStorage.Log($"Modpack import failed: {t.Exception.GetBaseException().Message}");
        }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);

        return task;
    }

    private async Task InstallAsync(string archivePath, DownloadTask task, CancellationToken ct)
    {
        if (!File.Exists(archivePath))
            throw new InvalidOperationException("找不到整合包文件");

        string staging = Path.Combine(Path.GetTempPath(), "wpfhw-modpack", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            task.Report(1, "正在解压整合包...");
            await Task.Run(() => ZipFile.ExtractToDirectory(archivePath, staging, true), ct);

            string root = FindContentRoot(staging);
            string fallbackName = Path.GetFileNameWithoutExtension(archivePath);
            var progress = new DownloadService.TaskProgress(task, 2, 100);

            string? mrpack = FindFile(root, "modrinth.index.json", 3);
            if (mrpack != null)
            {
                await InstallModrinthAsync(mrpack, root, fallbackName, task, progress, ct);
                return;
            }

            string? manifest = FindFile(root, "manifest.json", 2);
            if (manifest != null &&
                Directory.Exists(Path.Combine(Path.GetDirectoryName(manifest)!, "minecraft")))
            {
                await InstallCurseForgeAsync(manifest, fallbackName, task, progress, ct);
                return;
            }

            string? mmc = FindFile(root, "mmc-pack.json", 2)
                          ?? FindFile(root, "pack.json", 2)
                          ?? FindFile(root, "instance.cfg", 2);
            if (mmc != null)
            {
                await InstallLauncherPackAsync(mmc, fallbackName, task, progress, ct);
                return;
            }

            await InstallPlainAsync(root, fallbackName, task, progress, ct);
        }
        catch (InvalidDataException)
        {
            throw new InvalidOperationException("这个文件不是可解压的整合包压缩格式");
        }
        finally
        {
            try { Directory.Delete(staging, true); } catch { }
        }
    }

    #region Modrinth (.mrpack)

    private sealed class MrpackIndex
    {
        public string Name { get; set; } = "";
        public Dictionary<string, string> Dependencies { get; set; } = new();
        public List<MrpackFile> Files { get; set; } = new();
    }

    private sealed class MrpackFile
    {
        public string Path { get; set; } = "";
        public Dictionary<string, string> Hashes { get; set; } = new();
        public List<string> Downloads { get; set; } = new();
        public long FileSize { get; set; }
        public MrpackEnv? Env { get; set; }
    }

    private sealed class MrpackEnv
    {
        public string? Client { get; set; }
        public string? Server { get; set; }
    }

    private async Task InstallModrinthAsync(string indexPath, string root, string fallbackName,
                                            DownloadTask task, IProgress<InstallProgress> progress,
                                            CancellationToken ct)
    {
        var index = JsonSerializer.Deserialize<MrpackIndex>(File.ReadAllText(indexPath), JsonOptions)
                    ?? throw new InvalidOperationException("modrinth.index.json 内容无效");
        if (!index.Dependencies.TryGetValue("minecraft", out string? mcVersion) ||
            string.IsNullOrWhiteSpace(mcVersion))
            throw new InvalidOperationException("整合包没有声明 Minecraft 版本");

        string name = string.IsNullOrWhiteSpace(index.Name) ? fallbackName : index.Name;
        var loader = ReadLoader(index.Dependencies);

        var instance = await PrepareInstanceAsync(mcVersion, loader, name, progress, ct);
        task.ResultDir = instance.GameDir;
        string gameDir = instance.GameDir;

        // 只跳过“服务端专用”的文件，其余（含客户端可选）一并安装。
        var files = index.Files
            .Where(f => f.Downloads.Count > 0)
            .Where(f => !string.Equals(f.Env?.Client, "unsupported", StringComparison.OrdinalIgnoreCase))
            .ToList();

        int done = 0;
        await Parallel.ForEachAsync(files,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, AppServices.Downloads.MaxThreads),
                CancellationToken = ct
            },
            async (file, token) =>
            {
                string relative = SafeRelative(gameDir, file.Path);
                if (relative.Length > 0)
                {
                    file.Hashes.TryGetValue("sha1", out string? sha1);
                    await AppServices.Downloads.EnsureFileAsync(file.Downloads, relative,
                        file.FileSize, string.IsNullOrWhiteSpace(sha1) ? null : sha1, token);
                }

                int current = Interlocked.Increment(ref done);
                progress.Report(new InstallProgress("下载整合包文件",
                    5 + 90.0 * current / Math.Max(1, files.Count), $"{current}/{files.Count} 文件"));
            });

        progress.Report(new InstallProgress("复制整合包配置...", 96));
        foreach (string folder in new[] { "overrides", "client-overrides" })
        {
            string source = Path.Combine(root, folder);
            if (Directory.Exists(source)) CopyDirectory(source, gameDir);
        }

        task.Report(100, $"已安装实例：{name}");
    }

    #endregion

    #region CurseForge

    private sealed class CurseManifest
    {
        public string Name { get; set; } = "";
        public MinecraftSection? Minecraft { get; set; }
        public List<CurseFile> Files { get; set; } = new();
    }

    private sealed class MinecraftSection
    {
        public string Version { get; set; } = "";
        public List<CurseModLoader> ModLoaders { get; set; } = new();
    }

    private sealed class CurseModLoader
    {
        public string Id { get; set; } = "";
        public bool Primary { get; set; }
    }

    private sealed class CurseFile
    {
        public long ProjectID { get; set; }
        public long FileID { get; set; }
        public string? FileName { get; set; }
        public string? Url { get; set; }
    }

    private async Task InstallCurseForgeAsync(string manifestPath, string fallbackName, DownloadTask task,
                                              IProgress<InstallProgress> progress, CancellationToken ct)
    {
        var manifest = JsonSerializer.Deserialize<CurseManifest>(File.ReadAllText(manifestPath), JsonOptions)
                       ?? throw new InvalidOperationException("manifest.json 内容无效");
        string mcVersion = manifest.Minecraft?.Version ?? "";
        if (string.IsNullOrWhiteSpace(mcVersion))
            throw new InvalidOperationException("整合包没有声明 Minecraft 版本");

        var primary = manifest.Minecraft?.ModLoaders?.FirstOrDefault(m => m.Primary)
                      ?? manifest.Minecraft?.ModLoaders?.FirstOrDefault();
        var loader = ParseLauncherLoader(primary?.Id ?? "");
        string name = string.IsNullOrWhiteSpace(manifest.Name) ? fallbackName : manifest.Name;

        var instance = await PrepareInstanceAsync(mcVersion, loader, name, progress, ct);
        string packRoot = Path.GetDirectoryName(manifestPath)!;
        string minecraftRoot = Path.Combine(packRoot, "minecraft");

        progress.Report(new InstallProgress("复制整合包配置...", 88));
        CopyDirectory(Path.Combine(minecraftRoot, "overrides"), instance.GameDir);
        CopyDirectory(Path.Combine(packRoot, "overrides"), instance.GameDir);
        CopyDirectory(Path.Combine(minecraftRoot, "mods"), Path.Combine(instance.GameDir, "mods"));

        var files = manifest.Files.Where(f => !string.IsNullOrWhiteSpace(f.Url)).ToList();
        int missing = 0;
        int done = 0;
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            string fileName = DownloadIO.SanitizeFileName(
                string.IsNullOrWhiteSpace(file.FileName) ? $"mod-{file.ProjectID}-{file.FileID}.jar" : file.FileName);
            string dest = SafeRelative(instance.GameDir, "mods/" + fileName);
            try
            {
                await AppServices.Downloads.EnsureFileAsync(new[] { file.Url! }, dest, 0, null, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppStorage.Log($"CurseForge file failed ({file.FileName}): {ex.Message}");
                missing++;
            }

            int current = Interlocked.Increment(ref done);
            progress.Report(new InstallProgress("下载整合包模组", 5 + 90.0 * current / files.Count,
                $"{current}/{files.Count} 文件"));
        }

        task.ResultDir = instance.GameDir;
        task.Report(100, missing == 0
            ? $"已安装实例：{name}"
            : $"已安装实例：{name}，{missing} 个模组需手动下载");
    }

    #endregion

    #region 其它启动器导出的整合包

    private sealed class LauncherPack
    {
        public List<LauncherComponent> Components { get; set; } = new();
    }

    private sealed class LauncherComponent
    {
        public string Uid { get; set; } = "";
        public string Version { get; set; } = "";
    }

    private async Task InstallLauncherPackAsync(string marker, string fallbackName, DownloadTask task,
                                                IProgress<InstallProgress> progress, CancellationToken ct)
    {
        string baseDir = Path.GetDirectoryName(marker)!;
        string name = fallbackName;
        string mcVersion = "";
        var loader = new ModpackLoader("vanilla", "");

        string? packJson = Path.Combine(baseDir, "pack.json");
        string? mmcJson = Path.Combine(baseDir, "mmc-pack.json");
        var components = (File.Exists(packJson)
                             ? JsonSerializer.Deserialize<LauncherPack>(File.ReadAllText(packJson), JsonOptions)
                             : null)?.Components
                         ?? (File.Exists(mmcJson)
                             ? JsonSerializer.Deserialize<LauncherPack>(File.ReadAllText(mmcJson), JsonOptions)
                             : null)?.Components;

        foreach (var component in components ?? new List<LauncherComponent>())
        {
            switch (component.Uid.ToLowerInvariant())
            {
                case "net.minecraft":
                    mcVersion = component.Version;
                    break;
                case "net.fabricmc.fabric-loader":
                    loader = new ModpackLoader("fabric", component.Version);
                    break;
                case "net.minecraftforge":
                    loader = new ModpackLoader("forge", component.Version);
                    break;
                case "net.neoforged":
                    loader = new ModpackLoader("neoforge", component.Version);
                    break;
            }
        }

        string? cfg = FindFile(baseDir, "instance.cfg", 1);
        if (cfg != null)
        {
            try
            {
                foreach (string line in File.ReadAllLines(cfg))
                {
                    if (!line.StartsWith("name=", StringComparison.OrdinalIgnoreCase)) continue;
                    string value = line[5..].Trim();
                    if (value.Length > 0) name = value;
                }
            }
            catch
            {
            }
        }

        if (string.IsNullOrWhiteSpace(mcVersion))
            throw new InvalidOperationException("整合包没有声明 Minecraft 版本");

        var instance = await PrepareInstanceAsync(mcVersion, loader, name, progress, ct);
        task.ResultDir = instance.GameDir;

        progress.Report(new InstallProgress("复制整合包文件...", 90));
        string minecraftDir = Path.Combine(baseDir, ".minecraft");
        if (Directory.Exists(minecraftDir))
        {
            CopyDirectory(minecraftDir, instance.GameDir);
        }
        else
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(baseDir))
            {
                string fileName = Path.GetFileName(entry);
                if (fileName is "mmc-pack.json" or "instance.cfg" or "pack.json" or ".minecraft") continue;
                if (Directory.Exists(entry)) CopyDirectory(entry, Path.Combine(instance.GameDir, fileName));
                else TryCopy(entry, Path.Combine(instance.GameDir, fileName));
            }
        }

        task.Report(100, $"已安装实例：{name}");
    }

    #endregion

    #region 普通压缩包

    private async Task InstallPlainAsync(string root, string name, DownloadTask task,
                                         IProgress<InstallProgress> progress, CancellationToken ct)
    {
        string source = Directory.Exists(Path.Combine(root, ".minecraft"))
            ? Path.Combine(root, ".minecraft") : root;

        bool looksLikePack = Directory.Exists(Path.Combine(source, "mods"))
                             || Directory.Exists(Path.Combine(source, "config"))
                             || Directory.Exists(Path.Combine(source, "resourcepacks"));
        if (!looksLikePack)
            throw new InvalidOperationException("无法识别这个整合包，里面既没有整合包清单，也没有 mods 或 config 文件夹");

        string mcVersion = DetectVersion(source) ?? "";
        if (string.IsNullOrWhiteSpace(mcVersion))
        {
            mcVersion = AppServices.Versions.GetInstalledVersionIds()
                .OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault() ?? "";
            if (mcVersion.Length == 0)
                throw new InvalidOperationException("整合包没有声明游戏版本，请先在下载页安装一个版本再导入");
        }

        var instance = await PrepareInstanceAsync(mcVersion, new ModpackLoader("vanilla", ""), name, progress, ct);

        progress.Report(new InstallProgress("复制整合包文件...", 70));
        CopyDirectory(source, instance.GameDir);
        task.ResultDir = instance.GameDir;
        task.Report(100, $"已安装实例：{name}");
    }

    private static string? DetectVersion(string dir)
    {
        try
        {
            string manifest = Path.Combine(dir, "version.json");
            if (!File.Exists(manifest)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
            return doc.RootElement.TryGetProperty("id", out var id) ? id.GetString() : null;
        }
        catch
        {
            return null;
        }
    }

    #endregion

    #region 公共

    /// <summary>装好原版与加载器，建出实例目录，返回实例。</summary>
    private async Task<GameInstance> PrepareInstanceAsync(string mcVersion, ModpackLoader loader, string name,
                                                         IProgress<InstallProgress> progress, CancellationToken ct)
    {
        var versions = AppServices.Versions;
        var summary = new MinecraftVersionSummary { Id = mcVersion };
        JavaProvisioner.QueueIfMissing(JavaProvisioner.RequiredForMinecraft(mcVersion));
        progress.Report(new InstallProgress($"准备安装 {name}", 2));

        if (!versions.IsInstalled(mcVersion))
        {
            var manifest = await versions.GetManifestAsync(ct);
            var found = manifest.Versions.FirstOrDefault(v => v.Id == mcVersion)
                        ?? throw new InvalidOperationException($"游戏版本 {mcVersion} 不存在");
            summary = found;
            await versions.InstallAsync(summary, true, progress, ct);
        }

        string versionId = loader.Kind switch
        {
            "fabric" => await versions.InstallFabricLoaderAsync(summary, loader.Version, progress, ct),
            "forge" => await versions.InstallForgeAsync(summary, loader.Version, progress, ct),
            "neoforge" => await versions.InstallNeoForgeAsync(summary, loader.Version, progress, ct),
            "quilt" => throw new InvalidOperationException("暂不支持 Quilt 加载器"),
            _ => mcVersion
        };

        string loaderName = loader.IsVanilla ? "vanilla" : loader.Kind;
        var existing = AppServices.Instances.Items.FirstOrDefault(i =>
            i.VersionId == versionId && string.Equals(i.Loader, loaderName, StringComparison.OrdinalIgnoreCase));
        var instance = existing ?? AppServices.Instances.Create(name, versionId, loaderName, mcVersion);
        InstanceFolders.EnsureCore(instance.GameDir, !loader.IsVanilla);
        return instance;
    }

    private static ModpackLoader ReadLoader(Dictionary<string, string> dependencies)
    {
        if (dependencies.TryGetValue("fabric-loader", out string? fabric))
            return new ModpackLoader("fabric", fabric);
        if (dependencies.TryGetValue("forge", out string? forge))
            return new ModpackLoader("forge", forge);
        if (dependencies.TryGetValue("neoforge", out string? neo))
            return new ModpackLoader("neoforge", neo);
        if (dependencies.TryGetValue("quilt-loader", out string? quilt))
            return new ModpackLoader("quilt", quilt);
        return new ModpackLoader("vanilla", "");
    }

    /// <summary>CurseForge 的加载器 id 形如 fabric-0.15.11 / forge-47.2.0 / neoforge-21.1.80。</summary>
    private static ModpackLoader ParseLauncherLoader(string id)
    {
        int dash = id.IndexOf('-');
        if (dash <= 0) return new ModpackLoader("vanilla", "");
        string kind = id[..dash].ToLowerInvariant();
        string version = id[(dash + 1)..];
        return kind is "fabric" or "forge" or "neoforge" or "quilt"
            ? new ModpackLoader(kind, version)
            : new ModpackLoader("vanilla", "");
    }

    /// <summary>压缩包里常常多套一层文件夹，找出真正的内容根目录。</summary>
    private static string FindContentRoot(string dir)
    {
        for (int depth = 0; depth < 3; depth++)
        {
            if (HasPackMarker(dir)) return dir;
            string[] children;
            string[] files;
            try
            {
                children = Directory.GetDirectories(dir);
                files = Directory.GetFiles(dir);
            }
            catch
            {
                return dir;
            }

            string[] realChildren = children.Where(c => Path.GetFileName(c) != "__MACOSX").ToArray();
            if (realChildren.Length != 1 || files.Length > 0) return dir;
            dir = realChildren[0];
        }
        return dir;
    }

    private static bool HasPackMarker(string dir)
        => File.Exists(Path.Combine(dir, "modrinth.index.json"))
           || File.Exists(Path.Combine(dir, "manifest.json"))
           || File.Exists(Path.Combine(dir, "mmc-pack.json"))
           || File.Exists(Path.Combine(dir, "instance.cfg"))
           || Directory.Exists(Path.Combine(dir, "mods"))
           || Directory.Exists(Path.Combine(dir, ".minecraft"));

    private static string? FindFile(string dir, string fileName, int depth)
    {
        if (depth < 0 || !Directory.Exists(dir)) return null;
        string direct = Path.Combine(dir, fileName);
        if (File.Exists(direct)) return direct;
        try
        {
            foreach (string child in Directory.GetDirectories(dir))
            {
                if (Path.GetFileName(child) == "__MACOSX") continue;
                string? found = FindFile(child, fileName, depth - 1);
                if (found != null) return found;
            }
        }
        catch
        {
        }
        return null;
    }

    /// <summary>把整合包里的相对路径拼到实例目录下；越界返回空字符串。</summary>
    private static string SafeRelative(string baseDir, string relative)
    {
        string value = relative.Replace('\\', '/').TrimStart('/');
        if (value.Length == 0) return "";
        string full = Path.GetFullPath(Path.Combine(baseDir, value.Replace('/', Path.DirectorySeparatorChar)));
        string root = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : "";
    }

    private static void CopyDirectory(string source, string target)
    {
        if (!Directory.Exists(source)) return;
        try
        {
            Directory.CreateDirectory(target);
            foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                string dest = Path.Combine(target, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                TryCopy(file, dest);
            }
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Copy pack files failed: {ex.Message}");
        }
    }

    private static void TryCopy(string source, string dest)
    {
        try
        {
            File.Copy(source, dest, true);
        }
        catch
        {
        }
    }

    #endregion
}
