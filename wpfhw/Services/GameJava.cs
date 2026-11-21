namespace wpfhw.Services;

/// <summary>
/// 选择实例使用的 Java：实例指定 &gt; 全局设置 &gt; 自动匹配；都没有时自动下载。
/// </summary>
public static class GameJava
{
    public static async Task<JavaRuntime> EnsureAsync(GameInstance instance, MinecraftVersionJson version,
                                                      IProgress<string>? progress, CancellationToken ct)
    {
        int required = version.JavaVersion?.MajorVersion ?? 0;

        // 实例/全局里手动指定的 Java 优先；版本太旧或太新都回退到自动匹配。
        foreach (string? configured in new[] { instance.JavaPath, AppServices.Settings.JavaPath })
        {
            if (string.IsNullOrWhiteSpace(configured)) continue;
            var runtime = JavaManager.Inspect(configured);
            if (runtime != null && IsCompatible(runtime.Major, required))
                return runtime;
        }

        var matched = JavaManager.FindMatching(required);
        if (matched != null) return matched;

        progress?.Report(JavaManager.FindMatching(required) == null
            ? $"没有找到 Java {required}，正在自动下载..."
            : $"正在准备 Java {required}...");
        var bridge = new Progress<InstallProgress>(p => progress?.Report(p.Message));
        return await JavaManager.EnsureAsync(required, bridge, ct);
    }

    private static bool IsCompatible(int actual, int required)
        => required <= 0 || (actual >= required && actual <= required + 4);
}
