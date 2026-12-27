using System;
using System.Collections.Generic;
using System.Linq;
using CodeBrix.VideoEncoding.Vpx;
using CodeBrix.VideoProcessing.Core.Encoding;
using CodeBrix.VideoProcessing.Core.Frames;

namespace CodeBrix.VideoEncoding.Streaming.Tests;

/// <summary>A real VP8 encoder that also remembers what every picture looked like.</summary>
internal sealed class RecordingEncoder : IVideoEncoder
{
    private readonly object sync = new object();
    private readonly List<RecordedPicture> pictures = new List<RecordedPicture>();
    private readonly Vp8Encoder encoder;

    public RecordingEncoder(VideoEncoderRequest request)
    {
        encoder = new Vp8Encoder(request, new Vp8EncoderOptions { Deadline = VpxDeadline.Realtime, RateMode = VpxRateMode.ConstantBitrate, TargetBitrateKbps = 300 });
    }

    /// <summary>Called before every picture, to make the encoder slow or to let it fail.</summary>
    public Action<int> BeforeEncode { get; set; }

    public bool IsDisposed { get; private set; }

    public RecordedPicture[] Pictures
    {
        get
        {
            lock (sync) return pictures.ToArray();
        }
    }

    public VideoEncoderRequest Request => encoder.Request;

    public ReadOnlyMemory<byte> CodecConfigurationRecord => encoder.CodecConfigurationRecord;

    public long FramesSubmitted => encoder.FramesSubmitted;

    public long PacketsProduced => encoder.PacketsProduced;

    /// <summary>The times at which the picture turned white.</summary>
    public TimeSpan[] Flashes()
    {
        RecordedPicture[] all = Pictures;
        return all.Where((picture, i) => picture.Y > 200 && (i == 0 || all[i - 1].Y <= 200)).Select(picture => picture.Time).ToArray();
    }

    public void Encode(in VideoFrameData frame, bool forceKeyFrame)
    {
        BeforeEncode?.Invoke(pictures.Count);
        int column = frame.Width / 4;
        int row = frame.Height / 2;
        int chromaAt = ((row / 2) * frame.U.Stride) + (column / 2);
        RecordedPicture picture = new RecordedPicture(
            frame.Timestamp, frame.Y.Data.Span[(row * frame.Y.Stride) + column], frame.U.Data.Span[chromaAt], frame.V.Data.Span[chromaAt],
            frame.Y.Data.Span[(row * frame.Y.Stride) + (frame.Width * 3 / 4)]);
        lock (sync) pictures.Add(picture);
        encoder.Encode(frame, forceKeyFrame);
    }

    public void Flush() => encoder.Flush();

    public bool TryReadPacket(out EncodedVideoPacket packet) => encoder.TryReadPacket(out packet);

    public void Dispose()
    {
        IsDisposed = true;
        encoder.Dispose();
    }

    /// <summary>A picture's time, its colour in the middle of the left half, and its luma in the middle of the right one.</summary>
    public readonly record struct RecordedPicture(TimeSpan Time, byte Y, byte U, byte V, byte RightY);
}
