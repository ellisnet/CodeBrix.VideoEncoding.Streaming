using System;
using System.Collections.Generic;
using System.Linq;
using CodeBrix.Audio.Engine.Interfaces;
using CodeBrix.Audio.Opus.Codecs;

namespace CodeBrix.VideoEncoding.Streaming.Tests;

/// <summary>A live WebM stream, taken apart: just as much of the format as the streams of this library use.</summary>
internal sealed class ReceivedStream
{
    private const uint Segment = 0x18538067;
    private const uint Cluster = 0x1F43B675;
    private const uint Tracks = 0x1654AE6B;
    private const uint TrackEntry = 0xAE;
    private const uint TrackNumber = 0xD7;
    private const uint TrackType = 0x83;
    private const uint CodecPrivate = 0x63A2;
    private const uint Timestamp = 0xE7;
    private const uint SimpleBlock = 0xA3;
    private const uint BlockGroup = 0xA0;
    private const uint Block = 0xA1;

    private readonly byte[] data;
    private readonly List<Packet> packets = new List<Packet>();
    private readonly Dictionary<int, bool> isSoundTrack = new Dictionary<int, bool>();
    private byte[] opusHeader;
    private int trackNumber;
    private bool isSound;
    private long clusterTime;

    public ReceivedStream(byte[] data)
    {
        this.data = data;
        Read(0, data.Length);
    }

    public bool HasSound => isSoundTrack.ContainsValue(true);

    public Packet[] Video => packets.Where(p => !isSoundTrack[p.Track]).ToArray();

    public Packet[] Sound => packets.Where(p => isSoundTrack[p.Track]).ToArray();

    /// <summary>The times at which the tone begins, and the time at which the sound ends.</summary>
    public (TimeSpan[] Starts, TimeSpan End) FindTones()
    {
        using IPacketSoundDecoder decoder = new OpusPacketCodecFactory().CreateDecoder("opus", opusHeader, null);
        float[] samples = new float[decoder.MaxSamplesPerPacket];
        List<TimeSpan> starts = new List<TimeSpan>();
        TimeSpan lastLoud = TimeSpan.FromSeconds(-10);
        TimeSpan end = default;
        foreach (Packet packet in Sound)
        {
            int count = decoder.DecodePacket(packet.Data, samples) / decoder.Channels;
            end = packet.Time + TimeSpan.FromSeconds(count / 48000.0);
            for (int i = 0; i < count; i++)
            {
                if (Math.Abs(samples[i * decoder.Channels]) < 0.15f) continue;

                // The decoded sound is late by the pre-skip, which a player takes off.
                TimeSpan time = packet.Time + TimeSpan.FromSeconds((i - decoder.PreSkipSamples) / 48000.0);
                if (time - lastLoud > TimeSpan.FromMilliseconds(50)) starts.Add(time);
                lastLoud = time;
            }
        }

        return (starts.ToArray(), end);
    }

    private void Read(int at, int end)
    {
        while (at < end)
        {
            uint id = ReadId(ref at);
            long size = ReadSize(ref at);
            int next = size < 0 ? end : (int)Math.Min(end, at + size);
            switch (id)
            {
                case Segment or Cluster or Tracks or BlockGroup:
                    // Without a size, the content is followed by the next cluster, which can be read just as well as
                    // if it lay inside.
                    Read(at, next);
                    break;
                case TrackEntry:
                    Read(at, next);
                    isSoundTrack[trackNumber] = isSound;
                    break;
                case TrackNumber:
                    trackNumber = (int)ReadNumber(at, next);
                    break;
                case TrackType:
                    isSound = ReadNumber(at, next) == 2;
                    break;
                case CodecPrivate:
                    opusHeader = data[at..next];
                    break;
                case Timestamp:
                    clusterTime = ReadNumber(at, next);
                    break;
                case SimpleBlock or Block:
                    int track = (int)ReadSize(ref at);
                    short offset = (short)((data[at] << 8) | data[at + 1]);
                    packets.Add(new Packet(track, TimeSpan.FromMilliseconds(clusterTime + offset), data[(at + 3)..next]));
                    break;
            }

            at = next;
        }
    }

    private uint ReadId(ref int at)
    {
        int length = LengthOf(data[at]);
        return (uint)ReadNumber(at, at += length);
    }

    // -1 when the size is not known.
    private long ReadSize(ref int at)
    {
        int length = LengthOf(data[at]);
        long mask = (1L << (7 * length)) - 1;
        long value = ReadNumber(at, at + length) & mask;
        at += length;
        return value == mask ? -1 : value;
    }

    private long ReadNumber(int at, int end)
    {
        long value = 0;
        for (; at < end; at++) value = (value << 8) | data[at];
        return value;
    }

    private static int LengthOf(byte first)
    {
        int length = 1;
        while ((first & (0x80 >> (length - 1))) == 0) length++;
        return length;
    }

    public readonly record struct Packet(int Track, TimeSpan Time, byte[] Data);
}
