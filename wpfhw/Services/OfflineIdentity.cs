using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace wpfhw.Services;

public sealed record LaunchIdentity(
    string Name,
    string Uuid,
    string AccessToken,
    string UserType);

public static class OfflineIdentity
{
    private static readonly Regex NameRule = new(@"^[A-Za-z0-9_]{3,16}$");

    public static bool IsValidName(string? name)
        => name != null && NameRule.IsMatch(name);

    /// <summary>主流启动器离线 UUID：UUID v3 of "OfflinePlayer:name"。</summary>
    public static string CreateUuid(string name)
    {
        byte[] hash = MD5.HashData(Encoding.UTF8.GetBytes("OfflinePlayer:" + name));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        string hex = Convert.ToHexString(hash).ToLowerInvariant();
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..32]}";
    }

    public static LaunchIdentity Create(string name)
        => new(name, CreateUuid(name), "0", "legacy");
}
