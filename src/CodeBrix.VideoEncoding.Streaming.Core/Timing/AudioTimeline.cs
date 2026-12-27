using System;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;

namespace CodeBrix.VideoEncoding.Streaming.Core.Timing;

/// <summary>
/// Gives each sound packet its time. A microphone's sample clock and the computer's clock never run at exactly the
/// same speed, and capture times jitter; so the time runs on from packet to packet by the exact length of the sound,
/// and is only steered, gently, toward the capture times. A real gap is followed at once.
/// </summary>
internal sealed class AudioTimeline
{
    // Smoothing hides the jitter of single capture times.
    private const double FilterTicks = 5.0 * TimeSpan.TicksPerSecond;

    // The part of the smoothed error corrected per second of sound. With the 5 s filter this settles without
    // swinging past the target.
    private const double Gain = 1.0 / 20;

    // At most 0.5 ms per second: far more than real clocks differ, far less than anyone hears.
    private const double MaxSlew = 0.0005;

    private const double GapTicks = 0.120 * TimeSpan.TicksPerSecond;
    private const int GapPackets = 3;

    private bool started;
    private bool dropping;
    private bool moved;
    private double nextTicks;
    private double smoothedError;
    private int packetsOff;
    private long nextPosition;

    /// <summary>
    /// Makes the next packet go to its capture time at once, however near or far that is: the application has moved the
    /// sound on purpose.
    /// </summary>
    public void Move() => moved = true;

    /// <summary>Places one packet.</summary>
    /// <param name="captureTime">The measured time of its first sample, from the start of the stream.</param>
    /// <param name="samples">Its length at 48 kHz.</param>
    /// <param name="time">The time to use.</param>
    /// <param name="position">The position to use, in 48 kHz samples, with gaps counted.</param>
    /// <param name="followsGap">True when sound is missing before the packet.</param>
    /// <returns>False when the packet must be dropped, because its time is already taken.</returns>
    public bool TryPlace(TimeSpan captureTime, int samples, out TimeSpan time, out long position, out bool followsGap)
    {
        double length = (double)samples * TimeSpan.TicksPerSecond / OpusPacketLength.Rate;
        time = default;
        position = 0;
        followsGap = false;

        if (!started)
        {
            started = true;
            nextTicks = captureTime.Ticks;
        }

        double error = captureTime.Ticks - nextTicks;
        packetsOff = Math.Abs(error) > GapTicks ? packetsOff + 1 : 0;
        if (moved)
        {
            moved = false;
            packetsOff = GapPackets;
        }

        if (dropping || (packetsOff >= GapPackets && error < 0))
        {
            // More sound than time: the surplus has to go, because time cannot run backwards.
            dropping = error < -length / 2;
            if (dropping) return false;
            packetsOff = 0;
            smoothedError = 0;
        }
        else if (packetsOff >= GapPackets)
        {
            nextPosition += (long)Math.Round(error * OpusPacketLength.Rate / TimeSpan.TicksPerSecond);
            nextTicks = captureTime.Ticks;
            followsGap = true;
            packetsOff = 0;
            smoothedError = 0;
        }
        else if (packetsOff == 0)
        {
            smoothedError += (error - smoothedError) * Math.Min(1, length / FilterTicks);
            double limit = MaxSlew * length;
            nextTicks += Math.Clamp(smoothedError * Gain * length / TimeSpan.TicksPerSecond, -limit, limit);
        }

        time = TimeSpan.FromTicks((long)nextTicks);
        position = nextPosition;
        nextTicks += length;
        nextPosition += samples;
        return true;
    }
}
