using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.IO.Compression;
using System.Xml.Linq;

namespace wpfhw.Services;

/// <summary>
/// 加载器（Fabric / Forge / NeoForge / OptiFine）的版本列表与安装。
/// 所有加载器最终都生成一个继承自原版版本的版本 JSON，放进 versions 目录，
/// 这样其它启动器也能直接识别。
/// </summary>
public sealed partial class MinecraftVersionService
{
    private const string ForgeMaven = "https://maven.minecraftforge.net";
    private const string NeoForgeMaven = "https://maven.neoforged.net/releases";
    private const string FabricMeta = "https://meta.fabricmc.net/v2";

    #region 版本列表

    public async Task<List<FabricLoaderInfo>> GetFabricLoadersAsync(string gameVersion, CancellationToken ct)
    {
        string game = Uri.EscapeDataString(gameVersion);
        string json = await GetStringWithTimeoutAsync($"{FabricMeta}/versions/loader/{game}", ct);
        var entries = JsonSerializer.Deserialize<List<FabricLoaderEntry>>(json, JsonOptions)
                      ?? new List<FabricLoaderEntry>();
        return entries.Select(e => e.Loader).Where(l => !string.IsNullOrWhiteSpace(l.Version)).ToList();
    }

    public async Task<List<ForgeBuildEntry>> GetForgeBuildsAsync(string gameVersion, CancellationToken ct)
    {
        string json = await GetStringWithTimeoutAsync(
            $"{BmclapiRoot}/forge/minecraft/{Uri.EscapeDataString(gameVersion)}", ct);
        var list = JsonSerializer.Deserialize<List<ForgeBuildEntry>>(json, JsonOptions)
                   ?? new List<ForgeBuildEntry>();
        return list.OrderByDescending(x => x.Build).ToList();
    }

    /// <summary>NeoForge 的版本号形如 21.1.115，前面的 21.1 对应游戏版本 1.21.x。</summary>
    public async Task<List<NeoForgeBuild>> GetNeoForgeBuildsAsync(string gameVersion, CancellationToken ct)
    {
        string xml = await GetStringWithTimeoutAsync($"{NeoForgeMaven}/net/neoforged/neoforge/maven-metadata.xml", ct);
        var doc = XDocument.Parse(xml);
        var all = doc.Descendants("version")
            .Select(e => e.Value.Trim())
            .Where(v => Regex.IsMatch(v, "^\\d+\\.\\d+"))
            .ToList();

        string pair = NeoForgePairOf(gameVersion);
        return all
            .Where(v => NeoForgePair(v) == gameVersion || v.StartsWith(pair + ".", StringComparison.Ordinal))
            .Select(v => new NeoForgeBuild { Version = v, McVersion = gameVersion })
            .ToList();
    }

    public async Task<List<OptiFineBuildEntry>> GetOptiFineBuildsAsync(string gameVersion, CancellationToken ct)
    {
        string json = await GetStringWithTimeoutAsync(
            $"{BmclapiRoot}/optifine/{Uri.EscapeDataString(gameVersion)}", ct);
        var list = JsonSerializer.Deserialize<List<OptiFineBuildEntry>>(json, JsonOptions)
                   ?? new List<OptiFineBuildEntry>();
        return list.Where(o => !string.Equals(o.Type, "preview", StringComparison.OrdinalIgnoreCase)
                               || string.IsNullOrWhiteSpace(o.Patch) is false)
                   .OrderByDescending(o => o.Patch, StringComparer.OrdinalIgnoreCase)
                   .ThenByDescending(o => o.Type, StringComparer.OrdinalIgnoreCase)
                   .ToList();
    }

    /// <summary>版本 x.y.z 对应 NeoForge 的 x.y。</summary>
    private static string NeoForgePair(string mcVersion)
    {
        var parts = mcVersion.Split('.');
        if (parts.Length < 2) return mcVersion;
        return parts[0] == "1" ? $"{parts[1]}.{parts[2]}" : $"{parts[0]}.{parts[1]}";
    }

    private static string NeoForgePairOf(string mcVersion) => NeoForgePair(mcVersion);

    #endregion

    #region Fabric

    public async Task<string> InstallFabricLoaderAsync(MinecraftVersionSummary summary, string? loaderVersion,
                                                       IProgress<InstallProgress>? progress,
                                                       CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(loaderVersion))
        {
            progress?.Report(new InstallProgress("正在查询 Fabric 版本...", 88));
            var loaders = await GetFabricLoadersAsync(summary.Id, ct);
            loaderVersion = (loaders.FirstOrDefault(l => l.Stable) ?? loaders.FirstOrDefault())?.Version
                            ?? throw new InvalidOperationException($"没有适用于 {summary.Id} 的 Fabric 版本");
        }

        progress?.Report(new InstallProgress($"正在安装 Fabric {loaderVersion}...", 90));
        string game = Uri.EscapeDataString(summary.Id);
        string url = $"{FabricMeta}/versions/loader/{game}/{Uri.EscapeDataString(loaderVersion)}/profile/json";
        string profileJson = await GetStringWithTimeoutAsync(url, ct);
        var profile = JsonSerializer.Deserialize<MinecraftVersionJson>(profileJson, JsonOptions)
                      ?? throw new InvalidOperationException("Fabric 版本配置无效");

        string profileId = string.IsNullOrWhiteSpace(profile.Id)
            ? $"fabric-loader-{loaderVersion}-{summary.Id}" : profile.Id;
        profile.InheritsFrom ??= summary.Id;
        profile.Id = profileId;

        string dir = Path.Combine(VersionsRoot, profileId);
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, $"{profileId}.json"),
            JsonSerializer.Serialize(profile, JsonOptions), ct);

        await DownloadProfileLibrariesAsync(profile.Libraries, 90, 99, progress, ct);
        File.WriteAllText(Path.Combine(dir, ".installed"), DateTime.Now.ToString("O"));
        progress?.Report(new InstallProgress($"Fabric {loaderVersion} 已安装", 99));
        return profileId;
    }

    #endregion

    #region Forge / NeoForge

    public Task<string> InstallForgeAsync(MinecraftVersionSummary summary, string? forgeVersion,
                                          IProgress<InstallProgress>? progress, CancellationToken ct)
        => RunForgeInstallerAsync(summary, forgeVersion, "forge", progress, ct);

    public Task<string> InstallNeoForgeAsync(MinecraftVersionSummary summary, string? neoVersion,
                                             IProgress<InstallProgress>? progress, CancellationToken ct)
        => RunForgeInstallerAsync(summary, neoVersion, "neoforge", progress, ct);

    /// <summary>Forge 与 NeoForge 的安装器参数完全一致，只是坐标和产物名不同。</summary>
    private async Task<string> RunForgeInstallerAsync(MinecraftVersionSummary summary, string? loaderVersion,
                                                      string loader, IProgress<InstallProgress>? progress,
                                                      CancellationToken ct)
    {
        bool neo = loader == "neoforge";
        string display = neo ? "NeoForge" : "Forge";

        if (string.IsNullOrWhiteSpace(loaderVersion))
        {
            progress?.Report(new InstallProgress($"正在查询 {display} 版本...", 88));
            if (neo)
            {
                var builds = await GetNeoForgeBuildsAsync(summary.Id, ct);
                loaderVersion = builds.FirstOrDefault()?.Version;
            }
            else
            {
                var builds = await GetForgeBuildsAsync(summary.Id, ct);
                loaderVersion = builds.FirstOrDefault()?.Version;
            }

            if (string.IsNullOrWhiteSpace(loaderVersion))
                throw new InvalidOperationException($"没有适用于 {summary.Id} 的 {display} 版本");
        }

        // 兼容旧界面可能传来的完整显示名：forge-1.20.1-47.4.29 / neoforge-21.1.115。
        if (!neo && loaderVersion.StartsWith($"forge-{summary.Id}-", StringComparison.OrdinalIgnoreCase))
            loaderVersion = loaderVersion[($"forge-{summary.Id}-").Length..];
        else if (neo && loaderVersion.StartsWith("neoforge-", StringComparison.OrdinalIgnoreCase))
            loaderVersion = loaderVersion["neoforge-".Length..];

        string coordinate = neo ? loaderVersion : $"{summary.Id}-{loaderVersion}";
        string baseUrl = neo
            ? $"{NeoForgeMaven}/net/neoforged/neoforge/{coordinate}"
            : $"{ForgeMaven}/net/minecraftforge/forge/{coordinate}";
        string fileName = neo
            ? $"neoforge-{coordinate}-installer.jar"
            : $"forge-{coordinate}-installer.jar";

        string installerDir = Path.Combine(GameRoot, "installers");
        Directory.CreateDirectory(installerDir);
        string installerPath = Path.Combine(installerDir, fileName);

        progress?.Report(new InstallProgress($"正在下载 {display} 安装器...", 90));
        await _downloads.EnsureFileAsync(new[] { $"{baseUrl}/{fileName}" }, installerPath, 0, null, ct);

        // 1.8 / 1.12 时代的 Forge 安装器没有 --installClient 参数，
        // 但 install_profile.json 里直接带了 versionInfo 和 universal jar，
        // 可以按同样的目录结构手工完成客户端安装。
        string? legacyId = await TryInstallLegacyForgeAsync(summary, installerPath, display, progress, ct);
        if (!string.IsNullOrWhiteSpace(legacyId))
            return legacyId;

        int installerJava = InstallerJava(summary.Id);
        JavaProvisioner.QueueIfMissing(installerJava);
        var java = await JavaProvisioner.EnsureReadyAsync(installerJava, progress, ct);

        progress?.Report(new InstallProgress($"正在运行 {display} 安装器（可能需要几分钟）...", 92));
        string profilesPath = Path.Combine(GameRoot, "launcher_profiles.json");
        if (!File.Exists(profilesPath))
            File.WriteAllText(profilesPath, "{\"profiles\":{},\"settings\":{},\"version\":3}");

        // Forge 安装器默认把临时文件写到 %LOCALAPPDATA%\Temp；部分机器上该目录
        // 权限不足会直接 AccessDenied。给它一个游戏目录内的可写临时目录。
        string tempDir = Path.Combine(GameRoot, "temp", "forge-installer");
        try
        {
            Directory.CreateDirectory(tempDir);
        }
        catch (Exception ex)
        {
            AppStorage.Log($"Create installer temp dir failed: {ex.Message}");
            tempDir = Path.GetTempPath();
        }

        var psi = new ProcessStartInfo
        {
            FileName = java.Path,
            WorkingDirectory = GameRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.Environment["TEMP"] = tempDir;
        psi.Environment["TMP"] = tempDir;
        psi.ArgumentList.Add("-Djava.awt.headless=true");
        psi.ArgumentList.Add($"-Djava.io.tmpdir={tempDir}");
        psi.ArgumentList.Add("-jar");
        psi.ArgumentList.Add(installerPath);
        psi.ArgumentList.Add("--installClient");
        psi.ArgumentList.Add(GameRoot);

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"无法启动 {display} 安装器");
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        string output = (await stdout) + (await stderr);
        if (process.ExitCode != 0)
        {
            string tail = output.Length > 1200 ? output[^1200..] : output;
            throw new InvalidOperationException($"{display} 安装器退出码 {process.ExitCode}：{tail.Trim()}");
        }

        string? profileDir = FindLoaderProfileDir(neo
            ? $"{coordinate}"
            : $"{summary.Id}-forge-{loaderVersion}") ?? FindLoaderProfileDir(
            neo ? $"neoforge-{coordinate}" : $"{summary.Id}-forge-");
        if (profileDir == null)
            throw new InvalidOperationException($"{display} 安装完成，但没有找到生成的版本目录");

        string profileId = Path.GetFileName(profileDir);
        File.WriteAllText(Path.Combine(profileDir, ".installed"), DateTime.Now.ToString("O"));
        progress?.Report(new InstallProgress($"{display} {loaderVersion} 已安装", 99));
        return profileId;
    }

    /// <summary>
    /// 旧版 Forge 安装器只支持 installServer / extract / offline，没有 --installClient。
    /// 这类安装器的 install_profile.json 内嵌 versionInfo 和 universal jar，直接按
    /// versions + libraries 的标准结构落盘即可被其它启动器识别。
    /// </summary>
    private async Task<string?> TryInstallLegacyForgeAsync(MinecraftVersionSummary summary,
                                                           string installerPath,
                                                           string display,
                                                           IProgress<InstallProgress>? progress,
                                                           CancellationToken ct)
    {
        JsonDocument profile;
        try
        {
            using var zip = ZipFile.OpenRead(installerPath);
            var entry = zip.GetEntry("install_profile.json");
            if (entry == null) return null;
            using var reader = new StreamReader(entry.Open());
            profile = JsonDocument.Parse(reader.ReadToEnd());
        }
        catch
        {
            return null;
        }

        using (profile)
        {
            var root = profile.RootElement;
            if (!root.TryGetProperty("versionInfo", out var info) ||
                !root.TryGetProperty("install", out var install))
                return null;

            string id = info.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(id)) return null;
            if (!info.TryGetProperty("libraries", out var libraries) ||
                libraries.ValueKind != JsonValueKind.Array)
                return null;

            string mcVersion = install.TryGetProperty("minecraft", out var mcEl)
                ? mcEl.GetString() ?? "" : "";
            string filePath = install.TryGetProperty("filePath", out var fileEl)
                ? fileEl.GetString() ?? "" : "";
            string coordinate = install.TryGetProperty("path", out var pathEl)
                ? pathEl.GetString() ?? "" : "";
            int lastColon = coordinate.LastIndexOf(':');
            string forgeVersion = lastColon >= 0 ? coordinate[(lastColon + 1)..] : "";

            progress?.Report(new InstallProgress($"正在安装旧版 {display}...", 92));

            string versionDir = Path.Combine(VersionsRoot, id);
            Directory.CreateDirectory(versionDir);
            await File.WriteAllTextAsync(Path.Combine(versionDir, $"{id}.json"),
                info.GetRawText(), ct);

            // 旧安装器会把原版 client jar 复制成版本 jar；继承版本也能正常启动。
            string parentJar = Path.Combine(VersionsRoot, mcVersion, $"{mcVersion}.jar");
            if (File.Exists(parentJar))
                File.Copy(parentJar, Path.Combine(versionDir, $"{id}.jar"), true);

            // 取出 universal jar，放到 versionInfo 里 Forge 库对应的 Maven 路径。
            if (!string.IsNullOrWhiteSpace(forgeVersion) && !string.IsNullOrWhiteSpace(filePath))
            {
                string? forgePath = MinecraftLibrary.MavenPath(
                    $"net.minecraftforge:forge:{forgeVersion}");
                if (forgePath != null)
                {
                    string dest = Path.Combine(LibrariesRoot,
                        forgePath.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    using var zip = ZipFile.OpenRead(installerPath);
                    var universal = zip.GetEntry(filePath);
                    if (universal != null)
                        universal.ExtractToFile(dest, true);
                }
            }

            int total = libraries.GetArrayLength();
            int index = 0;
            foreach (var library in libraries.EnumerateArray())
            {
                index++;
                string name = library.TryGetProperty("name", out var nameEl)
                    ? nameEl.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(name) ||
                    name.StartsWith("net.minecraftforge:forge:", StringComparison.OrdinalIgnoreCase))
                    continue;

                string? artifact = MinecraftLibrary.MavenPath(name);
                if (artifact == null) continue;
                string dest = Path.Combine(LibrariesRoot,
                    artifact.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(dest)) continue;

                string baseUrl = library.TryGetProperty("url", out var urlEl)
                    ? urlEl.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(baseUrl))
                    baseUrl = "https://libraries.minecraft.net/";

                var urls = new[]
                {
                    baseUrl.TrimEnd('/') + "/" + artifact,
                    "https://maven.minecraftforge.net/" + artifact,
                    "https://libraries.minecraft.net/" + artifact
                }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

                try
                {
                    await _downloads.EnsureFileAsync(urls, dest, 0, null, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    AppStorage.Log($"Legacy {display} library skipped ({name}): {ex.Message}");
                }

                progress?.Report(new InstallProgress(
                    $"下载 {display} 依赖 {index}/{total}", 92 + 6.0 * index / Math.Max(1, total)));
            }

            File.WriteAllText(Path.Combine(versionDir, ".installed"), DateTime.Now.ToString("O"));
            progress?.Report(new InstallProgress($"{display} {forgeVersion} 已安装", 99));
            return id;
        }
    }

    /// <summary>Forge / NeoForge 安装器所需的 Java：1.20.5+ 用 21，1.17+ 用 17，旧版用 8。</summary>
    private static int InstallerJava(string mcVersion)
    {
        if (Version.TryParse(mcVersion, out var version))
        {
            if (version >= new Version(1, 20, 5)) return 21;
            if (version >= new Version(1, 17)) return 17;
        }
        return 8;
    }

    /// <summary>安装器生成的目录名带前缀，按前缀找最新生成的那个。</summary>
    private string? FindLoaderProfileDir(string prefix)
    {
        try
        {
            if (!Directory.Exists(VersionsRoot)) return null;
            return Directory.EnumerateDirectories(VersionsRoot)
                .Where(d => File.Exists(Path.Combine(d, Path.GetFileName(d) + ".json")))
                .Where(d => Path.GetFileName(d).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                            || Path.GetFileName(d).Contains(prefix, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(d => File.GetLastWriteTimeUtc(d))
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    #endregion

    #region OptiFine

    /// <summary>
    /// OptiFine 只提供安装器 jar。这里下载后把其中的库与“依赖原版的启动参数”合并进一个
    /// 继承自原版版本的 JSON，不再依赖用户手动运行安装器。
    /// </summary>
    public async Task<string> InstallOptiFineAsync(MinecraftVersionSummary summary, OptiFineBuildEntry build,
                                                   IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        string display = build.DisplayVersion;
        progress?.Report(new InstallProgress($"正在下载 OptiFine {display}...", 88));
        string dir = Path.Combine(GameRoot, "installers");
        Directory.CreateDirectory(dir);
        string fileName = string.IsNullOrWhiteSpace(build.Filename)
            ? $"OptiFine_{summary.Id}_{build.Type}_{build.Patch}.jar"
            : build.Filename;
        string installer = Path.Combine(dir, DownloadIO.SanitizeFileName(fileName));
        string url = $"{BmclapiRoot}/optifine/{summary.Id}" +
                     $"/{Uri.EscapeDataString(build.Type)}/{Uri.EscapeDataString(build.Patch)}";
        await _downloads.EnsureFileAsync(new[] { url }, installer, 0, null, ct);

        progress?.Report(new InstallProgress("正在解析 OptiFine...", 94));
        string profileId = $"OptiFine_{summary.Id}_{build.Type}_{build.Patch}";
        string profileDir = Path.Combine(VersionsRoot, profileId);
        Directory.CreateDirectory(profileDir);

        await Task.Run(() =>
        {
            using var zip = ZipFile.OpenRead(installer);
            // 必须有 launchwrapper-of.txt，否则不是 OptiFine 的安装器。
            if (zip.Entries.All(e => e.FullName != "launchwrapper-of.txt"))
                throw new InvalidOperationException($"OptiFine {display} 的文件格式无法识别");

            foreach (var entry in zip.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                if (entry.FullName.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase)) continue;

                string dest = Path.GetFullPath(Path.Combine(profileDir, entry.FullName));
                if (!dest.StartsWith(Path.GetFullPath(profileDir), StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest, true);
            }
        }, ct);

        // 类路径里带上 OptiFine 自带的库，并交给 LaunchWrapper 加载 OptiFine。
        var libraries = new List<MinecraftLibrary>();
        foreach (string jar in Directory.GetFiles(profileDir, "*.jar", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(profileDir, jar).Replace(Path.DirectorySeparatorChar, (char)47);
            string location = Path.Combine(LibrariesRoot, profileId, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(location)!);
            File.Copy(jar, location, true);
            libraries.Add(new MinecraftLibrary
            {
                Name = $"optifine:{profileId}:{Path.GetFileNameWithoutExtension(jar)}",
                Downloads = new MinecraftLibraryDownloads
                {
                    Artifact = new MinecraftArtifact
                    {
                        Path = $"{profileId}/{relative}",
                        Url = new Uri(location).AbsoluteUri,
                        Size = new FileInfo(location).Length
                    }
                }
            });
        }

        var profile = new MinecraftVersionJson
        {
            Id = profileId,
            InheritsFrom = summary.Id,
            Type = "release",
            MainClass = "net.minecraft.launchwrapper.Launch",
            MinecraftArguments = "--tweakClass optifine.OptiFineTweaker",
            Libraries = libraries
        };
        await File.WriteAllTextAsync(Path.Combine(profileDir, $"{profileId}.json"),
            JsonSerializer.Serialize(profile, JsonOptions), ct);
        File.WriteAllText(Path.Combine(profileDir, ".installed"), DateTime.Now.ToString("O"));
        progress?.Report(new InstallProgress($"OptiFine {display} 已安装", 99));
        return profileId;
    }

    #endregion

    /// <summary>按清单把加载器自带的依赖库下载到 libraries。</summary>
    private async Task DownloadProfileLibrariesAsync(List<MinecraftLibrary> source, double start, double end,
                                                     IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        var libraries = source.Where(l => MinecraftRules.IsAllowed(l.Rules)).ToList();
        int total = libraries.Count;
        int done = 0;

        await Parallel.ForEachAsync(libraries,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, _downloads.MaxThreads), CancellationToken = ct },
            async (library, token) =>
            {
                string? path = library.ArtifactPath;
                if (string.IsNullOrWhiteSpace(path)) return;

                string url = library.Downloads?.Artifact?.Url ?? "";
                if (string.IsNullOrWhiteSpace(url))
                {
                    string baseUrl = string.IsNullOrWhiteSpace(library.Url) ? "https://maven.fabricmc.net/" : library.Url;
                    url = baseUrl.TrimEnd('/') + "/" + path;
                }

                string dest = Path.Combine(LibrariesRoot, path.Replace('/', Path.DirectorySeparatorChar));
                await _downloads.EnsureFileAsync(new[] { url }, dest,
                    library.Downloads?.Artifact?.Size ?? 0, library.Downloads?.Artifact?.Sha1, token);

                int current = Interlocked.Increment(ref done);
                progress?.Report(new InstallProgress("下载加载器依赖",
                    total == 0 ? end : start + (end - start) * current / total, $"{current}/{total} 文件"));
            });
    }
}
