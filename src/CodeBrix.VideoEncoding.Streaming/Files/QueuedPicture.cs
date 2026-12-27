using System;
using CodeBrix.VideoEncoding.Streaming.Pictures;
using CodeBrix.VideoPlayback.Frames;

namespace CodeBrix.VideoEncoding.Streaming.Files;

/// <summary>
/// A picture on its way to the encoder: as it was decoded, or already converted. It is converted late when nobody
/// was watching at the time it was decoded.
/// </summary>
internal sealed class QueuedPicture : IDisposable
{
    public QueuedPicture(VideoFrame decoded, long start)
    {
        Decoded = decoded;
        Start = start;
    }

    /// <summary>When it appears, in samples since the run began.</summary>
    public long Start { get; }

    /// <summary>The decoded picture, or null once it has been converted.</summary>
    public VideoFrame Decoded { get; private set; }

    /// <summary>The converted picture, or null.</summary>
    public StreamPicture Converted { get; private set; }

    public void SetConverted(StreamPicture picture)
    {
        Converted = picture;
        Decoded.Dispose();
        Decoded = null;
    }

    public void Dispose()
    {
        Decoded?.Dispose();
        Decoded = null;
    }
}
