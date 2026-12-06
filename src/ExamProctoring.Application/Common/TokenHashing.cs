using System.Security.Cryptography;
using System.Text;

namespace ExamProctoring.Application.Common;

// One-time tokens (password reset): 32 random bytes as Base64Url, stored only as SHA-256 hex.
public static class TokenHashing
{
    public static string NewToken() => Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    public static string Sha256Hex(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
