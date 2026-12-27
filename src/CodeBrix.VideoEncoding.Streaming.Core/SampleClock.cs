using System;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>
/// Turns a sample position back into the time that sample was captured. Audio encoders count samples; a live stream
/// needs to know when they were heard, on the same clock as the video.
/// </summary>
/// <remarks>
/// Tell it about every captured block, in order, with <see cref="AddCaptured" />, and ask
/// <see cref="GetCaptureTime" /> for each packet the encoder produces. It remembers the most recent blocks only, far
/// more than any encoder holds back. Safe to use from several threads.
/// </remarks>
public sealed class SampleClock
{
    private const int Capacity = 1024;

    private readonly object sync = new object();
    private readonly long[] positions = new long[Capacity];
    private readonly long[] times = new long[Capacity];
    private readonly int sampleRate;

    private int count;
    private int next;
    private long samplesCaptured;

    /// <summary>Creates a clock for one captured sound track.</summary>
    /// <param name="sampleRate">The rate of the captured samples, in hertz, for example 48000.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sampleRate" /> is not positive.</exception>
    public SampleClock(int sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "The sample rate must be greater than zero.");
        this.sampleRate = sampleRate;
    }

    /// <summary>Records a block of captured samples. Call it for every block that is given to the encoder.</summary>
    /// <param name="firstSampleTime">When the block's first sample was captured, on the clock the video uses.</param>
    /// <param name="frameCount">The samples per channel in the block.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="frameCount" /> is negative.</exception>
    public void AddCaptured(TimeSpan firstSampleTime, int frameCount)
    {
        if (frameCount < 0) throw new ArgumentOutOfRangeException(nameof(frameCount), frameCount, "The frame count cannot be negative.");
        if (frameCount == 0) return;

        lock (sync)
        {
            positions[next] = samplesCaptured;
            times[next] = firstSampleTime.Ticks;
            next = (next + 1) % Capacity;
            if (count < Capacity) count++;
            samplesCaptured += frameCount;
        }
    }

    /// <summary>
    /// The capture time of the sample at a position, counted from the first sample ever given to
    /// <see cref="AddCaptured" />.
    /// </summary>
    /// <param name="position">The position, for example the first sample of an Opus packet.</param>
    /// <param name="positionRate">
    /// The rate the position counts in, which may differ from the capture rate: always 48000 for Opus packets.
    /// </param>
    /// <returns>The time, carried on at the sample rate where the position lies outside the recorded blocks.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="positionRate" /> is not positive.</exception>
    /// <exception cref="InvalidOperationException">No samples have been recorded yet.</exception>
    public TimeSpan GetCaptureTime(long position, int positionRate)
    {
        if (positionRate <= 0) throw new ArgumentOutOfRangeException(nameof(positionRate), positionRate, "The rate must be greater than zero.");

        // Positions are compared scaled by both rates, so nothing is lost to rounding when the rates differ.
        Int128 wanted = (Int128)position * sampleRate;
        lock (sync)
        {
            if (count == 0) throw new InvalidOperationException("No captured samples have been recorded with AddCaptured yet.");

            int index = 0;
            for (int back = 1; back <= count; back++)
            {
                index = (next - back + Capacity) % Capacity;
                if ((Int128)positions[index] * positionRate <= wanted) break;
            }

            Int128 offset = wanted - ((Int128)positions[index] * positionRate);
            Int128 ticks = offset * TimeSpan.TicksPerSecond / ((Int128)sampleRate * positionRate);
            return TimeSpan.FromTicks(times[index] + (long)ticks);
        }
    }
}
