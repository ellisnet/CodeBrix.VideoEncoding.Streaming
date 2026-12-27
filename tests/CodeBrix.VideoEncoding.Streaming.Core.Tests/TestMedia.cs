using System;
using CodeBrix.VideoProcessing.Core.Encoding;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

/// <summary>Packets with recognizable content, and streams to write them to. Nothing here can be decoded.</summary>
internal static class TestMedia
{
    /// <summary>A 20 ms packet: CELT, fullband, one frame.</summary>
    public const byte Opus20Milliseconds = 31 << 3;

    public static byte[] OpusHead(int channels = 1, int preSkip = 312)
    {
        byte[] head = new byte[19];
        "OpusHead"u8.CopyTo(head);
        head[8] = 1;
        head[9] = (byte)channels;
        head[10] = (byte)preSkip;
        head[11] = (byte)(preSkip >> 8);
        head[13] = 0xBB;
        head[12] = 0x80;
        return head;
    }

    public static LiveStreamOptions Options(bool sound = true) => new LiveStreamOptions
    {
        Width = 320,
        Height = 180,
        OpusHeader = sound ? OpusHead() : default
    };

    public static LiveStream Stream(bool sound = true) => new LiveStream(Options(sound));

    /// <summary>A video packet whose bytes tell which one it is.</summary>
    public static EncodedVideoPacket Video(int index, bool isKeyFrame, int length = 300)
    {
        byte[] data = new byte[length];
        for (int i = 0; i < length; i++) data[i] = (byte)(index + i);
        data[0] = (byte)(isKeyFrame ? 0 : 1);
        return new EncodedVideoPacket(data, TimeSpan.Zero, index, isKeyFrame);
    }

    /// <summary>Like <see cref="Video" />, but a key frame tells its size the way VP8 does.</summary>
    public static EncodedVideoPacket Vp8(int index, bool isKeyFrame, int length = 300, int width = 320, int height = 180)
    {
        EncodedVideoPacket packet = Video(index, isKeyFrame, length);
        if (!isKeyFrame) return packet;
        byte[] data = packet.Data.ToArray();
        new byte[] { 0x9D, 0x01, 0x2A, (byte)width, (byte)(width >> 8), (byte)height, (byte)(height >> 8) }.CopyTo(data, 3);
        return new EncodedVideoPacket(data, TimeSpan.Zero, index, true);
    }

    /// <summary>A 20 ms sound packet whose bytes tell which one it is.</summary>
    public static byte[] Audio(int index) => new byte[] { Opus20Milliseconds, (byte)index, (byte)(index >> 8), 7 };

    public static TimeSpan Ms(double milliseconds) => TimeSpan.FromMilliseconds(milliseconds);
}
