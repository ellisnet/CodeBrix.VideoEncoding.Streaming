using System;
using System.Collections.Generic;
using System.Threading;
using CodeBrix.VideoEncoding.Streaming.Pictures;
using CodeBrix.VideoEncoding.Streaming.Sound;
using CodeBrix.VideoPlayback.Frames;

namespace CodeBrix.VideoEncoding.Streaming.Files;

/// <summary>Decodes files one after another into a <see cref="MediaQueue" />, on a thread of its own.</summary>
internal sealed class FileReader
{
    private static readonly TimeSpan PauseAfterFailure = TimeSpan.FromSeconds(1);

    private readonly VideoFileStreamer owner;
    private readonly MediaQueue queue;
    private readonly IEnumerator<string> files;
    private readonly Func<IEnumerator<string>> startAgain;
    private readonly PictureConverter converter;
    private readonly IVideoFrameBufferPool pool;
    private readonly int sampleRate;
    private readonly bool wantsSound;
    private readonly CancellationToken stop;
    private readonly StereoBuffer sound = new StereoBuffer();

    /// <summary>Creates a reader.</summary>
    /// <param name="owner">Told about files, failures and lost pictures.</param>
    /// <param name="queue">Where everything goes.</param>
    /// <param name="files">The files, standing on the first one; disposed of by this class.</param>
    /// <param name="startAgain">Gives the files anew for the next round; null to end after the last file.</param>
    /// <param name="converter">Used by this thread alone.</param>
    /// <param name="pool">Where the pictures get their memory. It must outlive the queue's content.</param>
    /// <param name="sampleRate">The stream's sample rate.</param>
    /// <param name="wantsSound">False to leave the sound of the files out.</param>
    /// <param name="stop">Ends the reading.</param>
    public FileReader(
        VideoFileStreamer owner, MediaQueue queue, IEnumerator<string> files, Func<IEnumerator<string>> startAgain,
        PictureConverter converter, IVideoFrameBufferPool pool, int sampleRate, bool wantsSound, CancellationToken stop)
    {
        this.owner = owner;
        this.queue = queue;
        this.files = files;
        this.startAgain = startAgain;
        this.converter = converter;
        this.pool = pool;
        this.sampleRate = sampleRate;
        this.wantsSound = wantsSound;
        this.stop = stop;
    }

    /// <summary>Reads until the last file ends or the reader is stopped.</summary>
    public void Run()
    {
        IEnumerator<string> round = files;
        try
        {
            while (true)
            {
                long roundStart = queue.SoundEnd;
                Exception lastFailure = null;
                do
                {
                    if (stop.IsCancellationRequested) return;
                    Exception failure = ReadFile(round.Current);
                    lastFailure = failure ?? lastFailure;
                }
                while (round.MoveNext());

                // Trying the same broken files for ever would look like a stream that works.
                if (queue.SoundEnd == roundStart && !stop.IsCancellationRequested)
                    throw lastFailure ?? new InvalidOperationException("The files contain nothing to stream.");
                if (startAgain == null) break;

                round.Dispose();
                round = startAgain();
                if (!round.MoveNext()) break;
            }

            queue.Finish();
        }
        finally
        {
            round.Dispose();
        }
    }

    private Exception ReadFile(string path)
    {
        long start = queue.SoundEnd;
        try
        {
            using MediaFile file = new MediaFile(path, pool, wantsSound ? sampleRate : 0);
            owner.OnFileOpened(path);
            ReadFile(file, start);
            return null;
        }
        catch (Exception exception) when (!stop.IsCancellationRequested)
        {
            // What was decoded before the failure is still streamed. Then comes the next file.
            sound.Clear();
            queue.AddSilenceUntil(start, false);
            owner.OnFileFailed(path, exception);
            if (queue.SoundEnd == start) stop.WaitHandle.WaitOne(PauseAfterFailure);
            return exception;
        }
    }

    private void ReadFile(MediaFile file, long start)
    {
        bool hasPictures = true;
        bool hasSound = file.HasSound;
        bool wantsFirstPicture = true;
        long picturesEnd = start;
        while (hasPictures || hasSound)
        {
            switch (queue.WaitForNeed(hasPictures, hasSound, wantsFirstPicture))
            {
                case MediaQueue.Need.Picture:
                    hasPictures = ReadPicture(file, start, ref picturesEnd);
                    wantsFirstPicture = false;
                    break;

                case MediaQueue.Need.Sound:
                    hasSound = file.ReadSound(sound);
                    queue.AddSound(sound.Content);
                    sound.Clear();
                    break;

                default:
                    return;
            }

            if (!hasSound) queue.AddSilenceUntil(picturesEnd, hasPictures && !wantsFirstPicture);
        }
    }

    private bool ReadPicture(MediaFile file, long start, ref long picturesEnd)
    {
        if (!file.TryReadPicture(out VideoFrame frame, out TimeSpan from, out TimeSpan to)) return false;

        QueuedPicture picture = new QueuedPicture(frame, start + Samples(from));
        try
        {
            picturesEnd = Math.Max(picturesEnd, start + Samples(to));

            // Too late to be seen. Converting it would only make the next ones late too.
            long late = queue.Position - picturesEnd;
            if (late > 0)
            {
                owner.OnPicturesDropped(1);
                picture.Dispose();
                if (late > 2L * sampleRate) file.SkipToKeyFrame();
                return true;
            }

            if (owner.Stream.HasViewers)
            {
                StreamPicture converted = queue.RentPicture();
                converter.Convert(frame, converted);
                picture.SetConverted(converted);
            }

            queue.AddPicture(picture, picturesEnd);
            return true;
        }
        catch
        {
            picture.Dispose();
            throw;
        }
    }

    private long Samples(TimeSpan time) => (long)Math.Round(time.TotalSeconds * sampleRate);
}
