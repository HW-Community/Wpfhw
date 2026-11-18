using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace wpfhw.Services;

public static class JavaLocator
{
    /// <summary>读取 java.exe 的主版本号（8 / 17 / 21 / 25…），失败返回 0。</summary>
    public static int GetMajorVersion(string javaExe)
    {
        try
        {
            string exe = javaExe;
            if (exe.EndsWith("javaw.exe", StringComparison.OrdinalIgnoreCase))
            {
                string alt = Path.Combine(Path.GetDirectoryName(exe)!, "java.exe");
                if (File.Exists(alt)) exe = alt;
            }

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = "-version",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            using var p = Process.Start(psi);
            if (p == null) return 0;
            string output = p.StandardError.ReadToEnd() + p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);

            var m = Regex.Match(output, "version \"(\\d+)(?:\\.(\\d+))?");
            if (!m.Success) return 0;
            int major = int.Parse(m.Groups[1].Value);
            return major == 1 && m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : major;
        }
        catch
        {
            return 0;
        }
    }

    public static string? Find(string? configured, bool preferJavaw = true)
    {
        var candidates = Collect(configured, preferJavaw);
        return candidates.Count > 0 ? candidates[0] : null;
    }

    /// <summary>
    /// 按版本需求挑选 Java：优先使用恰好满足 minimumMajor 的最低版本，
    /// 避免用 Java 25 去跑只支持 Java 17 的 Forge 1.20.1（会撞模块导出冲突）。
    /// </summary>
    public static string? FindFor(string? configured, int minimumMajor, bool preferJavaw = true)
    {
        var candidates = Collect(configured, preferJavaw);
        if (candidates.Count == 0) return null;

        // 用户显式配置的优先，但仍然检查版本是否够用。
        string first = candidates[0];
        int firstMajor = GetMajorVersion(first);
        if (firstMajor >= minimumMajor) return first;

        // 在其它候选里找满足要求的最低版本。
        foreach (string candidate in candidates.Skip(1))
        {
            int major = GetMajorVersion(candidate);
            if (major >= minimumMajor) return candidate;
        }

        return first;
    }

    private static List<string> Collect(string? configured, bool preferJavaw)
    {
        var result = new List<string>();
        void Add(string? path)
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path) &&
                !result.Contains(path, StringComparer.OrdinalIgnoreCase))
                result.Add(path);
        }

        if (!string.IsNullOrWhiteSpace(configured))
        {
            string c = configured;
            if (Directory.Exists(c))
                c = Path.Combine(c, "bin", preferJavaw ? "javaw.exe" : "java.exe");
            if (!preferJavaw && c.EndsWith("javaw.exe", StringComparison.OrdinalIgnoreCase))
            {
                string alt = Path.Combine(Path.GetDirectoryName(c)!, "java.exe");
                Add(alt);
            }
            Add(c);
        }

        string? home = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(home)) Add(FromPath(home, preferJavaw));

        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "")
                 .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            Add(FromBin(dir.Trim(), preferJavaw));
        }

        string[] roots =
        {
            @"C:\Program Files\Java",
            @"C:\Program Files\Eclipse Adoptium",
            @"C:\Program Files\Microsoft",
            @"C:\Program Files\Zulu",
            @"C:\Program Files\BellSoft",
            @"C:\Program Files\Amazon Corretto",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "Eclipse Adoptium")
        };

        foreach (string root in roots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (string dir in Directory.EnumerateDirectories(root)
                         .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
            {
                Add(FromBin(Path.Combine(dir, "bin"), preferJavaw));
            }
        }

        string? runtimeRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            ".minecraft", "runtime");
        if (Directory.Exists(runtimeRoot))
        {
            foreach (string dir in Directory.EnumerateDirectories(runtimeRoot)
                         .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
            {
                Add(FromPath(dir, preferJavaw));
            }
        }

        return result;
    }

    /// <summary>Minecraft 官方运行时结构：&lt;root&gt;\&lt;component&gt;\&lt;platform&gt;\bin\javaw.exe</summary>
    private static string? FromPath(string root, bool preferJavaw)
    {
        string? direct = FromBin(Path.Combine(root, "bin"), preferJavaw);
        if (direct != null) return direct;

        if (!Directory.Exists(root)) return null;
        foreach (string platform in Directory.EnumerateDirectories(root))
        {
            string? found = FromBin(Path.Combine(platform, "bin"), preferJavaw);
            if (found != null) return found;
        }
        return null;
    }

    private static string? FromBin(string? bin, bool preferJavaw)
    {
        if (string.IsNullOrWhiteSpace(bin)) return null;
        string? preferred = Path.Combine(bin, preferJavaw ? "javaw.exe" : "java.exe");
        if (File.Exists(preferred)) return preferred;
        string? fallback = Path.Combine(bin, preferJavaw ? "java.exe" : "javaw.exe");
        return File.Exists(fallback) ? fallback : null;
    }
}
