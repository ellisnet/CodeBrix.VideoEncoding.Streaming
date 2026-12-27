using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using CodeBrix.VideoEncoding.Streaming.Pictures;
using CodeBrix.VideoPlayback.Frames;

namespace CodeBrix.VideoEncoding.Streaming.Files;

/// <summary>Streams from a start to the next stop: one thread decodes, another one encodes at the speed of the clock.</summary>
internal sealed class StreamRun : IDisposable
{
    // After a longer stop of the whole program (a computer that was asleep), running after the clock makes no sense.
    private static readonly TimeSpan LongestLag = TimeSpan.FromSeconds(1);

    private readonly VideoFileStreamer owner;
    private readonly StreamOutput output;
    private readonly MediaQueue queue;
    private readonly PictureConverter converter;
    private readonly PinnedFrameBufferPool pool = new PinnedFrameBufferPool();
    private readonly CancellationTokenSource stop = new CancellationTokenSource();
    private readonly Thread streaming;
    private readonly Thread reading;
    private readonly FileReader reader;

    // The background colour alone, until there is a picture.
    private readonly StreamPicture empty;

    private Exception readerError;
    private volatile bool isPaused;

    /// <summary>Creates a run.</summary>
    /// <param name="owner">Told about the end, on the streaming thread.</param>
    /// <param name="output">Where everything goes.</param>
    /// <param name="createReader">Creates the reader, given a queue, a pool and a token that ends it.</param>
    /// <param name="createConverter">Creates a converter; each thread needs its own.</param>
    /// <param name="width">The width of the stream.</param>
    /// <param name="height">The height of the stream.</param>
    public StreamRun(
        VideoFileStreamer owner, StreamOutput output, Func<MediaQueue, IVideoFrameBufferPool, CancellationToken, FileReader> createReader,
        Func<PictureConverter> createConverter, int width, int height)
    {
        this.owner = owner;
        this.output = output;
        queue = new MediaQueue(width, height, StreamOutput.SampleRate);
        converter = createConverter();
        empty = new StreamPicture(width, height);
        converter.Clear(empty);
        reader = createReader(queue, pool, stop.Token);
        reading = new Thread(Read) { IsBackground = true, Name = "CodeBrix file decoding" };
        streaming = new Thread(Stream) { IsBackground = true, Name = "CodeBrix file streaming" };
    }

    public bool IsPaused
    {
        get => isPaused;
        set => isPaused = value;
    }

    public void Start()
    {
        reading.Start();
        streaming.Start();
    }

    public void RequestStop()
    {
        stop.Cancel();
        queue.Stop();
    }

    public bool IsOwnThread => Thread.CurrentThread == streaming || Thread.CurrentThread == reading;

    public void Dispose()
    {
        queue.Clear();
        pool.Dispose();
        stop.Dispose();
    }

    private void Read()
    {
        try
        {
            reader.Run();
        }
        catch (Exception exception)
        {
            // What has been decoded is still streamed; the error follows it.
            readerError = exception;
            queue.Finish();
        }
    }

    private void Stream()
    {
        bool hasEnded = false;
        Exception error = null;
        try
        {
            hasEnded = StreamAll();
        }
        catch (Exception exception)
        {
            error = exception;
        }

        RequestStop();
        reading.Join();
        owner.OnRunEnded(this, hasEnded, error);
    }

    // True when the files have ended, false when stopped.
    private bool StreamAll()
    {
        QueuedPicture current = null;
        try
        {
            queue.WaitForStart();
            float[] sound = new float[(StreamOutput.SampleRate + 1) * 2];
            long slot = output.Begin();
            while (WaitUntil(output.TimeOf(slot)))
            {
                if (output.Now - output.TimeOf(slot) > LongestLag)
                {
                    long now = output.SlotAt(output.Now);
                    owner.OnPicturesDropped(now - slot);
                    slot = now;
                    output.ContinueSoundAt(slot);
                }

                Span<float> slotSound = SoundOf(slot, ref sound);
                QueueResult result = QueueResult.NotReady;
                if (isPaused) slotSound.Clear();
                else result = queue.Take(slotSound, ref current);

                if (result == QueueResult.End)
                {
                    if (readerError != null) ExceptionDispatchInfo.Throw(readerError);
                    output.Finish();
                    return true;
                }

                output.WriteSound(slotSound);
                WritePicture(slot, current);
                output.End(++slot);
            }

            return false;
        }
        finally
        {
            current?.Dispose();
        }
    }

    private void WritePicture(long slot, QueuedPicture current)
    {
        if (!owner.Stream.HasViewers) return;
        if (output.Now >= output.TimeOf(slot + 1))
        {
            // Too late for this one. Its sound has been written, which is what matters.
            owner.OnPicturesDropped(1);
            return;
        }

        if (current?.Decoded != null)
        {
            StreamPicture converted = queue.RentPicture();
            converter.Convert(current.Decoded, converted);
            current.SetConverted(converted);
        }

        output.WritePicture(slot, current?.Converted ?? empty);
        owner.OnPictureEncoded();
    }

    private Span<float> SoundOf(long slot, ref float[] sound)
    {
        int length = output.SamplesOf(slot) * 2;
        if (sound.Length < length) sound = new float[length];
        return sound.AsSpan(0, length);
    }

    // False when stopped. Up to a millisecond early is good enough: times in the stream are exact all the same.
    private bool WaitUntil(TimeSpan time)
    {
        while (!stop.IsCancellationRequested)
        {
            int milliseconds = (int)Math.Min((time - output.Now).TotalMilliseconds, 1000);
            if (milliseconds <= 0) return true;
            stop.Token.WaitHandle.WaitOne(milliseconds);
        }

        return false;
    }
}
