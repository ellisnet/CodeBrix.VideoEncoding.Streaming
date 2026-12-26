using System;
using CodeBrix.VideoEncoding.Streaming.Packets;
using CodeBrix.VideoProcessing.Core.Encoding;

namespace CodeBrix.VideoEncoding.Streaming.Rtp;

/// <summary>Knows which streams can travel as RTP.</summary>
internal static class RtpSupport
{
    /// <exception cref="NotSupportedException">Common RTSP programs would not understand the stream.</exception>
    public static void Check(LiveStreamOptions options)
    {
        if (!options.IsVp8)
            throw new NotSupportedException($"RTSP can carry '{VideoCodecIds.Vp8}' video only; common players cannot read VP9 over RTSP. Use HttpLiveServer for this stream.");
        if (options.HasAudio && OpusHeaderInfo.TryRead(options.OpusHeader.Span, out OpusHeaderInfo opus) && opus.MappingFamily != 0)
            throw new NotSupportedException("RTSP can carry mono and stereo Opus sound only (channel mapping family 0).");
    }
}
