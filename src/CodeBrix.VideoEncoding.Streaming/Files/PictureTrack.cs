using System;
using CodeBrix.VideoPlayback.Codecs;
using CodeBrix.VideoPlayback.Containers;
using CodeBrix.VideoPlayback.Dav1d;
using CodeBrix.VideoPlayback.Decoding;
using CodeBrix.VideoPlayback.Frames;

namespace CodeBrix.VideoEncoding.Streaming.Files;

/// <summary>Decodes one video track, picture by picture.</summary>
internal sealed class PictureTrack : IDisposable
{
    private readonly PacketSource source;
    private readonly IVideoDecoder decoder;

    private MediaPacket pending;
    private bool hasPending;
    private bool isDrained;
    private bool isSkipping;

    public PictureTrack(PacketSource source, MediaTrackInfo track, IVideoFrameBufferPool pool)
    {
        this.source = source;
        Track = track;
        source.Select(track);

        // The decoder is asked for by name, so that the application need not register it anywhere.
        VideoDecoderOptions options = new VideoDecoderOptions { BufferPool = pool };
        decoder = string.Equals(track.CodecId, VideoCodecIds.Av1, StringComparison.OrdinalIgnoreCase)
            ? CodeBrixVideoPlaybackDav1d.Factory.CreateDecoder(track.CodecId, track.CodecPrivate, options)
            : VideoDecoders.TryCreateDecoder(track.CodecId, track.CodecPrivate, options);
        if (decoder == null) throw new NotSupportedException($"There is no decoder for the video codec '{track.CodecId}'.");
    }

    public MediaTrackInfo Track { get; }

    /// <summary>
    /// Gives up all pictures before the next key frame. Decoding goes on there, which is the only way to catch up
    /// when decoding itself is too slow.
    /// </summary>
    public void SkipToKeyFrame()
    {
        if (isDrained) return;
        decoder.Flush();
        hasPending = false;
        isSkipping = true;
    }

    /// <summary>Decodes the next picture, which belongs to the caller. False at the end.</summary>
    public bool TryRead(out VideoFrame frame)
    {
        while (true)
        {
            if (decoder.TryReceiveFrame(out frame)) return true;
            if (isDrained) return false;

            if (!hasPending && !(hasPending = ReadPacket()))
            {
                decoder.Drain();
                isDrained = true;
                continue;
            }

            // False means that a finished picture has to be taken first.
            VideoPacket packet = new VideoPacket(pending.Data, pending.Timestamp, pending.IsKeyFrame);
            if (decoder.SendPacket(packet)) hasPending = false;
        }
    }

    public void Dispose() => decoder.Dispose();

    private bool ReadPacket()
    {
        while (source.TryRead(Track, out pending))
        {
            if (isSkipping && !pending.IsKeyFrame) continue;
            isSkipping = false;
            return true;
        }

        return false;
    }
}
