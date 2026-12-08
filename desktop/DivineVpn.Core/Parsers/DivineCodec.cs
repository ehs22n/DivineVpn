using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DivineVpn.Core.Parsers;

/// <summary>
/// Encrypts and decrypts DivineVpn-exclusive payloads (<c>divine://v1.&lt;base64url&gt;</c>)
/// using AES-256-GCM so server-issued configs only open inside DivineVpn.
/// </summary>
public static class DivineCodec
{
    public const string Prefix = "divine://v1.";
    private static readonly byte[] AssociatedData = Encoding.UTF8.GetBytes("divine-vpn-v1");
    private const byte KeyMask = 0x5A;
    private static readonly byte[] MaskedKey =
    [
        0x0C, 0xFF, 0xA3, 0xA3, 0x1D, 0x98, 0x0E, 0x48,
        0x61, 0x06, 0xCA, 0x49, 0xF2, 0xB4, 0x6E, 0x12,
        0x75, 0x4E, 0xDD, 0x19, 0x96, 0x8B, 0x7C, 0x0C,
        0x30, 0x2D, 0xCF, 0xC9, 0x48, 0xFD, 0xDF, 0xD2
    ];

    private static byte[] UnmaskKey()
    {
        var key = new byte[MaskedKey.Length];
        for (int i = 0; i < MaskedKey.Length; i++)
            key[i] = (byte)(MaskedKey[i] ^ KeyMask);
        return key;
    }

    public static bool IsDivinePayload(string? input)
        => !string.IsNullOrWhiteSpace(input) &&
           input.TrimStart().StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    public static string Encrypt(string plaintext)
    {
        var key = UnmaskKey();
        try
        {
            var plainBytes = Encoding.UTF8.GetBytes(plaintext);
            var nonce = new byte[12];
            RandomNumberGenerator.Fill(nonce);
            var cipher = new byte[plainBytes.Length];
            var tag = new byte[16];

            using (var aes = new AesGcm(key, 16))
            {
                aes.Encrypt(nonce, plainBytes, cipher, tag, AssociatedData);
            }

            var combined = new byte[nonce.Length + cipher.Length + tag.Length];
            Buffer.BlockCopy(nonce, 0, combined, 0, nonce.Length);
            Buffer.BlockCopy(cipher, 0, combined, nonce.Length, cipher.Length);
            Buffer.BlockCopy(tag, 0, combined, nonce.Length + cipher.Length, tag.Length);

            var token = Convert.ToBase64String(combined)
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
            return Prefix + token;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static bool TryDecrypt(string? input, out string plaintext)
    {
        plaintext = string.Empty;
        if (!IsDivinePayload(input)) return false;

        var trimmed = input!.Trim();
        var body = Regex.Replace(trimmed[Prefix.Length..], @"\s+", "");
        if (body.Length == 0) return false;

        var b64 = body.Replace('-', '+').Replace('_', '/');
        var mod = b64.Length % 4;
        if (mod != 0) b64 = b64.PadRight(b64.Length + (4 - mod), '=');

        byte[] combined;
        try
        {
            combined = Convert.FromBase64String(b64);
        }
        catch
        {
            return false;
        }

        // Minimum length: 12-byte nonce + 16-byte GCM tag
        if (combined.Length < 28) return false;

        var key = UnmaskKey();
        try
        {
            var nonce = combined.AsSpan(0, 12);
            var cipherLen = combined.Length - 12 - 16;
            var cipher = combined.AsSpan(12, cipherLen);
            var tag = combined.AsSpan(12 + cipherLen, 16);
            var plainBytes = new byte[cipherLen];

            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, cipher, tag, plainBytes, AssociatedData);
            plaintext = Encoding.UTF8.GetString(plainBytes);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
