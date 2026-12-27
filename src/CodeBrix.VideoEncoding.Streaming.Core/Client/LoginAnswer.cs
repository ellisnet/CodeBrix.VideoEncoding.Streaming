using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CodeBrix.VideoEncoding.Streaming.Core.Servers;

namespace CodeBrix.VideoEncoding.Streaming.Core.Client;

/// <summary>
/// Answers a server's log-in question: Digest with SHA-256 or MD5 (RFC 7616 and its forerunners), or Basic (RFC 7617).
/// </summary>
/// <remarks>Header text is Latin-1 here, one character per byte. Names and passwords are turned into that form first.</remarks>
internal sealed class LoginAnswer
{
    private readonly string userName;
    private readonly string password;

    private int strength;
    private Dictionary<string, string> digest;
    private uint nonceCount;

    public LoginAnswer(string userName, string password)
    {
        this.userName = ToHeaderText(userName);
        this.password = ToHeaderText(password ?? string.Empty);
    }

    /// <summary>Takes the strongest of the ways a server offers. False when none of them is known.</summary>
    public bool TryAccept(IEnumerable<string> challenges)
    {
        strength = 0;
        digest = null;
        nonceCount = 0;
        foreach (string challenge in challenges)
        {
            if (strength < 1 && challenge.StartsWith("Basic", StringComparison.OrdinalIgnoreCase)) strength = 1;
            if (!challenge.StartsWith("Digest ", StringComparison.OrdinalIgnoreCase)) continue;

            Dictionary<string, string> fields = Credentials.ReadFields(challenge.Substring(7));
            int offered = StrengthOf(fields);
            if (offered <= strength || !fields.ContainsKey("realm") || !fields.ContainsKey("nonce")) continue;
            strength = offered;
            digest = fields;
        }

        return strength > 0;
    }

    /// <summary>The Authorization header for one request, with its line end; empty before the server has asked.</summary>
    public string HeaderFor(string method, string url)
    {
        if (strength == 0) return string.Empty;
        if (digest == null) return $"Authorization: Basic {Convert.ToBase64String(Encoding.Latin1.GetBytes($"{userName}:{password}"))}\r\n";

        string realm = digest["realm"];
        string nonce = digest["nonce"];
        string secret = Hash($"{userName}:{realm}:{password}");
        string request = Hash($"{method}:{url}");
        StringBuilder header = new StringBuilder("Authorization: Digest ");
        header.Append(CultureInfo.InvariantCulture, $"username=\"{Quote(userName)}\", realm=\"{Quote(realm)}\", nonce=\"{Quote(nonce)}\", uri=\"{url}\", ");
        if (AsksForQuality(digest))
        {
            string count = (++nonceCount).ToString("x8", CultureInfo.InvariantCulture);
            string own = Credentials.NewNonce();
            header.Append(CultureInfo.InvariantCulture, $"qop=auth, nc={count}, cnonce=\"{own}\", response=\"{Hash($"{secret}:{nonce}:{count}:{own}:auth:{request}")}\"");
        }
        else
        {
            header.Append(CultureInfo.InvariantCulture, $"response=\"{Hash($"{secret}:{nonce}:{request}")}\"");
        }

        if (digest.TryGetValue("algorithm", out string algorithm)) header.Append(", algorithm=").Append(algorithm);
        if (digest.TryGetValue("opaque", out string opaque)) header.Append(CultureInfo.InvariantCulture, $", opaque=\"{Quote(opaque)}\"");
        return header.Append("\r\n").ToString();
    }

    private static int StrengthOf(Dictionary<string, string> fields)
    {
        // A server that insists on a checksum of the body ("auth-int" only) cannot be answered.
        if (fields.TryGetValue("qop", out string quality) && quality.Length > 0 && !AsksForQuality(fields)) return 0;
        if (!fields.TryGetValue("algorithm", out string algorithm)) return 2;
        return algorithm.ToUpperInvariant() switch
        {
            "MD5" => 2,
            "SHA-256" => 3,
            _ => 0
        };
    }

    private static bool AsksForQuality(Dictionary<string, string> fields)
    {
        if (!fields.TryGetValue("qop", out string quality)) return false;
        foreach (string item in quality.Split(','))
        {
            if (item.Trim().Equals("auth", StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    private static string ToHeaderText(string text) => Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(text));

    private static string Quote(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private string Hash(string text)
    {
        byte[] bytes = Encoding.Latin1.GetBytes(text);
        return Convert.ToHexStringLower(strength == 3 ? SHA256.HashData(bytes) : MD5.HashData(bytes));
    }
}
