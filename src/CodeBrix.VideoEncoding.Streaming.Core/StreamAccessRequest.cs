using System.Net;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>A client that wants to watch, as <see cref="LiveServerOptions.AllowConnection" /> sees it.</summary>
public sealed class StreamAccessRequest
{
    internal StreamAccessRequest(IPEndPoint remoteEndPoint, string path, string query, string userAgent)
    {
        RemoteEndPoint = remoteEndPoint;
        Path = path;
        Query = query;
        UserAgent = userAgent;
    }

    /// <summary>Where the connection comes from: the client, or a proxy in front of the server.</summary>
    public IPEndPoint RemoteEndPoint { get; }

    /// <summary>The path of the stream, with its leading slash, for example "/webcam".</summary>
    public string Path { get; }

    /// <summary>What followed the question mark in the address, exactly as sent; empty when there was none.</summary>
    public string Query { get; }

    /// <summary>What the client says it is; empty when it does not say. Easily forged.</summary>
    public string UserAgent { get; }
}
