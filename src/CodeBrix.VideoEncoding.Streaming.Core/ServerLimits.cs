using System;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>Fixed limits on what a connection may take, in bytes, counts and time.</summary>
internal static class ServerLimits
{
    /// <summary>The largest request line plus headers.</summary>
    public const int MaxRequestHead = 16 * 1024;

    /// <summary>The most header lines in one request.</summary>
    public const int MaxRequestHeaders = 100;

    /// <summary>The largest RTSP request body; it is read and ignored.</summary>
    public const int MaxRequestBody = 16 * 1024;

    /// <summary>The largest description of a stream that is read, from a publisher or a server.</summary>
    public const int MaxDescription = 64 * 1024;

    /// <summary>The largest body of an HTTP request that is passed to an application's handler.</summary>
    public const int MaxHttpBody = 1024 * 1024;

    /// <summary>The most bytes an HTTP client may send after its request before it is cut off.</summary>
    public const int MaxInputAfterRequest = 64 * 1024;

    /// <summary>Connections that are not (yet) watching anything, in all; more for a server with many viewers.</summary>
    public const int MaxPendingConnections = 64;

    /// <summary>Connections from one address that are not (yet) watching anything; more for a server with many viewers.</summary>
    public const int MaxPendingPerAddress = 16;

    /// <summary>Wrong credentials on one RTSP connection before it is closed.</summary>
    public const int MaxFailedLogins = 5;

    /// <summary>
    /// The kernel's send buffer for one viewer. Left to itself it grows to several megabytes, which would hide
    /// seconds of delay from the backlog limit.
    /// </summary>
    public const int SendBufferSize = 256 * 1024;

    /// <summary>The time a viewer that is being disconnected gets to finish what is being sent.</summary>
    public static readonly TimeSpan EndGrace = TimeSpan.FromSeconds(2);

    /// <summary>The time a client gets to close its side after the server has finished.</summary>
    public static readonly TimeSpan CloseGrace = TimeSpan.FromSeconds(1);

    /// <summary>The longest StopAsync waits for connections, whatever an application's event handler does.</summary>
    public static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);
}
