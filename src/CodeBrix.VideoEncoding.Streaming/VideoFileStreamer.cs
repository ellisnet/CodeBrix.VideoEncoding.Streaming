using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.Audio.Opus;
using CodeBrix.Imaging.PixelFormats;
using CodeBrix.VideoEncoding.Streaming.Core;
using CodeBrix.VideoEncoding.Streaming.Files;
using CodeBrix.VideoEncoding.Streaming.Pictures;
using CodeBrix.VideoPlayback.Frames;
using CodeBrix.VideoProcessing.Core.Encoding;
using CodeBrix.VideoProcessing.Core.Frames;
using CodeBrix.VideoProcessing.Core.Media;

namespace CodeBrix.VideoEncoding.Streaming;

/// <summary>
/// Plays video files into a <see cref="LiveStream" /> in real time, as if they were a camera: one file or several
/// after one another, once or in a loop.
/// </summary>
/// <remarks>
/// <para>
/// FILES are those that CodeBrix.VideoPlayback reads: WebM with AV1 and Opus, <c>.cbv</c> with AV1 and Vorbis, and
/// <c>.cbvmaster</c> with AV1 and FLAC, also with 10 or 12 bits, 4:2:2 or 4:4:4, and an alpha plane. No decoder has to be
/// registered, and the computer's sound output is not used. Pictures of high dynamic range are not tone-mapped.
/// </para>
/// <para>
/// USE. Create it, give <see cref="Stream" /> to a server or a publisher, and call <see cref="Start" />. The streamer
/// makes the live stream itself, because size, frame rate and sound header must agree with the encoders.
/// </para>
/// <para>
/// TIME. Every file begins exactly where the one before it ended, so sound and picture stay together however often a
/// list is repeated. When the computer is too slow, pictures are left out before they are encoded, never sound. While
/// nobody watches, files go on but nothing is converted or encoded.
/// </para>
/// <para>Every member may be used from any thread.</para>
/// </remarks>
public sealed class VideoFileStreamer : IDisposable, IAsyncDisposable
{
    private const double KeyFrameSeconds = 2;

    private readonly object sync = new object();
    private readonly VideoFileStreamerOptions options;
    private readonly IEnumerable<string> files;
    private readonly StreamOutput output;
    private readonly bool hasSound;
    private readonly int width;
    private readonly int height;
    private readonly TaskCompletionSource completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    private IEnumerator<string> firstRound;
    private StreamRun run;
    private TaskCompletionSource runEnded;
    private VideoFileStreamerState state;
    private Exception error;
    private string currentFile;
    private Task disposal;
    private bool isStopping;
    private bool isDisposed;
    private long picturesEncoded;
    private long picturesDropped;

    /// <summary>Creates a streamer for one file.</summary>
    /// <param name="file">The file.</param>
    /// <param name="options">How to stream it; at least <see cref="VideoFileStreamerOptions.CreateEncoder" /> must be set.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">An option is out of range.</exception>
    /// <remarks>Opens the file to read its size, and passes on what goes wrong with that.</remarks>
    public VideoFileStreamer(string file, VideoFileStreamerOptions options)
        : this(new[] { file ?? throw new ArgumentNullException(nameof(file)) }, options)
    {
    }

    /// <summary>Creates a streamer for several files that are streamed one after another.</summary>
    /// <param name="files">
    /// The files. The sequence is read while streaming, about a second ahead, and anew for every round of a loop; so it
    /// may choose the next file at that moment, and may also never end.
    /// </param>
    /// <param name="options">How to stream them; at least <see cref="VideoFileStreamerOptions.CreateEncoder" /> must be set.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">There is no file, or an option is out of range.</exception>
    /// <remarks>Opens the first file to read its size, and passes on what goes wrong with that.</remarks>
    public VideoFileStreamer(IEnumerable<string> files, VideoFileStreamerOptions options)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(options);
        this.files = files;
        this.options = options.Copy();
        this.options.Validate();

        IVideoEncoder encoder = null;
        OpusPacketEncoder soundEncoder = null;
        IEnumerator<string> round = files.GetEnumerator();
        try
        {
            if (!round.MoveNext()) throw new ArgumentException("There is no file to stream.", nameof(files));
            FileProperties first = MediaFile.Probe(round.Current);
            width = this.options.Width > 0 ? this.options.Width : first.Width;
            height = this.options.Height > 0 ? this.options.Height : first.Height;
            FrameRate rate = this.options.FrameRate.IsSpecified ? this.options.FrameRate : first.FrameRate;
            hasSound = this.options.Sound == StreamSoundMode.Always || (this.options.Sound == StreamSoundMode.Auto && first.HasSound);

            encoder = CreateEncoder(rate);
            if (hasSound)
            {
                soundEncoder = new OpusPacketEncoder(2, StreamOutput.SampleRate, new OpusEncoderOptions
                {
                    Bitrate = this.options.SoundBitrate,
                    Profile = OpusEncodingProfile.Music,
                });
            }

            Stream = new LiveStream(new LiveStreamOptions
            {
                Name = this.options.Name,
                VideoCodecId = this.options.VideoCodecId,
                Width = width,
                Height = height,
                FrameRate = rate,
                ColorMatrix = this.options.ColorMatrix,
                ColorRange = VideoColorRange.Limited,
                OpusHeader = soundEncoder?.IdentificationHeader ?? default,
            });
            output = new StreamOutput(Stream, encoder, soundEncoder, this.options.Overlay, rate);
            firstRound = round;
        }
        catch
        {
            encoder?.Dispose();
            soundEncoder?.Dispose();
            round.Dispose();
            throw;
        }
    }

    /// <summary>
    /// A file could not be opened, or not be decoded to its end. Streaming goes on with the next one. When not a single
    /// file of a whole round could be streamed, the stream ends as <see cref="VideoFileStreamerState.Failed" />.
    /// </summary>
    /// <remarks>
    /// Raised on the thread that decodes. A handler may call <see cref="StopAsync" />, but must not wait for it. An
    /// exception from a handler is ignored.
    /// </remarks>
    public event EventHandler<VideoFileFailedEventArgs> FileFailed;

    /// <summary>The live stream, to be given to servers and publishers. It ends when the last file has ended.</summary>
    public LiveStream Stream { get; }

    /// <summary>What the streamer is doing.</summary>
    public VideoFileStreamerState State
    {
        get
        {
            lock (sync) return state;
        }
    }

    /// <summary>Why the stream has ended, when <see cref="State" /> is <see cref="VideoFileStreamerState.Failed" />; otherwise null.</summary>
    public Exception Error
    {
        get
        {
            lock (sync) return error;
        }
    }

    /// <summary>The file opened last, or null. Its pictures are seen up to a second later.</summary>
    public string CurrentFile => Volatile.Read(ref currentFile);

    /// <summary>
    /// Completes when the last file has been streamed, or when the streamer is disposed. Fails with
    /// <see cref="Error" /> when the stream has failed. <see cref="StopAsync" /> does not complete it.
    /// </summary>
    public Task Completion => completion.Task;

    /// <summary>How many pictures have been given to the encoder.</summary>
    public long PicturesEncoded => Interlocked.Read(ref picturesEncoded);

    /// <summary>
    /// How many pictures were left out because decoding or encoding took too long. Those left out because the stream
    /// has a lower frame rate than the file, or because nobody was watching, do not count.
    /// </summary>
    public long PicturesDropped => Interlocked.Read(ref picturesDropped);

    /// <summary>
    /// Starts streaming with the first file. After <see cref="StopAsync" /> it starts again from the beginning, in the
    /// same stream. Does nothing while streaming.
    /// </summary>
    /// <exception cref="InvalidOperationException">The stream has ended, or is still being stopped.</exception>
    /// <exception cref="ObjectDisposedException">The streamer has been disposed.</exception>
    public void Start()
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(isDisposed, this);
            if (isStopping) throw new InvalidOperationException("The streamer is still stopping. Wait for StopAsync before starting again.");
            if (state is VideoFileStreamerState.Playing or VideoFileStreamerState.Paused) return;
            if (state != VideoFileStreamerState.Stopped) throw new InvalidOperationException("The stream has ended. Create a new streamer.");

            IEnumerator<string> round = firstRound ?? BeginRound();
            firstRound = null;
            run = new StreamRun(this, output, (queue, pool, stop) => CreateReader(round, queue, pool, stop), CreateConverter, width, height);
            runEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            state = VideoFileStreamerState.Playing;
            run.Start();
        }
    }

    /// <summary>
    /// Lets the picture stand still, in silence. The stream goes on, so viewers stay connected and overlays stay
    /// alive. Does nothing when not playing.
    /// </summary>
    public void Pause() => SetPaused(true);

    /// <summary>Goes on after <see cref="Pause" />, at the same place of the file.</summary>
    public void Resume() => SetPaused(false);

    /// <summary>
    /// Stops streaming. The live stream stays open: viewers stay connected and wait, and <see cref="Start" /> begins
    /// again. To end the stream, dispose the streamer.
    /// </summary>
    /// <returns>A task that completes when nothing is decoded or encoded any more.</returns>
    public Task StopAsync()
    {
        lock (sync)
        {
            if (run == null) return Task.CompletedTask;
            isStopping = true;
            run.RequestStop();
            return runEnded.Task;
        }
    }

    /// <summary>Stops streaming, ends the live stream and disposes of the encoder. Waits until that is done.</summary>
    public void Dispose()
    {
        Task ended = BeginDispose(out bool mayWait);
        if (mayWait) ended.GetAwaiter().GetResult();
    }

    /// <summary>Stops streaming, ends the live stream and disposes of the encoder.</summary>
    /// <returns>A task that completes when that is done.</returns>
    public ValueTask DisposeAsync() => new ValueTask(BeginDispose(out _));

    internal void OnFileOpened(string file) => Volatile.Write(ref currentFile, file);

    internal void OnFileFailed(string file, Exception exception)
    {
        EventHandler<VideoFileFailedEventArgs> handlers = FileFailed;
        if (handlers == null) return;

        VideoFileFailedEventArgs arguments = new VideoFileFailedEventArgs(file, exception);
        foreach (EventHandler<VideoFileFailedEventArgs> handler in Delegate.EnumerateInvocationList(handlers))
        {
            try
            {
                handler(this, arguments);
            }
            catch (Exception)
            {
                // A handler's problem must not end the stream.
            }
        }
    }

    internal void OnPictureEncoded() => Interlocked.Increment(ref picturesEncoded);

    internal void OnPicturesDropped(long count) => Interlocked.Add(ref picturesDropped, count);

    /// <summary>Called by the run as its last action.</summary>
    internal void OnRunEnded(StreamRun ended, bool hasEnded, Exception exception)
    {
        if (hasEnded || exception != null) Stream.Complete();

        TaskCompletionSource waiting;
        lock (sync)
        {
            error = exception;
            state = exception != null ? VideoFileStreamerState.Failed : hasEnded ? VideoFileStreamerState.Ended : VideoFileStreamerState.Stopped;
            run = null;
            isStopping = false;
            waiting = runEnded;
        }

        ended.Dispose();
        if (exception != null)
        {
            completion.TrySetException(exception);

            // An application that only looks at State must not be told of an unobserved exception.
            _ = completion.Task.Exception;
        }
        else if (hasEnded)
        {
            completion.TrySetResult();
        }

        waiting.TrySetResult();
    }

    private Task BeginDispose(out bool mayWait)
    {
        lock (sync)
        {
            // An event handler runs on the thread that would have to end first.
            mayWait = run == null || !run.IsOwnThread;
            if (isDisposed) return disposal;
            isDisposed = true;
            Task stopped = StopAsync();

            // Not here: ending the stream calls handlers of the application, and must not do so under the lock.
            disposal = Task.Run(() => DisposeWhenStoppedAsync(stopped));
            return disposal;
        }
    }

    private async Task DisposeWhenStoppedAsync(Task stopped)
    {
        await stopped.ConfigureAwait(false);
        Stream.Dispose();
        output.Dispose();
        firstRound?.Dispose();
        completion.TrySetResult();
    }

    private void SetPaused(bool paused)
    {
        lock (sync)
        {
            if (run == null || isStopping) return;
            run.IsPaused = paused;
            state = paused ? VideoFileStreamerState.Paused : VideoFileStreamerState.Playing;
        }
    }

    private IVideoEncoder CreateEncoder(FrameRate rate)
    {
        VideoEncoderRequest request = new VideoEncoderRequest
        {
            Width = width,
            Height = height,
            PixelLayout = VideoPixelLayout.I420,
            BitDepth = 8,
            FrameRate = rate,
            ColorMatrix = options.ColorMatrix,
            ColorRange = VideoColorRange.Limited,
            MaxKeyFrameInterval = Math.Max(1, (int)Math.Round(rate.FramesPerSecond * KeyFrameSeconds)),
        };

        IVideoEncoder encoder = options.CreateEncoder(request)
            ?? throw new InvalidOperationException($"{nameof(VideoFileStreamerOptions.CreateEncoder)} returned null.");
        if (encoder.Request != null && (encoder.Request.Width != width || encoder.Request.Height != height))
        {
            int foundWidth = encoder.Request.Width;
            int foundHeight = encoder.Request.Height;
            encoder.Dispose();
            throw new InvalidOperationException($"The encoder was made for {foundWidth} x {foundHeight} pixels, the stream has {width} x {height}.");
        }

        return encoder;
    }

    private FileReader CreateReader(IEnumerator<string> round, MediaQueue queue, IVideoFrameBufferPool pool, CancellationToken stop) =>
        new FileReader(
            this, queue, round, options.Loop ? files.GetEnumerator : null, CreateConverter(), pool, StreamOutput.SampleRate, hasSound, stop);

    private PictureConverter CreateConverter()
    {
        Rgba32 background = options.BackgroundColor.ToPixel<Rgba32>();
        return new PictureConverter(width, height, OutputFormat(options.ColorMatrix), background.R, background.G, background.B);
    }

    private IEnumerator<string> BeginRound()
    {
        IEnumerator<string> round = files.GetEnumerator();
        if (round.MoveNext()) return round;
        round.Dispose();
        throw new InvalidOperationException("There is no file to stream.");
    }

    private static YuvFormat OutputFormat(VideoColorMatrix matrix) => matrix == VideoColorMatrix.Bt709
        ? new YuvFormat(0.2126, 0.0722, false, 8)
        : new YuvFormat(0.299, 0.114, false, 8);
}
