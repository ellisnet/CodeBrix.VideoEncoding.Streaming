namespace CodeBrix.VideoEncoding.Streaming;

/// <summary>What a <see cref="VideoFileStreamer" /> is doing.</summary>
public enum VideoFileStreamerState
{
    /// <summary>Not started yet, or stopped. The stream is open and viewers stay connected, but nothing is sent.</summary>
    Stopped,

    /// <summary>The files are being streamed.</summary>
    Playing,

    /// <summary>The picture stands still in silence, and goes on from the same place later. Overlays stay alive.</summary>
    Paused,

    /// <summary>The last file has ended, and with it the stream.</summary>
    Ended,

    /// <summary>The stream has ended because of <see cref="VideoFileStreamer.Error" />.</summary>
    Failed,
}
