using wpfhw.Services;

namespace wpfhw.Views;

/// <summary>加载器安装：原版 → 加载器 →（可选）Fabric API，全部放进任务管理。</summary>
public static class LoaderInstaller
{
    public static void Start(MinecraftVersionSummary summary, string display, string loader, string version,
                             bool withFabricApi = false)
    {
        JavaProvisioner.QueueIfMissing(JavaProvisioner.RequiredForMinecraft(summary.Id));
        var task = AppServices.Tasks.Add($"{summary.Id} · {display}", display);
        task.Report(0, "等待安装");

        var work = AppServices.Downloads.RunTask(task, ct => InstallAsync(task, summary, display, loader, version,
            withFabricApi, ct));

        work.ContinueWith(t =>
        {
            if (t.Exception != null)
                AppStorage.Log($"Install {summary.Id} {display} failed: {t.Exception.GetBaseException().Message}");
        }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
    }

    private static async Task InstallAsync(DownloadTask task, MinecraftVersionSummary summary, string display,
                                           string loader, string version, bool withFabricApi,
                                           CancellationToken ct)
    {
        var versions = AppServices.Versions;
        var progress = new DownloadService.TaskProgress(task, 0, 100);

        if (!versions.IsInstalled(summary.Id))
        {
            var manifest = await versions.GetManifestAsync(ct);
            var found = manifest.Versions.FirstOrDefault(v => v.Id == summary.Id);
            if (found != null) summary = found;
            await versions.InstallAsync(summary, true, progress, ct);
        }

        string profileId = loader switch
        {
            "fabric" => await versions.InstallFabricLoaderAsync(summary, version, progress, ct),
            "forge" => await versions.InstallForgeAsync(summary, version, progress, ct),
            "neoforge" => await versions.InstallNeoForgeAsync(summary, version, progress, ct),
            "optifine" => await InstallOptiFineAsync(summary, version, progress, ct),
            _ => summary.Id
        };

        string instanceLoader = loader is "fabric" or "forge" or "neoforge" or "optifine" ? loader : "vanilla";
        string name = loader switch
        {
            "fabric" => $"{summary.Id} Fabric",
            "forge" => $"{summary.Id} Forge",
            "neoforge" => $"{summary.Id} NeoForge",
            "optifine" => $"{summary.Id} OptiFine",
            _ => $"{summary.Id} 原版"
        };

        var instance = AppServices.Instances.EnsureForProfile(name, profileId, instanceLoader, summary.Id);
        InstanceFolders.EnsureCore(instance.GameDir, withMods: loader is "fabric" or "forge" or "neoforge");
        task.ResultDir = instance.GameDir;

        // Fabric API：默认随 Fabric 一起装，安装页里可以取消。
        if (loader == "fabric" && (withFabricApi || AppServices.Settings.InstallFabricApiWithLoader))
        {
            bool ok = await versions.InstallFabricApiAsync(summary.Id, instance.GameDir, progress, ct);
            if (!ok) task.Report(99, "Fabric API 未能安装，可在下载页手动下载");
        }

        task.Report(100, $"已安装实例：{name}");
    }

    private static async Task<string> InstallOptiFineAsync(MinecraftVersionSummary summary, string fileName,
                                                           IProgress<InstallProgress> progress, CancellationToken ct)
    {
        var versions = AppServices.Versions;
        var builds = await versions.GetOptiFineBuildsAsync(summary.Id, ct);
        var build = builds.FirstOrDefault(b => string.Equals(b.Filename, fileName, StringComparison.OrdinalIgnoreCase))
                    ?? builds.FirstOrDefault();
        if (build == null)
            throw new InvalidOperationException($"没有适用于 {summary.Id} 的 OptiFine");
        return await versions.InstallOptiFineAsync(summary, build, progress, ct);
    }
}
