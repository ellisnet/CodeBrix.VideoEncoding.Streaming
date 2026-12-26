using System;

namespace CodeBrix.VideoEncoding.Streaming;

/// <summary>Why an <see cref="RtspPublisher" /> could not send its stream, in words fit for a user.</summary>
public sealed class RtspPublishException : Exception
{
    internal RtspPublishException(string message, Exception innerException = null)
        : base(message, innerException)
    {
    }

    internal RtspPublishException(int statusCode, string message)
        : base(message)
    {
        StatusCode = statusCode;
    }

    /// <summary>The RTSP status code with which the server refused, for example 401 or 404; 0 when it was something else.</summary>
    public int StatusCode { get; }

    /// <summary>True when the same attempt would be refused again, so that there is no point in repeating it.</summary>
    internal bool IsFinal => StatusCode is 401 or 403;
}
