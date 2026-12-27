using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;
using CodeBrix.VideoEncoding.Streaming.Core.Rtp;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>
/// Passes a stream that comes from another computer on to viewers here, without decoding it: packets in, a
/// <see cref="LiveStream" /> out.
/// </summary>
/// <remarks>
/// <para>
/// The <see cref="LiveStream" /> exists from the first key frame on, because only that tells how large the pictures are.
/// Wait for it with <see cref="WaitUntilReadyAsync" />.
/// </para>
/// <para>
/// Nobody here can ask the original encoder for a key frame. A viewer that joins waits for the next regular one, so the
/// encoder should make one at least every 2 to 4 seconds.
/// </para>
/// <para>
/// A relay serves one connection. When that is lost, <see cref="Complete" /> ends the stream, and the next connection
/// gets a new relay. To keep the viewers over a short interruption, set <see cref="KeepStreamOpen" /> and give the old
/// relay to the new one, which then continues the same stream. All members can be used from any thread, but packets must
/// come one after the other.
/// </para>
/// </remarks>
public sealed class LiveStreamRelay : IDisposable
{
    private readonly object sync = new object();
    private readonly LiveMediaDescription description;
    private readonly LiveStreamOptions options;
    private readonly TaskCompletionSource<LiveStream> ready = new TaskCompletionSource<LiveStream>(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    private LiveStream stream;
    private LiveStream inherited;
    private TimeSpan inheritedTime;
    private long inheritedAt;
    private TimeSpan offset;
    private TimeSpan lastTime;
    private long lastAt;
    private bool keepStreamOpen;
    private bool completed;
    private Action disconnect;
    private Func<long> countLost;
    private long bytesReceived;
    private long nextPicture;
    private TimeSpan begunAt;

    /// <summary>Creates a relay for one incoming stream.</summary>
    /// <param name="description">
    /// What is coming: the <see cref="LiveServerRequest.Description" /> of a request to publish, or the result of
    /// <see cref="RtspReceiver.ConnectAsync" />.
    /// </param>
    /// <param name="options">
    /// How to treat the viewers, or null for the defaults. The size, the codec and the sound header are filled in here;
    /// name and frame rate too, unless they are set.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="description" /> is null.</exception>
    /// <exception cref="ArgumentException">There is no video, or an option is out of range.</exception>
    public LiveStreamRelay(LiveMediaDescription description, LiveStreamOptions options = null)
    {
        ArgumentNullException.ThrowIfNull(description);
        if (!description.HasVideo) throw new ArgumentException("The stream has no VP8 video.", nameof(description));
        this.description = description;

        LiveStreamOptions given = options ?? new LiveStreamOptions();
        given = given.Copy();
        given.VideoCodecId = CodeBrix.VideoProcessing.Core.Encoding.VideoCodecIds.Vp8;
        given.Width = 1;
        given.Height = 1;
        given.OpusHeader = description.HasAudio ? OpusHeaderFor(description.AudioChannels) : default;
        if (given.Name == LiveStreamOptions.DefaultName && !string.IsNullOrWhiteSpace(description.Name)) given.Name = description.Name;
        if (!given.FrameRate.IsSpecified) given.FrameRate = description.FrameRate;
        this.options = given.CheckedCopy();
    }

    /// <summary>
    /// Creates a relay that goes on where another one stopped. Its viewers stay, see the last picture until the first
    /// new key frame, and go on from there. That works when picture size and sound are the same as before; otherwise the
    /// old stream ends at the first key frame and a new one begins.
    /// </summary>
    /// <param name="description">What is coming now.</param>
    /// <param name="options">How to treat the viewers, used when a new stream begins; null for the defaults.</param>
    /// <param name="previous">
    /// The relay to continue, with <see cref="KeepStreamOpen" /> set. It is completed here. Null, or one without a stream,
    /// makes this an ordinary new relay.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="description" /> is null.</exception>
    /// <exception cref="ArgumentException">There is no video, or an option is out of range.</exception>
    public LiveStreamRelay(LiveMediaDescription description, LiveStreamOptions options, LiveStreamRelay previous)
        : this(description, options)
    {
        if (previous == null) return;
        previous.Complete();
        lock (previous.sync)
        {
            LiveStream old = previous.stream ?? previous.inherited;
            if (!previous.keepStreamOpen || old == null || old.IsCompleted) return;
            inherited = old;
            inheritedTime = previous.stream == null ? previous.inheritedTime : previous.lastTime;
            inheritedAt = previous.stream == null ? previous.inheritedAt : previous.lastAt;
        }

        if (previous.description.AudioChannels == description.AudioChannels) return;
        inherited.Complete();
        inherited = null;
    }

    /// <summary>What is coming in.</summary>
    public LiveMediaDescription Description => description;

    /// <summary>
    /// The stream for the viewers, or null before the first key frame. A relay that continues another one has that one's
    /// stream at first.
    /// </summary>
    public LiveStream Stream
    {
        get
        {
            lock (sync) return stream ?? inherited;
        }
    }

    /// <summary>
    /// Whether the stream stays open for its viewers when this relay is completed, so that another relay can continue it.
    /// Default false. When nobody continues it, end it with <see cref="EndStream" />.
    /// </summary>
    public bool KeepStreamOpen
    {
        get
        {
            lock (sync) return keepStreamOpen;
        }

        set
        {
            lock (sync) keepStreamOpen = value;
        }
    }

    /// <summary>
    /// True when a client that published the stream said itself that it has finished, as opposed to a connection that broke.
    /// </summary>
    public bool WasEndedByPublisher { get; internal set; }

    /// <summary>True once <see cref="Complete" /> has been called, by the application or because the sender has gone.</summary>
    public bool IsCompleted
    {
        get
        {
            lock (sync) return completed;
        }
    }

    /// <summary>Ends when the relay has been completed.</summary>
    public Task Completion => ended.Task;

    /// <summary>The bytes of encoded pictures and sound received so far.</summary>
    public long BytesReceived => Interlocked.Read(ref bytesReceived);

    /// <summary>The network packets lost on the way here so far. Always 0 over TCP.</summary>
    public long PacketsLost
    {
        get
        {
            Func<long> count;
            lock (sync) count = countLost;
            return count == null ? 0 : count();
        }
    }

    /// <summary>
    /// The address of the computer that sends the stream in to an <see cref="RtspLiveServer" />; null when the
    /// application itself writes the packets.
    /// </summary>
    public IPEndPoint RemoteEndPoint { get; private set; }

    /// <summary>True when the stream comes in over an encrypted connection to an <see cref="RtspLiveServer" />.</summary>
    public bool IsSecure { get; private set; }

    /// <summary>True when the stream comes in to an <see cref="RtspLiveServer" /> in separate UDP packets.</summary>
    public bool IsUdp { get; private set; }

    /// <summary>Takes a packet and gives it to the viewers. Does nothing once the relay is completed.</summary>
    /// <param name="packet">The packet. Its bytes are not copied.</param>
    /// <exception cref="NotSupportedException">
    /// The pictures have changed their size. Viewers cannot follow that: complete the relay and start a new one.
    /// </exception>
    public void Write(LivePacket packet)
    {
        if (packet.Data.IsEmpty) return;
        LiveStream target;
        lock (sync)
        {
            if (completed) return;
            Interlocked.Add(ref bytesReceived, packet.Data.Length);
            bool isKeyFrame = packet.IsVideo && Vp8Assembler.TryReadKeyFrame(packet.Data.Span, out int width, out int height)
                && Prepare(width, height);
            target = stream;
            if (target == null) return;

            // Each connection counts time from its own start. What it brings follows what the viewers have seen already.
            if (lastAt == 0 && inheritedAt != 0) offset = inheritedTime + Stopwatch.GetElapsedTime(inheritedAt) - packet.Time;
            TimeSpan time = packet.Time + offset;
            if (packet.IsVideo)
            {
                // The sender's first reports can move a track to before its beginning. The stream would leave such pictures
                // out, and all that follow need them.
                if (nextPicture == 0) begunAt = time;
                else if (time < begunAt) time = begunAt;
                TimeSpan timestamp = time > TimeSpan.Zero ? time : TimeSpan.Zero;
                target.WriteVideo(new CodeBrix.VideoProcessing.Core.Encoding.EncodedVideoPacket(packet.Data, timestamp, nextPicture++, isKeyFrame), time);
            }
            else if (description.HasAudio)
            {
                target.WriteAudio(packet.Data, time);
            }

            lastTime = time;
            lastAt = Stopwatch.GetTimestamp();
        }
    }

    /// <summary>Waits for the first key frame.</summary>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>The stream for the viewers, or null when the relay was completed before there was a picture.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken" /> was cancelled.</exception>
    public Task<LiveStream> WaitUntilReadyAsync(CancellationToken cancellationToken) => ready.Task.WaitAsync(cancellationToken);

    /// <summary>
    /// Ends the relay. Unless <see cref="KeepStreamOpen" /> is set, the stream ends too: viewers get what is still queued
    /// for them, and their connections close.
    /// </summary>
    public void Complete()
    {
        LiveStream ending;
        lock (sync)
        {
            if (completed) return;
            completed = true;
            ending = keepStreamOpen ? null : stream ?? inherited;
        }

        ending?.Complete();
        ready.TrySetResult(null);
        ended.TrySetResult();
    }

    /// <summary>
    /// Ends the relay and its stream, also when <see cref="KeepStreamOpen" /> is set. Not for a relay that another one has
    /// continued: the stream is that one's then.
    /// </summary>
    public void EndStream()
    {
        KeepStreamOpen = false;
        Complete();
        Stream?.Complete();
    }

    /// <summary>
    /// Ends the stream and closes the connection of the computer that sends it in to an <see cref="RtspLiveServer" />.
    /// </summary>
    public void Disconnect()
    {
        Action close;
        lock (sync) close = disconnect;
        Complete();
        close?.Invoke();
    }

    /// <summary>The same as <see cref="Complete" />.</summary>
    public void Dispose() => Complete();

    internal void Attach(IPEndPoint remoteEndPoint, bool isSecure, bool isUdp, Action close, Func<long> packetsLost)
    {
        bool isOver;
        lock (sync)
        {
            RemoteEndPoint = remoteEndPoint;
            IsSecure = isSecure;
            IsUdp = isUdp;
            disconnect = close;
            countLost = packetsLost;
            isOver = completed;
        }

        if (isOver) close();
    }

    private static byte[] OpusHeaderFor(int channels)
    {
        // No warm-up is announced: over RTP the sender's reports already place the sound where it belongs.
        byte[] header = new byte[19];
        "OpusHead"u8.CopyTo(header);
        header[8] = 1;
        header[9] = (byte)channels;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), OpusPacketLength.Rate);
        return header;
    }

    /// <summary>Called with the lock held, for every key frame.</summary>
    private bool Prepare(int width, int height)
    {
        if (inherited != null)
        {
            if (inherited.Options.Width == width && inherited.Options.Height == height && !inherited.IsCompleted) stream = inherited;
            else inherited.Complete();
            if (stream == null) inheritedAt = 0;
            else ready.TrySetResult(stream);
            inherited = null;
        }

        if (stream == null)
        {
            options.Width = width;
            options.Height = height;
            stream = new LiveStream(options);
            ready.TrySetResult(stream);
        }
        else if (stream.Options.Width != width || stream.Options.Height != height)
        {
            throw new NotSupportedException($"The pictures have changed from {stream.Options.Width}x{stream.Options.Height} to {width}x{height}.");
        }

        return true;
    }
}
