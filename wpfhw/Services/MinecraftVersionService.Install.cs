using System.IO;
using System.Text.Json;

namespace wpfhw.Services;

/// <summary>
/// 原版安装的并行调度部分：先把版本 JSON、客户端、全部依赖库、日志配置、资源索引和资源文件
/// 一次性拆成下载任务，再按设置页的并发线程数同时下载，进度按文件大小加权统计。
/// </summary>
public sealed partial class MinecraftVersionService
{
    private const string BmclapiAssets = "https://bmclapi2.bangbang93.com/assets";
    private const string BmclapiMaven = "https://bmclapi2.bangbang93.com/maven/";
    private const string OfficialAssets = "https://resources.download.minecraft.net";
    private const string OfficialLibraries = "https://libraries.minecraft.net";

    public async Task InstallAsync(MinecraftVersionSummary summary,
                                   bool downloadAssets,
                                   IProgress<InstallProgress>? progress,
                                   CancellationToken ct)
    {
        progress?.Report(new InstallProgress($"准备安装 {summary.Id}...", 0));

        string versionDir = Path.Combine(VersionsRoot, summary.Id);
        Directory.CreateDirectory(versionDir);

        // 1. 版本 JSON（必须先下，它决定其余所有文件）。
        string jsonPath = Path.Combine(versionDir, $"{summary.Id}.json");
        string bmclapiJson = $"{BmclapiRoot}/version/{Uri.EscapeDataString(summary.Id)}/json";
        await _downloads.EnsureFileAsync(
            Mirrors(summary.Url, bmclapiJson), jsonPath, 0, null, ct);

        var version = await GetVersionJsonAsync(summary.Id, ct);

        // 2. 收集所有下载项。
        var jobs = new List<InstallJob>();

        if (version.Downloads?.Client is { Url: string clientUrl } client)
        {
            string jarPath = Path.Combine(versionDir, $"{summary.Id}.jar");
            string bmclapiClient = $"{BmclapiRoot}/version/{Uri.EscapeDataString(summary.Id)}/client";
            long size = client.Size > 0 ? client.Size : 0;
            jobs.Add(new InstallJob(Mirrors(clientUrl, bmclapiClient), jarPath, size, client.Sha1,
                Math.Max(1, size / 1_000_000.0), "客户端", () => { }));
        }

        // 旧版本会有重复的 natives-only 库条目，按目标路径去重，避免并发写同一个文件。
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var library in version.Libraries.Where(l => MinecraftRules.IsAllowed(l.Rules)))
        {
            AddLibraryJob(jobs, library, BmclapiMaven, "依赖库", seenTargets);
        }

        if (version.Logging?.Client?.File is { Url: not null, Id: not null } logFile &&
            !string.IsNullOrWhiteSpace(logFile.Url) && !string.IsNullOrWhiteSpace(logFile.Id))
        {
            // 日志配置极小且 BMCLAPI 未镜像，直接走官方源。
            string logDir = Path.Combine(AssetsRoot, "log_configs");
            jobs.Add(new InstallJob(new[] { logFile.Url }, Path.Combine(logDir, logFile.Id),
                logFile.Size, null, 0.05, "日志配置", () => { }));
        }

        string assetIndexId = version.AssetIndex?.Id ?? version.Assets ?? "";
        if (version.AssetIndex?.Url is string assetIndexUrl && !string.IsNullOrWhiteSpace(assetIndexId))
        {
            string indexDir = Path.Combine(AssetsRoot, "indexes");
            string indexPath = Path.Combine(indexDir, $"{assetIndexId}.json");
            string? bmclapiIndex = string.IsNullOrWhiteSpace(version.AssetIndex.Sha1)
                ? null
                : $"{BmclapiRoot}/v1/packages/{version.AssetIndex.Sha1}/{assetIndexId}.json";
            var indexUrls = bmclapiIndex == null
                ? new[] { assetIndexUrl }
                : Mirrors(assetIndexUrl, bmclapiIndex);

            // 资源索引很小，单独等它下载完，才能知道要下哪些资源文件。
            await _downloads.EnsureFileAsync(
                indexUrls, indexPath, version.AssetIndex.Size, version.AssetIndex.Sha1, ct);

            if (downloadAssets)
                AddAssetJobs(jobs, indexPath);
        }

        // 3. 并行下载。
        progress?.Report(new InstallProgress(
            jobs.Count == 0 ? "无需下载新文件" : $"开始并行下载（{(int)Math.Max(1, _downloads.MaxThreads)} 线程）",
            1, ""));
        await RunJobsAsync(jobs, progress, ct);

        // 全部文件到位后才标记安装完成；中途失败不会留下“已安装”的假状态。
        File.WriteAllText(Path.Combine(versionDir, ".installed"), DateTime.Now.ToString("O"));
        progress?.Report(new InstallProgress("安装完成", 100, ""));
    }

    private void AddLibraryJob(List<InstallJob> jobs, MinecraftLibrary library,
                               string mavenMirror, string category, HashSet<string> seenTargets)
    {
        // 有 downloads 但 artifact 为空的库只有 natives 分类包，
        // 不能按 Maven 路径去猜一个并不存在的主 jar（1.0 的 jinput-platform 就是这种）。
        bool hasDeclaredArtifact = library.Downloads == null || library.Downloads.Artifact != null;
        string? artifactPath = hasDeclaredArtifact ? library.ArtifactPath : null;
        string? artifactUrl = library.Downloads?.Artifact?.Url;
        if (artifactPath != null)
        {
            if (string.IsNullOrWhiteSpace(artifactUrl))
            {
                string baseUrl = string.IsNullOrWhiteSpace(library.Url)
                    ? OfficialLibraries : library.Url;
                artifactUrl = baseUrl.TrimEnd('/') + "/" + artifactPath;
            }

            string dest = Path.Combine(LibrariesRoot,
                artifactPath.Replace('/', Path.DirectorySeparatorChar));
            long size = library.Downloads?.Artifact?.Size ?? 0;
            if (seenTargets.Add(dest))
            {
                jobs.Add(new InstallJob(
                    Mirrors(artifactUrl, mavenMirror + artifactPath),
                    dest, size, library.Downloads?.Artifact?.Sha1,
                    Math.Max(0.35, size / 1_000_000.0), category, () => { }));
            }
        }

        string? nativeKey = MinecraftRules.NativeClassifier(library);
        if (nativeKey != null && library.Downloads?.Classifiers != null &&
            library.Downloads.Classifiers.TryGetValue(nativeKey, out var native))
        {
            string? nativePath = native.Path;
            string? nativeUrl = native.Url;
            if (nativePath != null && nativeUrl != null)
            {
                string dest = Path.Combine(LibrariesRoot,
                    nativePath.Replace('/', Path.DirectorySeparatorChar));
                if (seenTargets.Add(dest))
                {
                    jobs.Add(new InstallJob(
                        Mirrors(nativeUrl, mavenMirror + nativePath),
                        dest, native.Size, native.Sha1,
                        Math.Max(0.35, native.Size / 1_000_000.0), category, () => { }));
                }
            }
        }
    }

    private void AddAssetJobs(List<InstallJob> jobs, string indexPath)
    {
        AssetIndexFile? index;
        try
        {
            index = JsonSerializer.Deserialize<AssetIndexFile>(File.ReadAllText(indexPath), JsonOptions);
        }
        catch
        {
            return;
        }

        if (index?.Objects == null || index.Objects.Count == 0) return;

        foreach (var asset in index.Objects.Values)
        {
            if (string.IsNullOrWhiteSpace(asset.Hash) || asset.Hash.Length < 2)
                continue;

            string rel = Path.Combine(asset.Hash[..2], asset.Hash);
            string dest = Path.Combine(AssetsRoot, "objects", rel);
            if (IsFileReady(dest, asset.Size))
                continue;

            jobs.Add(new InstallJob(
                Mirrors($"{OfficialAssets}/{asset.Hash[..2]}/{asset.Hash}",
                        $"{BmclapiAssets}/{asset.Hash[..2]}/{asset.Hash}"),
                dest, asset.Size, asset.Hash,
                Math.Max(0.12, asset.Size / 30_000.0), "资源文件",
                () => { }));
        }
    }

    /// <summary>按并发上限跑完所有任务，进度按权重（大致等于字节数）汇总。</summary>
    private async Task RunJobsAsync(List<InstallJob> jobs, IProgress<InstallProgress>? progress,
                                    CancellationToken ct)
    {
        if (jobs.Count == 0) return;

        double totalWeight = jobs.Sum(j => j.Weight);
        double doneWeight = 0;
        int done = 0;
        double lastPercent = -1;

        void Report(string message)
        {
            double percent = totalWeight <= 0 ? 100 : 1 + 98 * Volatile.Read(ref doneWeight) / totalWeight;
            if (percent - lastPercent < 0.4) return;
            lastPercent = percent;
            progress?.Report(new InstallProgress(message, Math.Min(99, percent),
                $"{Volatile.Read(ref done)}/{jobs.Count} 文件"));
        }

        var failed = new System.Collections.Concurrent.ConcurrentQueue<(string File, string Error)>();

        await Parallel.ForEachAsync(jobs,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, _downloads.MaxThreads),
                CancellationToken = ct
            },
            async (job, token) =>
            {
                try
                {
                    await _downloads.EnsureFileAsync(job.Urls, job.Path, job.Size, job.Sha1, token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // 单个文件失败（如镜像 503/限流）不应让整个版本安装中断，记下后继续。
                    AppStorage.Log($"File skipped ({Path.GetFileName(job.Path)}): {ex.Message}");
                    failed.Enqueue((Path.GetFileName(job.Path), ex.Message));
                    return;
                }

                Interlocked.Increment(ref done);
                AddWeight(ref doneWeight, job.Weight);
                Report($"下载{job.Category}");
            });

        if (failed.Count > 0)
        {
            var first = failed.ToArray()[0];
            progress?.Report(new InstallProgress(
                $"完成，{failed.Count} 个文件下载失败（可重试）", 99, $"{done}/{jobs.Count} 文件"));
            throw new IOException(
                $"{failed.Count} 个文件下载失败，例如 {first.File}：{first.Error}");
        }

        progress?.Report(new InstallProgress("所有文件已就绪", 99, $"{done}/{jobs.Count} 文件"));
    }

    /// <summary>并发累计 double：用自旋 CAS 避免丢更新。</summary>
    private static void AddWeight(ref double location, double value)
    {
        double current = Volatile.Read(ref location);
        double updated;
        do
        {
            updated = current + value;
            current = Interlocked.CompareExchange(ref location, updated, current);
        }
        while (current != updated);
    }

    /// <summary>首选源在前，另一个源作为回退。</summary>
    private string[] Mirrors(string official, string bmclapi)
        => UseBmclapi
            ? new[] { bmclapi, official }
            : new[] { official, bmclapi };

    private static bool IsFileReady(string path, long expectedSize)
    {
        try
        {
            if (!File.Exists(path)) return false;
            long length = new FileInfo(path).Length;
            return expectedSize > 0 ? length == expectedSize : length > 0;
        }
        catch
        {
            return false;
        }
    }
}
