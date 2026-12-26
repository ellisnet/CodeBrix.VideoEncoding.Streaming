using System;
using CodeBrix.VideoProcessing.Core.Encoding;

namespace CodeBrix.VideoEncoding.Streaming.Tests;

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

    /// <summary>A 20 ms sound packet whose bytes tell which one it is.</summary>
    public static byte[] Audio(int index) => new byte[] { Opus20Milliseconds, (byte)index, (byte)(index >> 8), 7 };

    public static TimeSpan Ms(double milliseconds) => TimeSpan.FromMilliseconds(milliseconds);
}
