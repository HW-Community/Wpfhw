using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace wpfhw.Services;

/// <summary>CLI 里可直接展示给用户的错误（网络、HTTP 状态、找不到项目等）。</summary>
internal sealed class ModrinthCliException : Exception
{
    public ModrinthCliException(string message) : base(message)
    {
    }
}

/// <summary>
/// CLI 用的 Modrinth API 客户端。只做 CLI 需要的搜索 / 项目 / 版本查询，
/// 与 UI 用的 ModrinthDownloadView 分开，避免 CLI 依赖任何 WPF 组件。
/// </summary>
internal sealed class ModrinthCliClient
{
    private const string ApiBase = "https://api.modrinth.com/v2";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;

    public ModrinthCliClient(HttpClient http) => _http = http;

    /// <summary>搜索项目。<paramref name="index"/> 为 downloads 或 relevance。</summary>
    public async Task<IReadOnlyList<ModSearchHit>> SearchAsync(
        string query, int limit, string index, CancellationToken ct)
    {
        string url = $"{ApiBase}/search?query={Uri.EscapeDataString(query)}" +
                     $"&limit={limit}&index={index}";
        string json = await GetStringAsync(url, "search", ct).ConfigureAwait(false);
        ModSearchResponse? response =
            JsonSerializer.Deserialize<ModSearchResponse>(json, JsonOptions);
        return response?.Hits ?? new List<ModSearchHit>();
    }

    /// <summary>
    /// 把用户输入解析成项目 slug/id：先按 slug/title 精确匹配（忽略大小写），
    /// 否则取搜索结果第一条。找不到返回 null。
    /// </summary>
    public async Task<string?> ResolveProjectAsync(string name, CancellationToken ct)
    {
        IReadOnlyList<ModSearchHit> hits =
            await SearchAsync(name, 5, "relevance", ct).ConfigureAwait(false);
        if (hits.Count == 0)
        {
            return null;
        }

        foreach (ModSearchHit hit in hits)
        {
            if (string.Equals(hit.Slug, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(hit.Title, name, StringComparison.OrdinalIgnoreCase))
            {
                return FirstNonEmpty(hit.Slug, hit.ProjectId);
            }
        }

        return FirstNonEmpty(hits[0].Slug, hits[0].ProjectId);
    }

    public async Task<ModrinthProjectInfo> GetProjectAsync(string project, CancellationToken ct)
    {
        string url = $"{ApiBase}/project/{Uri.EscapeDataString(project)}";
        string json = await GetStringAsync(url, "info", ct).ConfigureAwait(false);
        ModrinthProjectInfo? info =
            JsonSerializer.Deserialize<ModrinthProjectInfo>(json, JsonOptions);
        return info ?? new ModrinthProjectInfo();
    }

    public async Task<IReadOnlyList<ModrinthCliVersion>> GetVersionsAsync(
        string project, CancellationToken ct)
    {
        string url = $"{ApiBase}/project/{Uri.EscapeDataString(project)}/version";
        string json = await GetStringAsync(url, "versions", ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<List<ModrinthCliVersion>>(json, JsonOptions)
               ?? new List<ModrinthCliVersion>();
    }

    private async Task<string> GetStringAsync(string url, string label, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using HttpResponseMessage response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            int status = (int)response.StatusCode;
            if (status < 200 || status >= 300)
            {
                throw new ModrinthCliException($"{label} HTTP {status}");
            }

            return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (TaskCanceledException)
        {
            throw new ModrinthCliException($"{label} failed: 请求超时");
        }
        catch (ModrinthCliException)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            // 把最内层错误（TLS/DNS/连接被拒）也带上，CLI 输出才足够定位问题。
            Exception deepest = ex;
            while (deepest.InnerException is { } innerException)
            {
                deepest = innerException;
            }

            string detail = string.IsNullOrWhiteSpace(deepest.Message) ? ex.Message : deepest.Message;
            throw new ModrinthCliException($"{label} failed: {detail}");
        }
    }

    private static string FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;
}

internal sealed class ModrinthProjectInfo
{
    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("slug")]
    public string Slug { get; set; } = string.Empty;

    [JsonPropertyName("project_type")]
    public string ProjectType { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("downloads")]
    public long Downloads { get; set; }
}

internal sealed class ModrinthCliVersion
{
    [JsonPropertyName("version_number")]
    public string VersionNumber { get; set; } = string.Empty;

    [JsonPropertyName("version_type")]
    public string VersionType { get; set; } = string.Empty;

    [JsonPropertyName("date_published")]
    public DateTimeOffset? DatePublished { get; set; }

    [JsonPropertyName("files")]
    public List<ModFile> Files { get; set; } = new();
}
