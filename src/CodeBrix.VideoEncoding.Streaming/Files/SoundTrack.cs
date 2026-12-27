using System;
using CodeBrix.Audio.Codecs;
using CodeBrix.Audio.Engine.Interfaces;
using CodeBrix.Audio.Opus.Codecs;
using CodeBrix.VideoEncoding.Streaming.Sound;
using CodeBrix.VideoPlayback.Containers;

namespace CodeBrix.VideoEncoding.Streaming.Files;

/// <summary>Decodes one audio track to stereo with the stream's sample rate, exactly as long as the file says.</summary>
internal sealed class SoundTrack : IDisposable
{
    // Timestamps are rounded and a codec's first packet may give no sound yet. Only a larger distance is a real gap.
    private static readonly TimeSpan SmallestGap = TimeSpan.FromMilliseconds(250);

    // The decoders are made here directly. The shared registry would open the computer's sound output.
    private static readonly IPacketCodecFactory[] Codecs =
    {
        new OpusPacketCodecFactory(), new VorbisPacketCodecFactory(), new FlacPacketCodecFactory(),
    };

    private readonly PacketSource source;
    private readonly MediaTrackInfo track;
    private readonly IPacketSoundDecoder decoder;
    private readonly StereoMix mix;
    private readonly StereoResampler resampler;
    private readonly StereoBuffer decodedStereo = new StereoBuffer();
    private readonly float[] decoded;
    private readonly int sampleRate;
    private readonly int heldBack;

    private long position;
    private int samplesToSkip;
    private TimeSpan discardPadding;
    private TimeSpan end;

    public SoundTrack(PacketSource source, MediaTrackInfo track, int targetRate)
    {
        this.source = source;
        this.track = track;
        source.Select(track);
        decoder = CreateDecoder(track);
        try
        {
            sampleRate = decoder.SampleRate > 0 ? decoder.SampleRate : track.SampleRate;
            if (sampleRate is < 1000 or > 768000) throw new NotSupportedException($"Sound with {sampleRate} samples per second cannot be streamed.");

            bool isFlac = string.Equals(track.CodecId, "flac", StringComparison.OrdinalIgnoreCase);
            mix = new StereoMix(decoder.Channels > 0 ? decoder.Channels : track.Channels, isFlac);
            if (sampleRate != targetRate) resampler = new StereoResampler(sampleRate, targetRate);
            decoded = new float[Math.Max(decoder.MaxSamplesPerPacket, mix.Channels)];
            samplesToSkip = Math.Max(0, decoder.PreSkipSamples);

            // Only the end of the file tells how many of the last samples are not meant to be heard.
            heldBack = Math.Max(decoded.Length / mix.Channels, track.TrailingTrimSamples);
        }
        catch
        {
            decoder.Dispose();
            throw;
        }
    }

    /// <summary>Decodes a packet and appends the sound. False when the end has been reached and appended.</summary>
    public bool Read(StereoBuffer output)
    {
        if (!source.TryRead(track, out MediaPacket packet))
        {
            Pass(decodedStereo.Count - SamplesToTrim(), output);
            resampler?.Finish(output);
            return false;
        }

        FillGap(packet.Timestamp);
        int samples = decoder.DecodePacket(packet.Data.Span, decoded) / mix.Channels;
        discardPadding = packet.DiscardPadding;
        end = packet.Duration > TimeSpan.Zero ? packet.Timestamp + packet.Duration : TimeSpan.Zero;

        int skipped = Math.Min(samplesToSkip, samples);
        samplesToSkip -= skipped;
        samples -= skipped;
        if (samples > 0)
        {
            mix.Mix(decoded.AsSpan(skipped * mix.Channels, samples * mix.Channels), decodedStereo.Extend(samples));
            position += samples;
        }

        Pass(decodedStereo.Count - heldBack, output);
        return true;
    }

    public void Dispose() => decoder.Dispose();

    // A codec fills up its last packet. How much of it is not meant to be heard is written down in one of three
    // places, depending on the container and the codec: at the track, at the last packet, or in that one's duration.
    private int SamplesToTrim()
    {
        int trim = Math.Max(track.TrailingTrimSamples, (int)Math.Round(discardPadding.TotalSeconds * sampleRate));
        long excess = end > TimeSpan.Zero ? position - (long)Math.Round(end.TotalSeconds * sampleRate) : 0;
        return excess <= heldBack ? (int)Math.Max(trim, excess) : trim;
    }

    private void FillGap(TimeSpan timestamp)
    {
        TimeSpan gap = timestamp - TimeSpan.FromSeconds((double)position / sampleRate);
        if (gap < SmallestGap) return;

        long missing = (long)(gap.TotalSeconds * sampleRate);
        position += missing;
        while (missing > 0)
        {
            int part = (int)Math.Min(missing, sampleRate);
            decodedStereo.Extend(part).Clear();
            missing -= part;
        }
    }

    private void Pass(int count, StereoBuffer output)
    {
        if (count <= 0) return;
        ReadOnlySpan<float> samples = decodedStereo.Content[..(count * 2)];
        if (resampler == null) output.Write(samples);
        else resampler.Process(samples, output);
        decodedStereo.Remove(count);
    }

    private static IPacketSoundDecoder CreateDecoder(MediaTrackInfo track)
    {
        foreach (IPacketCodecFactory codec in Codecs)
        {
            IPacketSoundDecoder decoder = codec.CreateDecoder(track.CodecId, track.CodecPrivate, null);
            if (decoder != null) return decoder;
        }

        throw new NotSupportedException($"There is no decoder for the audio codec '{track.CodecId}'.");
    }
}
