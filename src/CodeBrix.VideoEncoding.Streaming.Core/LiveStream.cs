using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;
using CodeBrix.VideoEncoding.Streaming.Core.Servers;
using CodeBrix.VideoEncoding.Streaming.Core.Timing;
using CodeBrix.VideoEncoding.Streaming.Core.WebM;
using CodeBrix.VideoProcessing.Core.Encoding;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>
/// One live programme: the application writes encoded video and sound into it, and any number of viewers get it,
/// through an <see cref="HttpLiveServer" />, an <see cref="RtspLiveServer" />, both at once, or
/// <see cref="WriteWebMAsync" />.
/// </summary>
/// <remarks>
/// <para>
/// WRITING. <see cref="WriteVideo" /> and <see cref="WriteAudio" /> may be called from different threads. They only
/// add to queues in memory: a viewer, however slow, never holds them up. The packet bytes are shared by all viewers
/// and not copied, so they must not be changed afterwards.
/// </para>
/// <para>
/// KEY FRAMES. A player can only start at a key frame, so a viewer that joins causes a request for one. Pass
/// <see cref="TakeKeyFrameRequest" /> straight to the encoder for every frame:
/// <c>encoder.Encode(frame, stream.TakeKeyFrameRequest())</c>.
/// </para>
/// <para>
/// TIME. Capture times may come from any clock that never goes backwards, as long as video and sound use the same
/// one. The timestamps inside the encoder's own packets are not used: they count frames at the nominal rate, which a
/// real camera does not keep.
/// </para>
/// </remarks>
public sealed class LiveStream : IDisposable
{
    private readonly object sync = new object();
    private readonly LiveStreamOptions options;
    private readonly TimeProvider timeProvider;
    private readonly byte[] webMHeader;
    private readonly long clockStart;
    private readonly ITimer interleaveTimer;
    private readonly StreamTimeline timeline = new StreamTimeline();
    private readonly List<StreamViewer> viewers = new List<StreamViewer>();
    private readonly List<ViewerQueue<WebMBlock>> webMQueues = new List<ViewerQueue<WebMBlock>>();
    private readonly List<ViewerQueue<MediaPacket>> packetQueues = new List<ViewerQueue<MediaPacket>>();

    private Interleaver interleaver;
    private WebMBlockMaker blockMaker;
    private bool interleaveTimerSet;
    private int viewerCount;
    private int pictureNumber;
    private int lastKeyPicture;
    private bool keyFrameWanted;
    private bool keyFrameAsked;
    private TimeSpan keyFrameAskedAt;
    private bool completed;
    private TimeSpan audioOffset;

    /// <summary>The largest <see cref="AudioOffset" />, in either direction.</summary>
    public static readonly TimeSpan MaxAudioOffset = TimeSpan.FromSeconds(2);

    /// <summary>Creates a stream. It needs no starting: write to it and serve it.</summary>
    /// <param name="options">What the stream carries. A copy is taken.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options" /> is null.</exception>
    /// <exception cref="ArgumentException">An option is missing or out of range; the message names it.</exception>
    public LiveStream(LiveStreamOptions options)
        : this(options, TimeProvider.System)
    {
    }

    internal LiveStream(LiveStreamOptions options, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(options);
        this.options = options.CheckedCopy();
        this.timeProvider = timeProvider;
        clockStart = timeProvider.GetTimestamp();
        webMHeader = WebMHeader.Build(this.options);
        interleaveTimer = timeProvider.CreateTimer(_ => ReleaseHeldPackets(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// A viewer has joined. Raised on a background thread, never under a lock; an exception from a handler is
    /// ignored. The viewer gets nothing more until the handlers return, so keep them short.
    /// </summary>
    public event EventHandler<StreamViewerEventArgs> ViewerConnected;

    /// <summary>
    /// A viewer has left, been disconnected, or seen the end of the stream. Raised on a background thread, never under
    /// a lock; an exception from a handler is ignored.
    /// </summary>
    public event EventHandler<StreamViewerEventArgs> ViewerDisconnected;

    /// <summary>The number of viewers at this moment.</summary>
    public int ViewerCount => Volatile.Read(ref viewerCount);

    /// <summary>
    /// True while anybody is watching. An application may stop encoding, or even capturing, while it is false.
    /// </summary>
    public bool HasViewers => ViewerCount > 0;

    /// <summary>
    /// Moves the sound against the picture, to correct a camera or microphone that is slower than the other. A positive
    /// time makes the sound come later, a negative one earlier. Default zero. Can be changed at any time, from any thread.
    /// </summary>
    /// <remarks>
    /// A change takes effect with the next sound packet: moving the sound later leaves a short silence, moving it earlier
    /// drops a little sound. Over HTTP, packets are held back that much longer, so that both still leave in time order.
    /// An RTSP player has to wait for the later of the two itself; an offset larger than the buffer it keeps makes the
    /// late part miss its time.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The time is more than <see cref="MaxAudioOffset" />.</exception>
    public TimeSpan AudioOffset
    {
        get
        {
            lock (sync) return audioOffset;
        }

        set
        {
            if (value.Duration() > MaxAudioOffset) throw new ArgumentOutOfRangeException(nameof(value), value, $"The offset must be at most {MaxAudioOffset.TotalSeconds:0} seconds in either direction.");
            lock (sync)
            {
                if (audioOffset == value) return;
                audioOffset = value;
                timeline.MoveAudio();
                if (interleaver != null) interleaver.MaxDelay = InterleaveDelay();
            }
        }
    }

    /// <summary>True once <see cref="Complete" /> has ended the stream.</summary>
    public bool IsCompleted
    {
        get
        {
            lock (sync) return completed;
        }
    }

    /// <summary>The stream's name.</summary>
    public string Name => options.Name;

    /// <summary>The codec of the pictures, one of <c>VideoCodecIds</c>.</summary>
    public string VideoCodecId => options.VideoCodecId;

    /// <summary>The width of the pictures.</summary>
    public int Width => options.Width;

    /// <summary>The height of the pictures.</summary>
    public int Height => options.Height;

    /// <summary>Whether the stream has sound.</summary>
    public bool HasAudio => options.HasAudio;

    internal LiveStreamOptions Options => options;

    /// <summary>
    /// The wall-clock time of the stream's zero. Set by the first packet, so it is known whenever a viewer has been
    /// given anything.
    /// </summary>
    internal DateTime StartedAtUtc
    {
        get
        {
            lock (sync) return timeline.StartedAtUtc;
        }
    }

    /// <summary>The viewers at this moment.</summary>
    /// <returns>A list of its own, which does not change afterwards.</returns>
    public IReadOnlyList<StreamViewer> GetViewers()
    {
        lock (sync) return viewers.ToArray();
    }

    /// <summary>
    /// Sends one encoded picture to every viewer. Pictures must be written in the order the encoder produced them,
    /// none left out. Does nothing after <see cref="Complete" />.
    /// </summary>
    /// <param name="packet">The packet. Its bytes are not copied and must not change afterwards.</param>
    /// <param name="captureTime">When the picture was captured, on the same clock as the sound.</param>
    /// <exception cref="ArgumentException"><paramref name="packet" /> is empty.</exception>
    public void WriteVideo(in EncodedVideoPacket packet, TimeSpan captureTime)
    {
        if (packet.IsEmpty) throw new ArgumentException("The video packet is empty.", nameof(packet));

        lock (sync)
        {
            if (completed || !timeline.TryPlaceVideo(captureTime, UtcNow(), out TimeSpan time)) return;

            pictureNumber++;
            if (packet.IsKeyFrame)
            {
                keyFrameWanted = false;
                lastKeyPicture = pictureNumber;
            }

            if (viewers.Count == 0) return;

            Distribute(MediaPacket.Video(packet.Data, time, packet.IsKeyFrame, pictureNumber));
        }
    }

    /// <summary>
    /// Sends one Opus packet to every viewer. Packets must be written in order. Does nothing after
    /// <see cref="Complete" />.
    /// </summary>
    /// <param name="opusPacket">The packet. Its bytes are not copied and must not change afterwards.</param>
    /// <param name="captureTime">
    /// When the packet's first sample was captured, on the same clock as the video. <see cref="SampleClock" /> works
    /// it out from the encoder's sample position; the encoder's warm-up (pre-skip) is accounted for here.
    /// </param>
    /// <exception cref="InvalidOperationException">The stream was created without <see cref="LiveStreamOptions.OpusHeader" />.</exception>
    /// <exception cref="ArgumentException">The bytes are not an Opus packet.</exception>
    public void WriteAudio(ReadOnlyMemory<byte> opusPacket, TimeSpan captureTime)
    {
        if (!options.HasAudio) throw new InvalidOperationException("This stream has no sound: LiveStreamOptions.OpusHeader was empty.");
        if (!OpusPacketLength.TryRead(opusPacket.Span, out int samples))
            throw new ArgumentException("The bytes are not an Opus packet.", nameof(opusPacket));

        lock (sync)
        {
            if (completed) return;
            if (!timeline.TryPlaceAudio(captureTime + audioOffset, samples, UtcNow(), out TimeSpan time, out long position, out bool followsGap)) return;
            if (viewers.Count == 0) return;

            Distribute(MediaPacket.Audio(opusPacket, time, position, followsGap));
        }
    }

    /// <summary>
    /// Whether the next picture should be encoded as a key frame, because a viewer is waiting for one. Asking takes
    /// the request away; pass the answer straight to the encoder. Requests are merged, and granted at most once per
    /// <see cref="LiveStreamOptions.MinKeyFrameRequestInterval" />.
    /// </summary>
    /// <returns>True when a key frame is wanted now.</returns>
    public bool TakeKeyFrameRequest()
    {
        lock (sync)
        {
            if (!keyFrameWanted) return false;

            TimeSpan now = Now();
            if (keyFrameAsked && now - keyFrameAskedAt < options.MinKeyFrameRequestInterval) return false;
            keyFrameWanted = false;
            keyFrameAsked = true;
            keyFrameAskedAt = now;
            return true;
        }
    }

    /// <summary>
    /// Asks for a key frame, as if a viewer had joined. The next <see cref="TakeKeyFrameRequest" /> that the interval
    /// allows returns true, unless a key frame is written before.
    /// </summary>
    public void RequestKeyFrame()
    {
        lock (sync) keyFrameWanted = true;
    }

    /// <summary>
    /// Sends the stream as live WebM to a stream of the application's own, for example the response body of its own
    /// web server (content type <c>video/webm</c>). The destination counts as a viewer from now on, and has the same
    /// rights: it starts at the next key frame, and skips ahead when it is too slow.
    /// </summary>
    /// <param name="destination">Where to write. It is flushed after every write, and not closed.</param>
    /// <param name="cancellationToken">Ends the viewer.</param>
    /// <returns>A task that ends when the stream is completed or the viewer is disconnected.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="destination" /> is null.</exception>
    /// <exception cref="InvalidOperationException">The stream has already been completed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken" /> was cancelled.</exception>
    /// <exception cref="TimeoutException">
    /// The destination accepted nothing for <see cref="LiveStreamOptions.ViewerTimeout" />.
    /// </exception>
    public Task WriteWebMAsync(Stream destination, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(destination);
        cancellationToken.ThrowIfCancellationRequested();
        return ServeWebMAsync(destination, new StreamViewer(ViewerTransport.ApplicationStream, null, null), cancellationToken);
    }

    /// <summary>
    /// Ends the stream in an orderly way: nothing more is accepted, viewers get what is still queued for them, and
    /// then their connections close. Returns at once. Calling it again does nothing.
    /// </summary>
    public void Complete()
    {
        StreamViewer[] ending;
        lock (sync)
        {
            if (completed) return;
            ReleaseInterleaved(flush: true);
            completed = true;
            ending = viewers.ToArray();
        }

        interleaveTimer.Dispose();
        foreach (StreamViewer viewer in ending) viewer.End(discard: false, options.ViewerTimeout);
    }

    /// <summary>The same as <see cref="Complete" />.</summary>
    public void Dispose() => Complete();

    internal async Task ServeWebMAsync(Stream destination, StreamViewer viewer, CancellationToken cancellationToken)
    {
        ViewerQueue<WebMBlock> queue = JoinWebM(viewer);
        if (queue == null) throw new InvalidOperationException("The stream has been completed; nothing more can be watched.");

        try
        {
            // The caller may be the application's own thread; from here on the work is the thread pool's.
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            Announce(viewer);
            using ViewerOutput output = new ViewerOutput(destination, viewer, options.ViewerTimeout, cancellationToken);
            await WebMViewerWriter.RunAsync(webMHeader, queue, output).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && viewer.IsEnding)
        {
            // Disconnected: the ordinary end of a viewer that did not finish in time.
        }
        finally
        {
            Leave(viewer);
        }
    }

    /// <summary>
    /// Adds a viewer that takes the packets as they are. Null when the stream has ended. The caller then calls
    /// <see cref="Announce" />, and in the end <see cref="Leave" />.
    /// </summary>
    internal ViewerQueue<MediaPacket> JoinPackets(StreamViewer viewer)
    {
        ViewerQueue<MediaPacket> queue = new ViewerQueue<MediaPacket>(viewer, options.MaxViewerBacklog);
        return Join(viewer, queue, () => packetQueues.Add(queue)) ? queue : null;
    }

    internal void Announce(StreamViewer viewer) => Raise(ViewerConnected, viewer);

    internal void Leave(StreamViewer viewer)
    {
        bool removed;
        lock (sync)
        {
            removed = viewers.Remove(viewer);
            webMQueues.RemoveAll(queue => queue.Viewer == viewer);
            packetQueues.RemoveAll(queue => queue.Viewer == viewer);
            if (webMQueues.Count == 0)
            {
                interleaver = null;
                blockMaker = null;
            }

            Volatile.Write(ref viewerCount, viewers.Count);
        }

        if (removed) Raise(ViewerDisconnected, viewer);
    }

    private ViewerQueue<WebMBlock> JoinWebM(StreamViewer viewer)
    {
        ViewerQueue<WebMBlock> queue = new ViewerQueue<WebMBlock>(viewer, options.MaxViewerBacklog);
        return Join(viewer, queue, () =>
        {
            webMQueues.Add(queue);
            interleaver ??= new Interleaver(InterleaveDelay());
            blockMaker ??= new WebMBlockMaker();
        }) ? queue : null;
    }

    private bool Join(StreamViewer viewer, IViewerQueue queue, Action add)
    {
        lock (sync)
        {
            if (completed) return false;
            add();
            viewers.Add(viewer);
            Volatile.Write(ref viewerCount, viewers.Count);
            keyFrameWanted = true;
        }

        viewer.Attach(queue);
        return true;
    }

    private void Distribute(MediaPacket packet)
    {
        foreach (ViewerQueue<MediaPacket> queue in packetQueues)
        {
            if (queue.Enqueue(packet)) WantKeyFrameAfter(packet);
        }

        if (webMQueues.Count == 0) return;
        interleaver.Add(packet, Now());
        ReleaseInterleaved(flush: false);
    }

    private void ReleaseInterleaved(bool flush)
    {
        if (interleaver == null) return;

        TimeSpan now = Now();
        while (interleaver.TryTake(now, flush, out MediaPacket packet, out TimeSpan floor))
        {
            WebMBlock block = blockMaker.Make(packet, floor);
            if (block == null)
            {
                WantKeyFrameAfter(packet);
                continue;
            }

            foreach (ViewerQueue<WebMBlock> queue in webMQueues)
            {
                if (queue.Enqueue(block)) WantKeyFrameAfter(packet);
            }
        }

        if (interleaver.IsEmpty || interleaveTimerSet) return;

        // Normally the next packet lets this one go. The timer is for the case that none comes.
        TimeSpan wait = interleaver.NextDeadline() - now;
        interleaveTimerSet = true;
        interleaveTimer.Change(wait < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : wait, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Asks again for the key frame a viewer is still waiting for at this packet, so that a request the encoder did
    /// not act on is not the last one. Unless a key frame is already on its way behind the packet.
    /// </summary>
    private void WantKeyFrameAfter(MediaPacket packet)
    {
        if (packet.IsVideo && packet.PictureNumber > lastKeyPicture) keyFrameWanted = true;
    }

    private void ReleaseHeldPackets()
    {
        lock (sync)
        {
            interleaveTimerSet = false;
            if (!completed) ReleaseInterleaved(flush: false);
        }
    }

    private void Raise(EventHandler<StreamViewerEventArgs> handlers, StreamViewer viewer)
    {
        if (handlers == null) return;

        StreamViewerEventArgs args = new StreamViewerEventArgs(viewer);
        foreach (EventHandler<StreamViewerEventArgs> handler in Delegate.EnumerateInvocationList(handlers))
        {
            try
            {
                handler(this, args);
            }
            catch (Exception)
            {
                // The application's problem must not become the viewer's, or the other handlers'.
            }
        }
    }

    private TimeSpan InterleaveDelay() => options.HasAudio ? options.InterleaveDelay + audioOffset.Duration() : TimeSpan.Zero;

    private TimeSpan Now() => timeProvider.GetElapsedTime(clockStart);

    private DateTime UtcNow() => timeProvider.GetUtcNow().UtcDateTime;
}
