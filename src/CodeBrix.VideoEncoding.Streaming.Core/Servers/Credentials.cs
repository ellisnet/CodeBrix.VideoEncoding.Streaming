using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace CodeBrix.VideoEncoding.Streaming.Core.Servers;

/// <summary>
/// Checks the user name and password: HTTP Basic (RFC 7617) and RTSP Digest (RFC 2069, the form every RTSP player
/// knows). Comparisons take the same time wherever the texts differ.
/// </summary>
internal sealed class Credentials
{
    private readonly string realm;
    private readonly byte[] userNameHash;
    private readonly byte[] passwordHash;
    private readonly string digestSecret;

    public Credentials(string userName, string password, string realm)
    {
        this.realm = realm;
        userNameHash = SHA256.HashData(Encoding.UTF8.GetBytes(userName));
        passwordHash = SHA256.HashData(Encoding.UTF8.GetBytes(password));
        digestSecret = Md5($"{userName}:{realm}:{password}");
    }

    public string BasicChallenge => $"Basic realm=\"{realm}\", charset=\"UTF-8\"";

    public bool IsBasicValid(string authorization)
    {
        if (!authorization.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) return false;

        byte[] decoded = new byte[authorization.Length];
        if (!Convert.TryFromBase64String(authorization.Substring(6).Trim(), decoded, out int length)) return false;

        ReadOnlySpan<byte> pair = decoded.AsSpan(0, length);
        int colon = pair.IndexOf((byte)':');
        if (colon < 0) return false;

        // Hashes have one length, so the comparison gives away neither the length nor the place of a difference.
        bool user = CryptographicOperations.FixedTimeEquals(SHA256.HashData(pair.Slice(0, colon)), userNameHash);
        bool password = CryptographicOperations.FixedTimeEquals(SHA256.HashData(pair.Slice(colon + 1)), passwordHash);
        return user & password;
    }

    public static string NewNonce() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    public string DigestChallenge(string nonce) => $"Digest realm=\"{realm}\", nonce=\"{nonce}\"";

    /// <summary>
    /// Checks a Digest answer. The address inside it is taken as sent: players use the address of the whole stream
    /// for the requests about its parts. The nonce belongs to one connection, so an answer is useless on another.
    /// </summary>
    public bool IsDigestValid(string authorization, string method, string nonce)
    {
        if (!authorization.StartsWith("Digest ", StringComparison.OrdinalIgnoreCase)) return false;

        Dictionary<string, string> fields = ReadFields(authorization.Substring(7));
        if (!fields.TryGetValue("username", out string userName)
            || !fields.TryGetValue("nonce", out string answeredNonce)
            || !fields.TryGetValue("uri", out string uri)
            || !fields.TryGetValue("response", out string response))
        {
            return false;
        }

        string expected = Md5($"{digestSecret}:{nonce}:{Md5($"{method}:{uri}")}");

        // Header text was read as Latin-1, one character per byte; going back gives the bytes that were sent.
        bool user = CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.Latin1.GetBytes(userName)), userNameHash);
        bool answer = CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(response.ToLowerInvariant()), Encoding.ASCII.GetBytes(expected));
        return user & answer & string.Equals(answeredNonce, nonce, StringComparison.Ordinal);
    }

    private static string Md5(string text) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>Reads "name=value" pairs with commas between them; values may be quoted.</summary>
    public static Dictionary<string, string> ReadFields(string text)
    {
        Dictionary<string, string> fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int position = 0;
        while (position < text.Length)
        {
            int equals = text.IndexOf('=', position);
            if (equals < 0) break;

            string name = text.Substring(position, equals - position).Trim(' ', ',', '\t');
            position = equals + 1;
            StringBuilder value = new StringBuilder();
            if (position < text.Length && text[position] == '"')
            {
                for (position++; position < text.Length && text[position] != '"'; position++)
                {
                    if (text[position] == '\\' && position + 1 < text.Length) position++;
                    value.Append(text[position]);
                }

                position++;
            }
            else
            {
                for (; position < text.Length && text[position] != ','; position++) value.Append(text[position]);
            }

            fields.TryAdd(name, value.ToString().Trim());
        }

        return fields;
    }
}
