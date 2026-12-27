using System;

namespace CodeBrix.VideoEncoding.Streaming;

/// <summary>Tells that the callback of an animated overlay threw an exception.</summary>
public sealed class OverlayDrawFailedEventArgs : EventArgs
{
    internal OverlayDrawFailedEventArgs(Exception error, TimeSpan streamTime)
    {
        Error = error;
        StreamTime = streamTime;
    }

    /// <summary>What the callback threw.</summary>
    public Exception Error { get; }

    /// <summary>The stream time the frame was to be drawn for.</summary>
    public TimeSpan StreamTime { get; }
}
