using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace wpfhw.Services;

/// <summary>一个可用的 Java 运行时。“发行公司 + 版本”直接显示给用户，不暴露长路径。</summary>
public sealed class JavaRuntime
{
    public required string Path { get; init; }
    public required int Major { get; init; }
    public string Vendor { get; set; } = "未知发行版";
    public string Version { get; set; } = "";

    public string Display => $"{Vendor} Java {Major}";
    public string DisplayFull => Version.Length > 0 ? $"{Display}（{Version}）" : Display;
}

/// <summary>检测本机 Java，并在需要时从 Adoptium 下载匹配版本的运行时。</summary>
public static class JavaManager
{
    private static readonly Dictionary<string, JavaRuntime?> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>扫描常见安装位置，按主版本从小到大去重。</summary>
    public static List<JavaRuntime> Detect()
    {
        var result = new List<JavaRuntime>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? exe)
        {
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) return;
            string full = System.IO.Path.GetFullPath(exe);
            if (!seen.Add(full)) return;
            var runtime = Inspect(full);
            if (runtime != null && runtime.Major > 0)
                result.Add(runtime);
        }

        string? home = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(home))
            Add(FromHome(home));

        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "")
                 .Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            Add(FromHome(dir.Trim()));

        foreach (string root in SearchRoots())
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (string dir in Directory.EnumerateDirectories(root))
                    Add(FromHome(dir));
            }
            catch
            {
            }
        }

        return result
            .GroupBy(r => r.Major)
            .Select(g => g.First())
            .OrderBy(r => r.Major)
            .ToList();
    }

    /// <summary>
    /// 优先精确匹配主版本；没有时允许高 4 个主版本以内（例如 1.20.1 用 Java 21），
    /// 但不拿 Java 25 这类过新的运行时去跑旧版 Forge。
    /// </summary>
    public static JavaRuntime? FindMatching(int major)
    {
        var all = Detect();
        if (major <= 0) return all.FirstOrDefault();

        return all.FirstOrDefault(r => r.Major == major)
               ?? all.Where(r => r.Major > major && r.Major <= major + 4)
                   .OrderBy(r => r.Major)
                   .FirstOrDefault();
    }

    /// <summary>指定的 javaw.exe 是否可用（用于实例覆盖设置）。</summary>
    public static JavaRuntime? Inspect(string? exe)
    {
        if (string.IsNullOrWhiteSpace(exe)) return null;
        string path = exe;
        if (Directory.Exists(path))
            path = System.IO.Path.Combine(path, "bin", "javaw.exe");
        if (!File.Exists(path)) return null;
        if (Cache.TryGetValue(path, out var cached)) return cached;

        JavaRuntime? runtime = null;
        try
        {
            string javaExe = path;
            if (path.EndsWith("javaw.exe", StringComparison.OrdinalIgnoreCase))
            {
                string alt = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!, "java.exe");
                if (File.Exists(alt)) javaExe = alt;
            }

            var psi = new ProcessStartInfo
            {
                FileName = javaExe,
                Arguments = "-version",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            using var process = Process.Start(psi);
            if (process == null) return null;
            string output = process.StandardError.ReadToEnd() + process.StandardOutput.ReadToEnd();
            process.WaitForExit(5000);

            int major = ReadMajor(output);
            if (major <= 0) return null;
            runtime = new JavaRuntime
            {
                Path = System.IO.Path.GetFullPath(path),
                Major = major,
                Vendor = ReadVendor(output),
                Version = ReadVersion(output)
            };
        }
        catch
        {
            runtime = null;
        }

        Cache[path] = runtime;
        return runtime;
    }

    private static int ReadMajor(string output)
    {
        var match = Regex.Match(output, "version \"(\\d+)(?:\\.(\\d+))?");
        if (!match.Success) return 0;
        int major = int.Parse(match.Groups[1].Value);
        return major == 1 && match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : major;
    }

    private static string ReadVersion(string output)
    {
        var match = Regex.Match(output, "version \"([^\"]+)\"");
        return match.Success ? match.Groups[1].Value : "";
    }

    private static string ReadVendor(string output)
    {
        bool has(string text) => output.Contains(text, StringComparison.OrdinalIgnoreCase);

        if (has("Eclipse Adoptium") || has("Temurin")) return "Eclipse Temurin";
        if (has("Microsoft")) return "Microsoft Build";
        if (has("Azul")) return "Azul Zulu";
        if (has("BellSoft") || has("Liberica")) return "BellSoft Liberica";
        if (has("Amazon") || has("Corretto")) return "Amazon Corretto";
        if (has("Oracle")) return "Oracle";
        if (has("OpenJDK")) return "OpenJDK";
        return "未知发行版";
    }

    private static readonly string[] Roots =
    {
        @"C:\Program Files\Java",
        @"C:\Program Files\Eclipse Adoptium",
        @"C:\Program Files\Microsoft",
        @"C:\Program Files\Zulu",
        @"C:\Program Files\BellSoft",
        @"C:\Program Files\Amazon Corretto",
        @"C:\Program Files (x86)\Java"
    };

    private static IEnumerable<string> SearchRoots()
    {
        foreach (string root in Roots) yield return root;

        string? local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(local))
        {
            yield return System.IO.Path.Combine(local, "Programs", "Eclipse Adoptium");
            yield return System.IO.Path.Combine(local, ".minecraft", "runtime");
        }

        yield return System.IO.Path.Combine(AppStorage.RootDirectory, "java");

        string? roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrEmpty(roaming))
            yield return System.IO.Path.Combine(roaming, ".minecraft", "runtime");
    }

    /// <summary>bin 目录、安装根目录、启动器运行时（&lt;root&gt;\&lt;组件&gt;\&lt;平台&gt;\bin）都能识别。</summary>
    private static string? FromHome(string dir)
    {
        if (!Directory.Exists(dir)) return null;
        string javaw = System.IO.Path.Combine(dir, "bin", "javaw.exe");
        if (File.Exists(javaw)) return javaw;

        string head = System.IO.Path.Combine(dir, "release");
        if (File.Exists(head)) return null;

        try
        {
            foreach (string child in Directory.EnumerateDirectories(dir))
            {
                string nested = System.IO.Path.Combine(child, "bin", "javaw.exe");
                if (File.Exists(nested)) return nested;
                foreach (string platform in Directory.EnumerateDirectories(child))
                {
                    string deeper = System.IO.Path.Combine(platform, "bin", "javaw.exe");
                    if (File.Exists(deeper)) return deeper;
                }
            }
        }
        catch
        {
        }

        return null;
    }

    /// <summary>有可用的就返回，没有就自动下载一个（安装器与启动都走这里）。</summary>
    public static async Task<JavaRuntime> EnsureAsync(int major, IProgress<InstallProgress>? progress,
                                                      CancellationToken ct)
    {
        var existing = FindMatching(major);
        if (existing != null) return existing;
        try
        {
            return await DownloadAsync(major, progress, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppStorage.Log($"Download Java {major} failed: {ex.Message}");
            throw new InvalidOperationException(
                $"未找到可用的 Java {major}，自动下载也失败了：{ex.Message}");
        }
    }

    /// <summary>下载并解压一个满足 mainVersion 的运行时，返回 javaw.exe 路径。</summary>
    public static async Task<JavaRuntime> DownloadAsync(int mainVersion, IProgress<InstallProgress>? progress,
                                                        CancellationToken ct)
    {
        progress?.Report(new InstallProgress($"正在查找 Java {mainVersion} 运行时...", 0));

        string? url = null;
        long size = 0;
        string name = "";

        // 优先从清华 TUNA 的 Adoptium 镜像取最新的 x64 Windows JDK。
        try
        {
            string mirror = $"https://mirrors.tuna.tsinghua.edu.cn/Adoptium/{mainVersion}/jdk/x64/windows/";
            string html = await AppServices.Http.GetStringAsync(mirror, ct);
            var matches = Regex.Matches(html,
                $@"OpenJDK{mainVersion}U-jdk_x64_windows_hotspot_[0-9A-Za-z._]+\.zip");
            var files = matches.Select(m => m.Value).Distinct().ToList();
            if (files.Count > 0)
            {
                // 目录按文件名排序，取最后一个即最新补丁。
                name = files[^1];
                url = mirror + name;
                AppStorage.Log($"Java {mainVersion} mirror: {url}");
            }
        }
        catch (Exception ex)
        {
            AppStorage.Log($"TUNA Java lookup failed: {ex.Message}");
        }

        // 镜像不可用时回退到 Adoptium 官方 API。
        if (string.IsNullOrWhiteSpace(url))
        {
            string api = $"https://api.adoptium.net/v3/assets/latest/{mainVersion}/hotspot" +
                         "?architecture=x64&image_type=jdk&os=windows&vendor=eclipse";
            string json = await AppServices.Http.GetStringAsync(api, ct);

            using var doc = JsonDocument.Parse(json);
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("binary", out var binary)) continue;
                if (!binary.TryGetProperty("package", out var package)) continue;
                if (!package.TryGetProperty("link", out var link)) continue;
                url = link.GetString();
                if (package.TryGetProperty("size", out var sizeEl) && sizeEl.ValueKind == JsonValueKind.Number)
                    size = sizeEl.GetInt64();
                if (package.TryGetProperty("name", out var nameEl))
                    name = nameEl.GetString() ?? "";
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(url))
            throw new InvalidOperationException($"没有找到可在本机运行的 Java {mainVersion}");

        string dir = System.IO.Path.Combine(AppStorage.RootDirectory, "java");
        Directory.CreateDirectory(dir);
        string archive = System.IO.Path.Combine(dir, DownloadIO.SanitizeFileName(
            string.IsNullOrWhiteSpace(name) ? $"java{mainVersion}.zip" : name));

        progress?.Report(new InstallProgress($"正在下载 Java {mainVersion}...", 5));
        await AppServices.Downloads.EnsureFileAsync(new[] { url }, archive, size, null, ct);

        progress?.Report(new InstallProgress("正在解压 Java...", 85));
        string target = System.IO.Path.Combine(dir, $"jdk-{mainVersion}");
        try { if (Directory.Exists(target)) Directory.Delete(target, true); } catch { }

        await Task.Run(() =>
        {
            string staging = target + ".new";
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
            System.IO.Compression.ZipFile.ExtractToDirectory(archive, staging, true);

            // Adoptium 压缩包内多一层 jdk-xx 目录。
            string root = staging;
            var children = Directory.GetDirectories(staging);
            if (children.Length == 1) root = children[0];

            Directory.Move(root, target);
            try { Directory.Delete(staging, true); } catch { }
        }, ct);

        try { File.Delete(archive); } catch { }

        string javaw = System.IO.Path.Combine(target, "bin", "javaw.exe");
        if (!File.Exists(javaw))
            throw new InvalidOperationException("Java 解压后缺少 javaw.exe");

        Cache.Clear();
        var runtime = Inspect(javaw)
                      ?? throw new InvalidOperationException("下载的 Java 无法运行");
        progress?.Report(new InstallProgress($"{runtime.DisplayFull} 已就绪", 100));
        return runtime;
    }
}
