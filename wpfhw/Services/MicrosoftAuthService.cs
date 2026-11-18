using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using wpfhw.Views;

namespace wpfhw.Services;

public sealed class MinecraftProfile
{
    public string Uuid { get; set; } = "";
    public string Name { get; set; } = "";
    public string AccessToken { get; set; } = "";
    /// <summary>官方皮肤纹理地址（textures.minecraft.net），用于显示玩家头像。</summary>
    public string SkinUrl { get; set; } = "";
    public DateTime ExpiresAt { get; set; }

    public LaunchIdentity ToIdentity()
        => new(Name, Uuid, AccessToken, "msa");
}

public sealed class MicrosoftAuthService
{
    private const string ClientId = "00000000402b5328";
    private const string RedirectUri = "https://login.live.com/oauth20_desktop.srf";
    private const string Scope = "XboxLive.signin XboxLive.offline_access";
    private const string AuthorizeUrl = "https://login.live.com/oauth20_authorize.srf";
    private const string TokenUrl = "https://login.live.com/oauth20_token.srf";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _refreshToken;

    public MinecraftProfile? Current { get; private set; }

    /// <summary>登录状态变化（登录成功 / 退出），供启动页刷新头像与按钮。</summary>
    public event EventHandler? Changed;

    /// <summary>上次自动恢复登录失败的原因（用于界面提示，null 表示无错误）。</summary>
    public string? LastRestoreError { get; private set; }

    /// <summary>是否已保存过刷新令牌（即本机曾登录过）。</summary>
    public bool HasSavedToken => !string.IsNullOrWhiteSpace(_refreshToken);
    public bool IsSignedIn => Current != null && DateTime.UtcNow < Current.ExpiresAt;

    public MicrosoftAuthService(HttpClient http)
    {
        _http = http;
        LoadRefreshToken();
    }

    public string BuildAuthorizeUrl()
        => $"{AuthorizeUrl}?client_id={ClientId}" +
           $"&response_type=code&redirect_uri={Uri.EscapeDataString(RedirectUri)}" +
           $"&scope={Uri.EscapeDataString(Scope)}&prompt=select_account";

    public async Task<MinecraftProfile> SignInAsync(CancellationToken ct = default)
    {
        string? code = await MicrosoftLoginWindow.ShowAsync(BuildAuthorizeUrl());
        if (string.IsNullOrWhiteSpace(code))
            throw new OperationCanceledException("已取消 Microsoft 登录");

        var token = await RequestTokenAsync(new Dictionary<string, string>
        {
            ["client_id"] = ClientId,
            ["code"] = code,
            ["grant_type"] = "authorization_code",
            ["redirect_uri"] = RedirectUri,
            ["scope"] = Scope
        }, ct);

        _refreshToken = token.RefreshToken;
        SaveRefreshToken();
        return await CompleteLoginAsync(token.AccessToken, ct);
    }

    public async Task<MinecraftProfile?> TryRestoreAsync(CancellationToken ct = default)
    {
        if (Current != null && DateTime.UtcNow < Current.ExpiresAt.AddMinutes(-2))
            return Current;

        await _gate.WaitAsync(ct);
        try
        {
            if (Current != null && DateTime.UtcNow < Current.ExpiresAt.AddMinutes(-2))
                return Current;

            if (string.IsNullOrWhiteSpace(_refreshToken))
                return null;

            try
            {
                var token = await RequestTokenAsync(new Dictionary<string, string>
                {
                    ["client_id"] = ClientId,
                    ["refresh_token"] = _refreshToken,
                    ["grant_type"] = "refresh_token",
                    ["redirect_uri"] = RedirectUri,
                    ["scope"] = Scope
                }, ct);

                _refreshToken = token.RefreshToken;
                SaveRefreshToken();
                return await CompleteLoginAsync(token.AccessToken, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 之前这里静默返回 null，导致每次启动都像"没登录过"。
                // 记录原因：只有 refresh_token 真正失效（invalid_grant）才需要重新登录，
                // 网络波动/超时不应该清掉令牌。
                AppStorage.Log($"Token refresh failed: {ex.Message}");
                LastRestoreError = ex.Message;
                return null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void SignOut()
    {
        Current = null;
        _refreshToken = null;
        try { File.Delete(TokenFile); } catch { }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task<LaunchIdentity> GetIdentityAsync(CancellationToken ct = default)
    {
        if (Current == null || DateTime.UtcNow >= Current.ExpiresAt.AddMinutes(-1))
        {
            Current = await TryRestoreAsync(ct);
        }

        if (Current == null)
            throw new InvalidOperationException("请先登录 Microsoft 账号");

        return Current.ToIdentity();
    }

    private async Task<MinecraftProfile> CompleteLoginAsync(string msAccessToken, CancellationToken ct)
    {
        string xblToken = await XboxAuthenticateAsync(msAccessToken, ct);
        var (xstsToken, uhs) = await XstsAuthorizeAsync(xblToken, ct);
        var mc = await MinecraftLoginAsync(xstsToken, uhs, ct);
        var profile = await GetProfileAsync(mc.AccessToken, mc.ExpiresAt, ct);

        Current = profile;
        Changed?.Invoke(this, EventArgs.Empty);
        return profile;
    }

    private async Task<OAuthToken> RequestTokenAsync(Dictionary<string, string> form,
                                                     CancellationToken ct)
    {
        using var content = new FormUrlEncodedContent(form);
        using var response = await _http.PostAsync(TokenUrl, content, ct);
        string body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Microsoft 登录失败：{body}");

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        return new OAuthToken(
            root.GetProperty("access_token").GetString() ?? "",
            root.GetProperty("refresh_token").GetString() ?? "",
            DateTime.UtcNow.AddSeconds(root.GetProperty("expires_in").GetInt32()));
    }

    private async Task<string> XboxAuthenticateAsync(string accessToken, CancellationToken ct)
    {
        var payload = new
        {
            Properties = new
            {
                AuthMethod = "RPS",
                SiteName = "user.auth.xboxlive.com",
                RpsTicket = $"d={accessToken}"
            },
            RelyingParty = "http://auth.xboxlive.com",
            TokenType = "JWT"
        };

        using var response = await PostJsonAsync(
            "https://user.auth.xboxlive.com/user/authenticate", payload, ct);
        string body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Xbox Live 验证失败：{body}");

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("Token").GetString() ?? "";
    }

    private async Task<(string Token, string Uhs)> XstsAuthorizeAsync(string xblToken,
                                                                      CancellationToken ct)
    {
        var payload = new
        {
            Properties = new
            {
                SandboxId = "RETAIL",
                UserTokens = new[] { xblToken }
            },
            RelyingParty = "rp://api.minecraftservices.com/",
            TokenType = "JWT"
        };

        using var response = await PostJsonAsync(
            "https://xsts.auth.xboxlive.com/xsts/authorize", payload, ct);
        string body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(XstsError(body));

        using var doc = JsonDocument.Parse(body);
        string token = doc.RootElement.GetProperty("Token").GetString() ?? "";
        string uhs = doc.RootElement
            .GetProperty("DisplayClaims").GetProperty("xui")[0]
            .GetProperty("uhs").GetString() ?? "";
        return (token, uhs);
    }

    private async Task<(string AccessToken, DateTime ExpiresAt)> MinecraftLoginAsync(
        string xstsToken, string uhs, CancellationToken ct)
    {
        var payload = new { identityToken = $"XBL3.0 x={uhs};{xstsToken}" };
        using var response = await PostJsonAsync(
            "https://api.minecraftservices.com/authentication/login_with_xbox", payload, ct);
        string body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("Minecraft 账号验证失败，请确认账号可以登录游戏");

        using var doc = JsonDocument.Parse(body);
        string token = doc.RootElement.GetProperty("access_token").GetString() ?? "";
        int expires = doc.RootElement.TryGetProperty("expires_in", out var exp)
            ? exp.GetInt32() : 86400;
        return (token, DateTime.UtcNow.AddSeconds(expires));
    }

    private async Task<MinecraftProfile> GetProfileAsync(string accessToken,
                                                         DateTime expiresAt,
                                                         CancellationToken ct)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, "https://api.minecraftservices.com/minecraft/profile");
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);

        using var response = await _http.SendAsync(request, ct);
        string body = await response.Content.ReadAsStringAsync(ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new InvalidOperationException("该 Microsoft 账号未拥有 Minecraft: Java Edition");
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"读取 Minecraft 档案失败：{body}");

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        string id = root.GetProperty("id").GetString() ?? "";

        string skinUrl = "";
        if (root.TryGetProperty("skins", out var skins) && skins.ValueKind == JsonValueKind.Array)
        {
            foreach (var skin in skins.EnumerateArray())
            {
                if (!skin.TryGetProperty("url", out var url)) continue;
                bool active = !skin.TryGetProperty("state", out var state) ||
                              string.Equals(state.GetString(), "ACTIVE", StringComparison.OrdinalIgnoreCase);
                if (!active) continue;
                skinUrl = url.GetString() ?? "";
                break;
            }
        }

        // 个别账号的 profile 不返回 skins，再从官方 session server 的 textures 属性取一次。
        if (string.IsNullOrWhiteSpace(skinUrl))
            skinUrl = await GetSkinUrlFromSessionAsync(id, ct);

        return new MinecraftProfile
        {
            Uuid = FormatUuid(id),
            Name = root.GetProperty("name").GetString() ?? "",
            AccessToken = accessToken,
            SkinUrl = skinUrl,
            ExpiresAt = expiresAt
        };
    }

    /// <summary>从官方 session server 的 textures 属性里取皮肤地址。</summary>
    private async Task<string> GetSkinUrlFromSessionAsync(string uuid, CancellationToken ct)
    {
        try
        {
            string id = uuid.Replace("-", "", StringComparison.Ordinal);
            string json = await _http.GetStringAsync(
                $"https://sessionserver.mojang.com/session/minecraft/profile/{id}", ct);

            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("properties", out var properties)) return "";

            foreach (var property in properties.EnumerateArray())
            {
                if (!property.TryGetProperty("name", out var name) ||
                    !string.Equals(name.GetString(), "textures", StringComparison.OrdinalIgnoreCase))
                    continue;

                string base64 = property.GetProperty("value").GetString() ?? "";
                string decoded = Encoding.UTF8.GetString(Convert.FromBase64String(base64));
                using var textures = JsonDocument.Parse(decoded);
                if (textures.RootElement.TryGetProperty("textures", out var tex) &&
                    tex.TryGetProperty("SKIN", out var skin) &&
                    skin.TryGetProperty("url", out var url))
                    return url.GetString() ?? "";
            }
        }
        catch
        {
        }

        return "";
    }

    private async Task<HttpResponseMessage> PostJsonAsync(string url, object payload,
                                                          CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(payload);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        return await _http.PostAsync(url, content, ct);
    }

    private static string XstsError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            long xerr = doc.RootElement.TryGetProperty("XErr", out var err)
                ? err.GetInt64() : 0;
            return xerr switch
            {
                2148916233 => "该 Microsoft 账号没有 Xbox 档案，请先在 Xbox 官网创建",
                2148916235 => "该账号所在地区不支持 Xbox Live",
                2148916236 => "该账号需要完成成人验证",
                2148916237 => "该账号需要完成成人验证",
                2148916238 => "未成年人账号需要家长同意",
                _ => $"Xbox Live 授权失败（{xerr}）"
            };
        }
        catch
        {
            return "Xbox Live 授权失败";
        }
    }

    private static string FormatUuid(string id)
    {
        if (id.Length == 32)
            return $"{id[..8]}-{id[8..12]}-{id[12..16]}-{id[16..20]}-{id[20..]}";
        return id;
    }

    private static string TokenFile
        => Path.Combine(AppStorage.RootDirectory, "auth.bin");

    private void LoadRefreshToken()
    {
        try
        {
            if (!File.Exists(TokenFile)) return;
            byte[] encrypted = File.ReadAllBytes(TokenFile);
            byte[] plain = ProtectedData.Unprotect(
                encrypted, null, DataProtectionScope.CurrentUser);
            _refreshToken = Encoding.UTF8.GetString(plain);
        }
        catch
        {
            _refreshToken = null;
        }
    }

    private void SaveRefreshToken()
    {
        if (string.IsNullOrWhiteSpace(_refreshToken)) return;
        try
        {
            AppStorage.Initialize();
            byte[] plain = Encoding.UTF8.GetBytes(_refreshToken);
            byte[] encrypted = ProtectedData.Protect(
                plain, null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(TokenFile, encrypted);
        }
        catch
        {
        }
    }

    private sealed record OAuthToken(string AccessToken, string RefreshToken, DateTime ExpiresAt);
}
