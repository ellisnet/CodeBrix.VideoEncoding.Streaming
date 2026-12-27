using System;

namespace CodeBrix.VideoEncoding.Streaming.Core.Packets;

/// <summary>One encoded packet with its place on the stream's timeline. Immutable and shared by all viewers.</summary>
internal sealed class MediaPacket : IStreamItem
{
    private MediaPacket(bool isVideo, bool isKeyFrame, ReadOnlyMemory<byte> data, TimeSpan time)
    {
        IsVideo = isVideo;
        IsVideoKeyFrame = isVideo && isKeyFrame;
        Data = data;
        Time = time;
    }

    public bool IsVideo { get; }

    public bool IsVideoKeyFrame { get; }

    public ReadOnlyMemory<byte> Data { get; }

    public TimeSpan Time { get; }

    /// <summary>Video only: a running number, so a receiver can tell a missing picture from a missing packet.</summary>
    public int PictureNumber { get; private init; }

    /// <summary>Sound only: the exact position of the first sample, at 48 kHz, gaps counted.</summary>
    public long SamplePosition { get; private init; }

    /// <summary>Sound only: true when sound is missing before this packet.</summary>
    public bool FollowsGap { get; private init; }

    public static MediaPacket Video(ReadOnlyMemory<byte> data, TimeSpan time, bool isKeyFrame, int pictureNumber) =>
        new MediaPacket(true, isKeyFrame, data, time) { PictureNumber = pictureNumber };

    public static MediaPacket Audio(ReadOnlyMemory<byte> data, TimeSpan time, long samplePosition, bool followsGap) =>
        new MediaPacket(false, false, data, time) { SamplePosition = samplePosition, FollowsGap = followsGap };
}
