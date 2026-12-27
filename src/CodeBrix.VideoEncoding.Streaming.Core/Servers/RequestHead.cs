using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace CodeBrix.VideoEncoding.Streaming.Core.Servers;

/// <summary>The request line and headers of an HTTP or RTSP request; the two protocols share the format.</summary>
internal sealed class RequestHead
{
    private readonly Dictionary<string, string> headers;

    private RequestHead(string method, string target, string protocol, Dictionary<string, string> headers)
    {
        Method = method;
        Target = target;
        Protocol = protocol;
        this.headers = headers;
        SplitTarget(target, out string path, out string query);
        Path = path;
        Query = query;
    }

    public string Method { get; }

    /// <summary>The address exactly as sent: printable ASCII without spaces, so it can be repeated in an answer.</summary>
    public string Target { get; }

    public string Protocol { get; }

    /// <summary>The path, decoded, without a slash at its end; null when the escapes in it are wrong.</summary>
    public string Path { get; }

    public string Query { get; }

    /// <summary>All headers, the first of each name.</summary>
    public IReadOnlyDictionary<string, string> Headers => headers;

    /// <summary>A header's value, or an empty string.</summary>
    public string this[string name] => headers.TryGetValue(name, out string value) ? value : string.Empty;

    /// <summary>Reads the bytes up to and including the empty line.</summary>
    /// <exception cref="RequestFormatException">The bytes are not a request.</exception>
    public static RequestHead Parse(ReadOnlySpan<byte> bytes)
    {
        string[] lines = Encoding.Latin1.GetString(bytes).Split('\n');
        string[] parts = lines[0].TrimEnd('\r').Split(' ');
        if (parts.Length != 3 || !IsToken(parts[0]) || !IsPrintable(parts[1]) || !IsPrintable(parts[2]))
            throw new RequestFormatException(400, "The request line is malformed.");

        Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        for (int i = 1; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd('\r');
            if (line.Length == 0) continue;
            if (++count > ServerLimits.MaxRequestHeaders) throw new RequestFormatException(431, "There are too many headers.");

            int colon = line.IndexOf(':');
            if (colon <= 0 || !IsToken(line.Substring(0, colon))) throw new RequestFormatException(400, "A header is malformed.");
            headers.TryAdd(line.Substring(0, colon), line.Substring(colon + 1).Trim());
        }

        return new RequestHead(parts[0], parts[1], parts[2], headers);
    }

    /// <summary>The length of the body the request announces.</summary>
    /// <param name="largest">The largest that is accepted.</param>
    /// <exception cref="RequestFormatException">The length is not a number, or more than is accepted.</exception>
    public int ContentLength(int largest = ServerLimits.MaxRequestBody)
    {
        string text = this["Content-Length"];
        if (text.Length == 0) return 0;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int length))
            throw new RequestFormatException(400, "The content length is malformed.");
        if (length > largest) throw new RequestFormatException(413, "The request body is too large.");
        return length;
    }

    /// <summary>Brings a path to the one form in which paths are compared: a leading slash and none at the end.</summary>
    public static string NormalizePath(string path) => "/" + path.Trim('/');

    private static void SplitTarget(string target, out string path, out string query)
    {
        // Players send "rtsp://host:port/path" or "http://..." (to a proxy) as well as "/path".
        int scheme = target.IndexOf("://", StringComparison.Ordinal);
        string rest = target;
        if (scheme > 0 && target[0] != '/')
        {
            int slash = target.IndexOf('/', scheme + 3);
            rest = slash < 0 ? "/" : target.Substring(slash);
        }

        int question = rest.IndexOf('?');
        query = question < 0 ? string.Empty : rest.Substring(question + 1);
        path = Decode(question < 0 ? rest : rest.Substring(0, question));
        if (path != null) path = NormalizePath(path);
    }

    private static string Decode(string path)
    {
        if (!path.Contains('%')) return path;

        byte[] bytes = new byte[path.Length];
        int length = 0;
        for (int i = 0; i < path.Length; i++)
        {
            if (path[i] != '%')
            {
                bytes[length++] = (byte)path[i];
                continue;
            }

            if (i + 2 >= path.Length) return null;
            if (!byte.TryParse(path.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte value)) return null;
            bytes[length++] = value;
            i += 2;
        }

        string text = Encoding.UTF8.GetString(bytes, 0, length);
        foreach (char c in text)
        {
            if (char.IsControl(c)) return null;
        }

        return text;
    }

    private static bool IsToken(string text)
    {
        if (text.Length == 0) return false;
        foreach (char c in text)
        {
            if (!char.IsAsciiLetterOrDigit(c) && !"!#$%&'*+-.^_`|~".Contains(c)) return false;
        }

        return true;
    }

    private static bool IsPrintable(string text)
    {
        if (text.Length == 0) return false;
        foreach (char c in text)
        {
            if (c <= ' ' || c > '~') return false;
        }

        return true;
    }
}
