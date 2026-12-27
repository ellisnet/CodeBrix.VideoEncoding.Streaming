using System;
using System.IO;
using CodeBrix.VideoEncoding.Streaming.Sound;
using CodeBrix.VideoPlayback.Containers;
using CodeBrix.VideoPlayback.Frames;
using CodeBrix.VideoProcessing.Core.Media;

namespace CodeBrix.VideoEncoding.Streaming.Files;

/// <summary>One pass over a file: its pictures and its sound, decoded, each with its time in the file.</summary>
internal sealed class MediaFile : IDisposable
{
    private readonly PacketSource source;
    private readonly PictureTrack pictures;
    private readonly PictureTrack alpha;
    private readonly SoundTrack sound;
    private readonly long ticksPerPicture;

    private VideoFrame waitingAlpha;
    private TimeSpan lastTime;

    /// <summary>Opens a file for reading from its start.</summary>
    /// <param name="path">The file.</param>
    /// <param name="pool">Where the pictures get their memory.</param>
    /// <param name="soundRate">The sample rate wanted, or 0 to leave the sound out.</param>
    public MediaFile(string path, IVideoFrameBufferPool pool, int soundRate)
    {
        source = new PacketSource(path);
        try
        {
            MediaTrackInfo pictureTrack = null;
            MediaTrackInfo alphaTrack = null;
            MediaTrackInfo soundTrack = null;
            foreach (MediaTrackInfo track in source.Tracks)
            {
                if (track.IsAlphaPlane) alphaTrack ??= track;
                else if (track.Kind == MediaTrackKind.Video) pictureTrack ??= track;
                else if (track.Kind == MediaTrackKind.Audio && (soundTrack == null || (track.IsDefault && !soundTrack.IsDefault))) soundTrack = track;
            }

            if (pictureTrack == null) throw new InvalidDataException("The file has no video track.");
            pictures = new PictureTrack(source, pictureTrack, pool);
            if (alphaTrack != null) alpha = new PictureTrack(source, alphaTrack, pool);
            if (soundTrack != null && soundRate > 0) sound = new SoundTrack(source, soundTrack, soundRate);
            ticksPerPicture = pictureTrack.DefaultDuration.Ticks;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public bool HasSound => sound != null;

    /// <summary>
    /// Decodes the next picture, which belongs to the caller, with the times at which it appears and at which the
    /// one after it is expected. False at the end.
    /// </summary>
    public bool TryReadPicture(out VideoFrame frame, out TimeSpan start, out TimeSpan end)
    {
        start = default;
        end = default;
        if (!pictures.TryRead(out frame)) return false;

        try
        {
            if (alpha != null) AttachAlpha(frame);
        }
        catch
        {
            frame.Dispose();
            throw;
        }

        start = Snap(frame.Timestamp);
        long duration = ticksPerPicture > 0 ? ticksPerPicture : Math.Max(0, (start - lastTime).Ticks);
        end = start + TimeSpan.FromTicks(duration);
        lastTime = start;
        return true;
    }

    /// <summary>Appends more sound. False when that was the last.</summary>
    public bool ReadSound(StereoBuffer output) => sound.Read(output);

    /// <summary>Gives up all pictures before the next key frame.</summary>
    public void SkipToKeyFrame()
    {
        pictures.SkipToKeyFrame();
        alpha?.SkipToKeyFrame();
        waitingAlpha?.Dispose();
        waitingAlpha = null;
    }

    public void Dispose()
    {
        waitingAlpha?.Dispose();
        sound?.Dispose();
        alpha?.Dispose();
        pictures?.Dispose();
        source.Dispose();
    }

    /// <summary>Reads what a file is without decoding any of it.</summary>
    /// <exception cref="InvalidDataException">The file has no video track.</exception>
    public static FileProperties Probe(string path)
    {
        using PacketSource source = new PacketSource(path);
        MediaTrackInfo video = null;
        bool hasSound = false;
        foreach (MediaTrackInfo track in source.Tracks)
        {
            if (track.Kind == MediaTrackKind.Video && !track.IsAlphaPlane) video ??= track;
            hasSound |= track.Kind == MediaTrackKind.Audio;
        }

        if (video == null) throw new InvalidDataException("The file has no video track.");

        TimeSpan period = video.DefaultDuration;
        if (period <= TimeSpan.Zero)
        {
            const int Sample = 60;
            source.Select(video);
            TimeSpan last = TimeSpan.Zero;
            int count = 0;
            while (count <= Sample && source.TryRead(video, out MediaPacket packet))
            {
                last = packet.Timestamp;
                count++;
            }

            if (count > 1) period = last / (count - 1);
        }

        return new FileProperties(
            video.DisplayWidth > 0 ? video.DisplayWidth : video.Width,
            video.DisplayHeight > 0 ? video.DisplayHeight : video.Height,
            RateOf(period),
            hasSound);
    }

    /// <summary>The frame rate for a time per picture; the usual rates are recognized in spite of rounding.</summary>
    internal static FrameRate RateOf(TimeSpan period)
    {
        if (period <= TimeSpan.Zero) return new FrameRate(30, 1);

        double rate = (double)TimeSpan.TicksPerSecond / period.Ticks;
        double whole = Math.Round(rate);
        if (whole >= 1 && Math.Abs(rate - whole) < 0.0004 * whole) return new FrameRate((int)whole, 1);
        double broadcast = Math.Round(rate * 1.001);
        if (broadcast >= 1 && Math.Abs((rate * 1.001) - broadcast) < 0.0004 * broadcast) return new FrameRate((int)broadcast * 1000, 1001);
        return new FrameRate((int)Math.Round(rate * 1000), 1000);
    }

    // Some containers round every time to a millisecond. With a known rate the exact time can be had back, which
    // keeps pictures from flickering between two places of the stream.
    private TimeSpan Snap(TimeSpan time)
    {
        if (ticksPerPicture <= 0) return time;
        long exact = (long)Math.Round((double)time.Ticks / ticksPerPicture) * ticksPerPicture;
        return Math.Abs(exact - time.Ticks) <= TimeSpan.TicksPerMillisecond ? TimeSpan.FromTicks(exact) : time;
    }

    private void AttachAlpha(VideoFrame frame)
    {
        // Both tracks have a picture for every time, but one of them may lack some after a damaged part.
        while (waitingAlpha != null || alpha.TryRead(out waitingAlpha))
        {
            if (waitingAlpha.Timestamp > frame.Timestamp) break;
            VideoFrame candidate = waitingAlpha;
            waitingAlpha = null;
            if (candidate.Timestamp == frame.Timestamp)
            {
                // The picture owns it from here on.
                frame.AttachAlpha(candidate, alpha.Track.IsAlphaPremultiplied);
                return;
            }

            candidate.Dispose();
        }
    }
}
