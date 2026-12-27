using System;
using System.Collections.Generic;
using System.Threading;
using CodeBrix.VideoEncoding.Streaming.Pictures;
using CodeBrix.VideoEncoding.Streaming.Sound;

namespace CodeBrix.VideoEncoding.Streaming.Files;

/// <summary>
/// What has been decoded and not yet streamed. One thread fills it, another empties it at the speed of the clock.
/// </summary>
/// <remarks>
/// The sound is the measure of time. All times are samples since the run began, across all files, so nothing can
/// drift however often a file is repeated. Where a file has no sound, there is silence of the same length.
/// </remarks>
internal sealed class MediaQueue
{
    private const int MostPictures = 16;
    private const double PictureLeadSeconds = 0.4;
    private const double SoundLeadSeconds = 1;

    private readonly object sync = new object();
    private readonly Queue<QueuedPicture> pictures = new Queue<QueuedPicture>();
    private readonly Stack<StreamPicture> spares = new Stack<StreamPicture>();
    private readonly StereoBuffer sound = new StereoBuffer();
    private readonly int width;
    private readonly int height;
    private readonly int sampleRate;
    private readonly long tolerance;

    private long soundEnd;
    private long position;
    private long picturesEnd;
    private bool isOnlySilence;
    private bool isFinished;
    private bool isStopped;

    public MediaQueue(int width, int height, int sampleRate)
    {
        this.width = width;
        this.height = height;
        this.sampleRate = sampleRate;

        // Two milliseconds: times in files are rounded to one.
        tolerance = sampleRate / 500;
    }

    /// <summary>What the filling thread should do next.</summary>
    public enum Need
    {
        /// <summary>Stop.</summary>
        Nothing,

        /// <summary>Decode a picture.</summary>
        Picture,

        /// <summary>Decode sound.</summary>
        Sound,
    }

    /// <summary>Where the sound that has been added ends.</summary>
    public long SoundEnd
    {
        get
        {
            lock (sync) return soundEnd;
        }
    }

    /// <summary>How far the stream has got.</summary>
    public long Position
    {
        get
        {
            lock (sync) return position;
        }
    }

    /// <summary>Waits until there is room for more.</summary>
    /// <param name="hasPictures">Whether the file still has pictures.</param>
    /// <param name="hasSound">Whether the file still has sound.</param>
    /// <param name="wantsFirstPicture">Whether the file's first picture is still missing.</param>
    public Need WaitForNeed(bool hasPictures, bool hasSound, bool wantsFirstPicture)
    {
        lock (sync)
        {
            while (!isStopped)
            {
                // The new file's sound must not be heard while the old file's last picture is still shown.
                if (wantsFirstPicture && hasPictures && pictures.Count < MostPictures) return Need.Picture;

                long soundLead = soundEnd - position;
                bool roomForSound = hasSound && soundLead < SoundLeadSeconds * sampleRate;
                bool roomForPicture = hasPictures && pictures.Count < MostPictures
                    && (pictures.Count < 3 || picturesEnd - position < PictureLeadSeconds * sampleRate);

                // Sound that comes late is heard at once, a late picture hardly seen.
                if (roomForSound && (soundLead < sampleRate / 4 || !roomForPicture || soundEnd <= picturesEnd)) return Need.Sound;
                if (roomForPicture) return Need.Picture;
                Monitor.Wait(sync);
            }

            return Need.Nothing;
        }
    }

    /// <summary>Gives memory for a picture; it comes back by itself after the picture has been streamed.</summary>
    public StreamPicture RentPicture()
    {
        lock (sync)
        {
            if (spares.Count > 0) return spares.Pop();
        }

        return new StreamPicture(width, height);
    }

    public void AddPicture(QueuedPicture picture, long end)
    {
        lock (sync)
        {
            pictures.Enqueue(picture);
            picturesEnd = end;
            Monitor.PulseAll(sync);
        }
    }

    public void AddSound(ReadOnlySpan<float> stereo)
    {
        lock (sync)
        {
            sound.Write(stereo);
            soundEnd += stereo.Length / 2;
            Monitor.PulseAll(sync);
        }
    }

    /// <summary>Adds silence up to a time, if the sound does not reach it.</summary>
    /// <param name="end">The time.</param>
    /// <param name="goesOn">
    /// True when only pictures follow. Time then does not wait for them: if decoding is too slow, silence is made up
    /// on the spot and the pictures that come too late are left out.
    /// </param>
    public void AddSilenceUntil(long end, bool goesOn)
    {
        lock (sync)
        {
            isOnlySilence = goesOn;
            while (soundEnd < end)
            {
                int part = (int)Math.Min(end - soundEnd, sampleRate);
                sound.Extend(part).Clear();
                soundEnd += part;
            }

            Monitor.PulseAll(sync);
        }
    }

    /// <summary>Says that nothing more comes.</summary>
    public void Finish()
    {
        lock (sync)
        {
            isFinished = true;
            Monitor.PulseAll(sync);
        }
    }

    /// <summary>Makes both threads stop waiting.</summary>
    public void Stop()
    {
        lock (sync)
        {
            isStopped = true;
            Monitor.PulseAll(sync);
        }
    }

    /// <summary>Waits until enough has been decoded to begin without a stop soon after.</summary>
    public void WaitForStart()
    {
        lock (sync)
        {
            while (!isFinished && !isStopped && soundEnd - position < sampleRate / 4) Monitor.Wait(sync);
        }
    }

    /// <summary>
    /// Takes the sound of the next moment and the picture that is shown at its beginning. When not enough has been
    /// decoded yet, nothing is taken: the stream then stands still, and goes on at the same place later.
    /// </summary>
    /// <param name="stereo">Filled with sound, or with silence when nothing is taken.</param>
    /// <param name="current">
    /// The picture shown so far; replaced when another one begins. The one that was replaced is disposed of.
    /// </param>
    public QueueResult Take(Span<float> stereo, ref QueuedPicture current)
    {
        int count = stereo.Length / 2;
        lock (sync)
        {
            stereo.Clear();
            if (sound.Count < count && !isFinished)
            {
                if (!isOnlySilence) return QueueResult.NotReady;
                int missing = count - sound.Count;
                sound.Extend(missing).Clear();
                soundEnd += missing;
            }

            if (sound.Count == 0) return QueueResult.End;

            while (pictures.TryPeek(out QueuedPicture next) && next.Start <= position + tolerance)
            {
                pictures.Dequeue();
                Recycle(current);
                current = next;
            }

            int taken = Math.Min(count, sound.Count);
            sound.Content[..(taken * 2)].CopyTo(stereo);
            sound.Remove(taken);
            position += taken;
            Monitor.PulseAll(sync);
            return QueueResult.Taken;
        }
    }

    /// <summary>Releases the pictures. Only when both threads have ended.</summary>
    public void Clear()
    {
        lock (sync)
        {
            while (pictures.TryDequeue(out QueuedPicture picture)) picture.Dispose();
        }
    }

    private void Recycle(QueuedPicture picture)
    {
        if (picture == null) return;
        if (picture.Converted != null) spares.Push(picture.Converted);
        picture.Dispose();
    }
}
