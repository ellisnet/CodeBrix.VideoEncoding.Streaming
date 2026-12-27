using System;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>
/// Why an <see cref="RtspPublisher" /> or an <see cref="RtspReceiver" /> has no connection with its server, in words
/// fit for a user.
/// </summary>
public sealed class RtspConnectionException : Exception
{
    internal RtspConnectionException(string message, Exception innerException = null)
        : base(message, innerException)
    {
    }

    internal RtspConnectionException(int statusCode, string message)
        : base(message)
    {
        StatusCode = statusCode;
    }

    /// <summary>The RTSP status code with which the server refused, for example 401 or 404; 0 when it was something else.</summary>
    public int StatusCode { get; }

    /// <summary>Another address the server names instead, or null.</summary>
    internal string RedirectAddress { get; init; }

    /// <summary>
    /// True when the server refused the log-in (401 or 403), so that the same attempt would be refused again and there is
    /// no point in repeating it.
    /// </summary>
    public bool IsLoginRefused => StatusCode is 401 or 403;
}
