namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>What an <see cref="RtspPublisher" /> is doing.</summary>
public enum RtspPublisherState
{
    /// <summary>Not started, stopped, or finished because the stream has ended.</summary>
    Stopped = 0,

    /// <summary>Connecting to the server and agreeing on the stream.</summary>
    Connecting = 1,

    /// <summary>Connected: the server gets the stream.</summary>
    Publishing = 2,

    /// <summary>The connection failed or was lost, and the publisher waits before it tries again.</summary>
    Waiting = 3,

    /// <summary>
    /// Given up: the server refused the log-in or the path, or <see cref="RtspPublisherOptions.AutoReconnect" /> is
    /// off. <see cref="RtspPublisher.LastError" /> tells the reason.
    /// </summary>
    Failed = 4
}
