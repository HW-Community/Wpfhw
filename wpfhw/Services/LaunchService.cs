using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace wpfhw.Services;

public sealed class LaunchService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    private readonly AppSettings _settings;
    private readonly MinecraftVersionService _versions;
    private readonly Dictionary<string, MinecraftVersionJson> _merged = new();

    public LaunchService(AppSettings settings, MinecraftVersionService versions)
    {
        _settings = settings;
        _versions = versions;
    }

    public async Task<Process> LaunchAsync(GameInstance instance,
                                           LaunchIdentity identity,
                                           IProgress<string>? progress,
                                           CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(instance.VersionId))
            throw new InvalidOperationException("当前实例还没有安装游戏版本");

        progress?.Report("读取版本信息...");
        var version = await LoadMergedAsync(instance.VersionId, ct);
        if (string.IsNullOrWhiteSpace(version.MainClass))
            throw new InvalidOperationException("版本信息缺少 mainClass");

        string versionDir = Path.Combine(_versions.VersionsRoot, instance.VersionId);
        if (!File.Exists(Path.Combine(versionDir, $"{instance.VersionId}.json")))
            throw new InvalidOperationException("游戏版本未安装，请先在下载页安装原版游戏");

        var java = await GameJava.EnsureAsync(instance, version, progress, ct);

        progress?.Report("整理依赖库...");
        var libraries = version.Libraries
            .Where(l => MinecraftRules.IsAllowed(l.Rules))
            .ToList();

        // 现代 Forge / NeoForge 的 BootstrapLauncher 自己会从 client-extra/srg 构建
        // minecraft 模块；再把原版 jar 放进 -cp 会多出一个 _1._20._1 自动模块，
        // 与 minecraft 模块导出同名包，直接启动失败。
        bool modularBootstrap = version.MainClass?.Contains(
            "bootstraplauncher", StringComparison.OrdinalIgnoreCase) == true;

        string classpath = BuildClasspath(instance, libraries, includeClientJar: !modularBootstrap);
        string natives = ExtractNatives(instance, libraries);
        string gameDir = AppServices.Instances.GetGameDir(instance);

        string assetsIndex = version.AssetIndex?.Id ?? version.Assets ?? "legacy";
        var variables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["auth_player_name"] = identity.Name,
            ["version_name"] = instance.VersionId,
            ["game_directory"] = gameDir,
            ["assets_root"] = _versions.AssetsRoot,
            ["assets_index_name"] = assetsIndex,
            ["auth_uuid"] = identity.Uuid,
            ["auth_access_token"] = identity.AccessToken,
            ["auth_session"] = identity.AccessToken,
            ["clientid"] = "wpfhw",
            ["auth_xuid"] = "0",
            ["user_type"] = identity.UserType,
            ["version_type"] = version.Type ?? "release",
            ["natives_directory"] = natives,
            ["classpath"] = classpath,
            ["library_directory"] = _versions.LibrariesRoot,
            ["classpath_separator"] = ";",
            ["launcher_name"] = "Wpfhw",
            ["launcher_version"] = "1.0",
            ["resolution_width"] = "854",
            ["resolution_height"] = "480",
            ["user_properties"] = "{}"
        };

        if (string.IsNullOrWhiteSpace(version.MainClass))
            throw new InvalidOperationException("版本 JSON 缺少主类（MainClass），无法启动。");
        string mainClass = version.MainClass!;

        var jvmArgs = new List<string>();
        int memory = instance.MemoryMb ?? _settings.MemoryMb;
        jvmArgs.Add($"-Xmx{Math.Clamp(memory, 512, 32768)}M");
        jvmArgs.Add("-Dminecraft.launcher.brand=Wpfhw");
        jvmArgs.Add("-Dminecraft.launcher.version=1.0");

        string extraJvm = !string.IsNullOrWhiteSpace(instance.ExtraJvmArgs)
            ? instance.ExtraJvmArgs : _settings.JvmArgs;
        if (!string.IsNullOrWhiteSpace(extraJvm))
            jvmArgs.AddRange(SplitLegacy(extraJvm));

        if (version.Arguments?.Jvm is { Count: > 0 })
            jvmArgs.AddRange(ReadArguments(version.Arguments.Jvm, variables));

        if (!jvmArgs.Any(a => a is "-cp" or "-classpath"))
        {
            jvmArgs.Add("-cp");
            jvmArgs.Add(classpath);
        }
        if (!jvmArgs.Any(a => a.StartsWith("-Djava.library.path", StringComparison.Ordinal)))
            jvmArgs.Add($"-Djava.library.path={natives}");

        var gameArgs = new List<string>();
        if (version.Arguments?.Game is { Count: > 0 })
        {
            gameArgs.AddRange(ReadArguments(version.Arguments.Game, variables));
        }
        else if (!string.IsNullOrWhiteSpace(version.MinecraftArguments))
        {
            foreach (string token in SplitLegacy(version.MinecraftArguments))
                gameArgs.Add(Substitute(token, variables));
        }

        AddRequiredGameArgs(gameArgs, instance, identity, assetsIndex,
            _versions.AssetsRoot, gameDir, version.Type ?? "release");

        var allArgs = new List<string>(jvmArgs);
        allArgs.Add(mainClass);
        allArgs.AddRange(gameArgs);

        WriteLaunchLog(gameDir, java.Path, allArgs, identity.AccessToken);

        progress?.Report("启动游戏...");
        var startInfo = new ProcessStartInfo
        {
            FileName = java.Path,
            WorkingDirectory = gameDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        foreach (string arg in allArgs)
            startInfo.ArgumentList.Add(arg);

        var process = Process.Start(startInfo)
                      ?? throw new InvalidOperationException("无法启动 Java 进程");

        // 把 Java 输出落盘，窗口闪退时才能查到真正的崩溃原因。
        string logDir = Path.Combine(gameDir, "logs");
        try { Directory.CreateDirectory(logDir); } catch { }
        string outLog = Path.Combine(logDir, "launcher-java.log");
        var writer = new StreamWriter(outLog, append: false, System.Text.Encoding.UTF8) { AutoFlush = true };
        process.OutputDataReceived += (_, e) => { if (e.Data != null) TryWrite(writer, e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) TryWrite(writer, e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) =>
        {
            try { writer.Dispose(); } catch { }
        };

        // 游戏进程如果在很短时间内就退出，说明是启动失败（缺库/参数错误/Java 版本不符），
        // 一次性把原因反馈给界面，而不是静默无事发生。
        using var earlyCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var exitTask = process.WaitForExitAsync(earlyCts.Token);
        var race = await Task.WhenAny(exitTask, Task.Delay(TimeSpan.FromSeconds(12), ct));
        if (race == exitTask)
        {
            earlyCts.Cancel();
            string tail = ReadLogTail(outLog, 2000);
            throw new InvalidOperationException(
                $"游戏进程启动后立即退出（退出码 {process.ExitCode}）。\n日志：{outLog}\n{tail}");
        }
        earlyCts.Cancel();

        return process;
    }

    private static void TryWrite(StreamWriter writer, string line)
    {
        try { writer.WriteLine(line); } catch { }
    }

    private static string ReadLogTail(string path, int maxChars)
    {
        try
        {
            if (!File.Exists(path)) return "";
            string text = File.ReadAllText(path);
            return text.Length <= maxChars ? text.Trim() : text[^maxChars..].Trim();
        }
        catch
        {
            return "";
        }
    }

    private async Task<MinecraftVersionJson> LoadMergedAsync(string versionId, CancellationToken ct)
    {
        if (_merged.TryGetValue(versionId, out var cached)) return cached;

        var child = await _versions.GetVersionJsonAsync(versionId, ct);
        MinecraftVersionJson result = child;
        if (!string.IsNullOrWhiteSpace(child.InheritsFrom))
        {
            var parent = await LoadMergedAsync(child.InheritsFrom, ct);
            result = Merge(child, parent);
        }

        _merged[versionId] = result;
        return result;
    }

    private static MinecraftVersionJson Merge(MinecraftVersionJson child, MinecraftVersionJson parent)
        => new()
        {
            Id = child.Id,
            Type = child.Type ?? parent.Type,
            MainClass = child.MainClass ?? parent.MainClass,
            Assets = child.Assets ?? parent.Assets,
            AssetIndex = child.AssetIndex ?? parent.AssetIndex,
            Downloads = child.Downloads ?? parent.Downloads,
            JavaVersion = child.JavaVersion ?? parent.JavaVersion,
            Logging = child.Logging ?? parent.Logging,
            MinecraftArguments = child.MinecraftArguments ?? parent.MinecraftArguments,
            Libraries = parent.Libraries.Concat(child.Libraries).ToList(),
            Arguments = new MinecraftArguments
            {
                Game = (parent.Arguments?.Game ?? new()).Concat(child.Arguments?.Game ?? new()).ToList(),
                Jvm = (parent.Arguments?.Jvm ?? new()).Concat(child.Arguments?.Jvm ?? new()).ToList()
            }
        };

    private string BuildClasspath(GameInstance instance, List<MinecraftLibrary> libraries,
                                  bool includeClientJar = true)
    {
        var paths = new List<string>();
        foreach (var library in libraries)
        {
            // 只有 natives 分类包的库没有主 jar，不能塞进 classpath。
            if (library.Downloads is { Artifact: null }) continue;

            string? path = library.ArtifactPath;
            if (string.IsNullOrWhiteSpace(path)) continue;
            string full = Path.Combine(_versions.LibrariesRoot,
                path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full))
                throw new InvalidOperationException($"缺少依赖库：{path}，请重新安装该版本");
            paths.Add(full);
        }

        if (includeClientJar)
        {
            string clientJar = FindClientJar(instance.VersionId)
                ?? throw new InvalidOperationException("缺少客户端 jar，请重新安装该版本");
            paths.Add(clientJar);
        }

        return string.Join(';', paths);
    }

    private string? FindClientJar(string versionId)
    {
        string dir = Path.Combine(_versions.VersionsRoot, versionId);
        string jar = Path.Combine(dir, $"{versionId}.jar");
        if (File.Exists(jar)) return jar;

        string jsonPath = Path.Combine(dir, $"{versionId}.json");
        if (!File.Exists(jsonPath)) return null;
        try
        {
            var version = JsonSerializer.Deserialize<MinecraftVersionJson>(
                File.ReadAllText(jsonPath), JsonOptions);
            return string.IsNullOrWhiteSpace(version?.InheritsFrom)
                ? null
                : FindClientJar(version.InheritsFrom);
        }
        catch
        {
            return null;
        }
    }

    private string ExtractNatives(GameInstance instance, List<MinecraftLibrary> libraries)
    {
        string dir = Path.Combine(_versions.GameRoot, "natives", instance.Id);
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch
        {
        }
        Directory.CreateDirectory(dir);

        foreach (var library in libraries)
        {
            string? key = MinecraftRules.NativeClassifier(library);
            if (key == null || library.Downloads?.Classifiers == null) continue;
            if (!library.Downloads.Classifiers.TryGetValue(key, out var native)) continue;
            if (string.IsNullOrWhiteSpace(native.Path)) continue;

            string jar = Path.Combine(_versions.LibrariesRoot,
                native.Path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(jar))
                throw new InvalidOperationException($"缺少本地库文件：{native.Path}，请重新安装该版本");

            using var zip = ZipFile.OpenRead(jar);
            foreach (var entry in zip.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                if (entry.FullName.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase)) continue;

                string dest = Path.GetFullPath(Path.Combine(dir, entry.FullName));
                if (!dest.StartsWith(Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase))
                    continue;

                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest, overwrite: true);
            }
        }

        return dir;
    }

    private static IEnumerable<string> ReadArguments(List<JsonElement> entries,
                                                     Dictionary<string, string> variables)
    {
        foreach (var entry in entries)
        {
            if (entry.ValueKind == JsonValueKind.String)
            {
                string value = Substitute(entry.GetString() ?? "", variables);
                if (value.Length > 0) yield return value;
                continue;
            }

            if (entry.ValueKind != JsonValueKind.Object) continue;

            List<MinecraftRule>? rules = null;
            if (entry.TryGetProperty("rules", out var rulesEl))
            {
                try { rules = rulesEl.Deserialize<List<MinecraftRule>>(JsonOptions); }
                catch { rules = null; }
            }
            if (!MinecraftRules.IsAllowed(rules)) continue;
            if (!entry.TryGetProperty("value", out var valueEl)) continue;

            if (valueEl.ValueKind == JsonValueKind.String)
            {
                string value = Substitute(valueEl.GetString() ?? "", variables);
                if (value.Length > 0) yield return value;
            }
            else if (valueEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in valueEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String) continue;
                    string value = Substitute(item.GetString() ?? "", variables);
                    if (value.Length > 0) yield return value;
                }
            }
        }
    }

    private static string Substitute(string text, Dictionary<string, string> variables)
        => Regex.Replace(text, @"\$\{([^}]+)\}", match =>
            variables.TryGetValue(match.Groups[1].Value, out string? value)
                ? value : match.Value);

    private static void AddRequiredGameArgs(List<string> args,
                                            GameInstance instance,
                                            LaunchIdentity identity,
                                            string assetsIndex,
                                            string assetsRoot,
                                            string gameDir,
                                            string versionType)
    {
        void Ensure(string flag, params string[] values)
        {
            if (args.Contains(flag)) return;
            args.Add(flag);
            args.AddRange(values);
        }

        Ensure("--username", identity.Name);
        Ensure("--version", instance.VersionId);
        Ensure("--gameDir", gameDir);
        Ensure("--assetsDir", assetsRoot);
        Ensure("--assetIndex", assetsIndex);
        Ensure("--uuid", identity.Uuid);
        Ensure("--accessToken", identity.AccessToken);
        Ensure("--userType", identity.UserType);
        Ensure("--versionType", versionType);
    }

    private static List<string> SplitLegacy(string text)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;

        foreach (char c in text)
        {
            if (c == '"') { quoted = !quoted; continue; }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }
            current.Append(c);
        }

        if (current.Length > 0) result.Add(current.ToString());
        return result;
    }

    private static void WriteLaunchLog(string gameDir, string java,
                                       List<string> args, string accessToken)
    {
        try
        {
            string dir = Path.Combine(gameDir, "logs");
            Directory.CreateDirectory(dir);
            string safe = string.Join(' ', args.Select(a =>
                a == accessToken ? "<access-token>" : a));
            File.AppendAllText(Path.Combine(dir, "wpfhw-launch.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}{Environment.NewLine}" +
                $"{java} {safe}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
        }
    }
}
