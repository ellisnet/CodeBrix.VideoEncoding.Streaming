using System;

namespace CodeBrix.VideoEncoding.Streaming.Core.Servers;

/// <summary>A request that cannot be understood or is too large, with the status code to answer.</summary>
internal sealed class RequestFormatException : Exception
{
    public RequestFormatException(int statusCode, string message)
        : base(message)
    {
        StatusCode = statusCode;
    }

    public int StatusCode { get; }
}
