using System;
using System.Diagnostics;
using CodeBrix.Audio.Opus;
using CodeBrix.VideoEncoding.Streaming.Core;
using CodeBrix.VideoEncoding.Streaming.Pictures;
using CodeBrix.VideoProcessing.Core.Encoding;
using CodeBrix.VideoProcessing.Core.Frames;
using CodeBrix.VideoProcessing.Core.Media;

namespace CodeBrix.VideoEncoding.Streaming.Files;

/// <summary>
/// Encodes pictures and sound and writes them into the live stream. Stream time is divided into slots, one for each
/// picture of the stream; a slot's picture and the sound that belongs to it get the same time.
/// </summary>
internal sealed class StreamOutput : IDisposable
{
    public const int SampleRate = 48000;

    private const int RememberedPictures = 256;

    private readonly IVideoEncoder encoder;
    private readonly OpusPacketEncoder soundEncoder;
    private readonly OverlayCompositor overlay;
    private readonly LiveStream stream;
    private readonly FrameRate rate;
    private readonly Stopwatch clock = new Stopwatch();
    private readonly TimeSpan[] captureTimes = new TimeSpan[RememberedPictures];

    private long submitted;
    private long samplesEncoded;
    private long nextSlot;
    private TimeSpan soundStart;

    public StreamOutput(LiveStream stream, IVideoEncoder encoder, OpusPacketEncoder soundEncoder, OverlayCompositor overlay, FrameRate rate)
    {
        this.stream = stream;
        this.encoder = encoder;
        this.soundEncoder = soundEncoder;
        this.overlay = overlay;
        this.rate = rate;
    }

    /// <summary>The time since the first start. It never stands still, so the stream's times never go back.</summary>
    public TimeSpan Now => clock.Elapsed;

    /// <summary>Begins or goes on, and gives the first slot that lies in the future.</summary>
    public long Begin()
    {
        if (!clock.IsRunning) clock.Start();
        else nextSlot = Math.Max(nextSlot, rate.FrameIndexAt(Now) + 1);
        ContinueSoundAt(nextSlot);
        return nextSlot;
    }

    public TimeSpan TimeOf(long slot) => rate.TimestampOf(slot);

    public long SlotAt(TimeSpan time) => rate.FrameIndexAt(time);

    /// <summary>How many samples belong to a slot. That differs by one now and then, so that the sum is exact.</summary>
    public int SamplesOf(long slot) => (int)(SamplesBefore(slot + 1) - SamplesBefore(slot));

    /// <summary>Gives the sound that is written next the time of a slot, after slots have been left out.</summary>
    public void ContinueSoundAt(long slot) => soundStart = TimeOf(slot) - SoundTime(samplesEncoded);

    public void WriteSound(ReadOnlySpan<float> stereo)
    {
        if (soundEncoder == null) return;
        soundEncoder.Encode(stereo);
        samplesEncoded += stereo.Length / 2;
        WriteSoundPackets();
    }

    public void WritePicture(long slot, StreamPicture picture)
    {
        TimeSpan time = TimeOf(slot);
        VideoFrameData frame = picture.ToFrame(time, submitted);
        if (overlay != null) frame = overlay.Compose(frame, time);

        captureTimes[submitted % RememberedPictures] = time;
        submitted++;
        encoder.Encode(frame, stream.TakeKeyFrameRequest());
        WritePackets();
    }

    /// <summary>Remembers where a later <see cref="Begin" /> may go on.</summary>
    public void End(long slot) => nextSlot = slot;

    /// <summary>Writes what the encoders still hold. Nothing may follow.</summary>
    public void Finish()
    {
        if (submitted > 0)
        {
            encoder.Flush();
            WritePackets();
        }

        if (soundEncoder == null) return;
        soundEncoder.Finish();
        WriteSoundPackets();
    }

    public void Dispose()
    {
        encoder.Dispose();
        soundEncoder?.Dispose();
    }

    private void WritePackets()
    {
        while (encoder.TryReadPacket(out EncodedVideoPacket packet))
        {
            // An encoder may hold pictures back, or leave some out, so its packets say which picture they are.
            bool isKnown = packet.FrameIndex < submitted && packet.FrameIndex >= Math.Max(0, submitted - RememberedPictures);
            stream.WriteVideo(packet, captureTimes[(isKnown ? packet.FrameIndex : submitted - 1) % RememberedPictures]);
        }
    }

    private void WriteSoundPackets()
    {
        while (soundEncoder.TryReadPacket(out OpusPacket packet))
        {
            stream.WriteAudio(packet.Data, soundStart + SoundTime(packet.FirstSample));
        }
    }

    private long SamplesBefore(long slot) => (long)((Int128)slot * SampleRate * rate.Denominator / rate.Numerator);

    private static TimeSpan SoundTime(long samples) => TimeSpan.FromTicks((long)((Int128)samples * TimeSpan.TicksPerSecond / SampleRate));
}
