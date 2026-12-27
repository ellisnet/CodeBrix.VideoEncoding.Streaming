using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using CodeBrix.VideoEncoding.Streaming.Core.Servers;

namespace CodeBrix.VideoEncoding.Streaming.Core.Client;

/// <summary>The status line and headers of what an RTSP server sends.</summary>
internal sealed class ResponseHead
{
    private readonly List<KeyValuePair<string, string>> headers;

    private ResponseHead(int statusCode, string reason, List<KeyValuePair<string, string>> headers)
    {
        StatusCode = statusCode;
        Reason = reason;
        this.headers = headers;
    }

    /// <summary>The status code, or 0 when the server sent a request of its own.</summary>
    public int StatusCode { get; }

    /// <summary>The server's words for the status.</summary>
    public string Reason { get; }

    /// <summary>What came behind the head, or null when there was nothing.</summary>
    public byte[] Body { get; set; }

    /// <summary>The first header with a name, or an empty string.</summary>
    public string this[string name]
    {
        get
        {
            foreach (string value in All(name)) return value;
            return string.Empty;
        }
    }

    /// <summary>Every header with a name. A server that knows several ways to log in sends one for each.</summary>
    public IEnumerable<string> All(string name)
    {
        foreach (KeyValuePair<string, string> header in headers)
        {
            if (string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase)) yield return header.Value;
        }
    }

    /// <summary>Reads the bytes up to and including the empty line.</summary>
    /// <exception cref="RequestFormatException">The bytes are not RTSP.</exception>
    public static ResponseHead Parse(ReadOnlySpan<byte> bytes)
    {
        string[] lines = Encoding.Latin1.GetString(bytes).Split('\n');
        string first = lines[0].TrimEnd('\r');
        string[] parts = first.Split(' ', 3);
        int statusCode = 0;
        bool isAnswer = first.StartsWith("RTSP/", StringComparison.Ordinal) && parts.Length > 1
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out statusCode);
        if (!isAnswer && !first.EndsWith(" RTSP/1.0", StringComparison.Ordinal)) throw new RequestFormatException(400, "The status line is malformed.");

        List<KeyValuePair<string, string>> headers = new List<KeyValuePair<string, string>>();
        for (int i = 1; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd('\r');
            int colon = line.IndexOf(':');
            if (colon > 0) headers.Add(new KeyValuePair<string, string>(line.Substring(0, colon).Trim(), line.Substring(colon + 1).Trim()));
        }

        return new ResponseHead(statusCode, parts.Length > 2 ? parts[2] : string.Empty, headers);
    }

    /// <summary>The length of the body behind the head.</summary>
    /// <exception cref="RequestFormatException">The length is not a number.</exception>
    public int ContentLength()
    {
        string text = this["Content-Length"];
        if (text.Length == 0) return 0;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int length)
            ? length
            : throw new RequestFormatException(400, "The content length is malformed.");
    }
}
