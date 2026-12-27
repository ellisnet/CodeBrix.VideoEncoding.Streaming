using System;
using System.Net;
using System.Threading;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>One connected viewer of a <see cref="LiveStream" />: who it is and how it is doing.</summary>
/// <remarks>Every member can be used from any thread, also after the viewer has left.</remarks>
public sealed class StreamViewer
{
    private static long lastId;

    private readonly object sync = new object();
    private readonly CancellationTokenSource lifetime = new CancellationTokenSource();

    private IViewerQueue queue;
    private bool ending;
    private bool discardWhenEnding;
    private long bytesSent;
    private int skipCount;

    internal StreamViewer(ViewerTransport transport, IPEndPoint remoteEndPoint, string path)
    {
        Id = Interlocked.Increment(ref lastId);
        Transport = transport;
        RemoteEndPoint = remoteEndPoint;
        Path = path;
        ConnectedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>A number no other viewer in this process has had.</summary>
    public long Id { get; }

    /// <summary>How the packets reach this viewer.</summary>
    public ViewerTransport Transport { get; }

    /// <summary>
    /// The address the viewer connected from (a proxy's own address when there is a proxy in front), or null for a
    /// viewer of <see cref="LiveStream.WriteWebMAsync" />.
    /// </summary>
    public IPEndPoint RemoteEndPoint { get; }

    /// <summary>The server path the viewer asked for, or null for a viewer of <see cref="LiveStream.WriteWebMAsync" />.</summary>
    public string Path { get; }

    /// <summary>True when the viewer's connection is encrypted (<c>https://</c> or <c>rtsps://</c>).</summary>
    public bool IsSecure { get; internal init; }

    /// <summary>
    /// What the application's <see cref="ILiveServerHandler" /> gave with its answer, for example who the viewer is; null
    /// when it gave nothing.
    /// </summary>
    public object Tag { get; internal init; }

    /// <summary>When the viewer joined.</summary>
    public DateTimeOffset ConnectedAt { get; }

    /// <summary>The bytes handed to the network for this viewer so far, container and packet headers included.</summary>
    public long BytesSent => Interlocked.Read(ref bytesSent);

    /// <summary>
    /// How often this viewer fell more than <see cref="LiveStreamOptions.MaxViewerBacklog" /> behind and was moved on
    /// to a later key frame. A number that keeps growing means its connection is too slow for the bitrate.
    /// </summary>
    public int SkipCount => Volatile.Read(ref skipCount);

    internal CancellationToken Token => lifetime.Token;

    internal bool IsEnding
    {
        get
        {
            lock (sync) return ending;
        }
    }

    /// <summary>
    /// Ends this viewer's connection. Returns at once; <see cref="LiveStream.ViewerDisconnected" /> follows when it
    /// has closed.
    /// </summary>
    public void Disconnect() => End(discard: true, ServerLimits.EndGrace);

    /// <inheritdoc />
    public override string ToString() => $"#{Id} {Transport} {(RemoteEndPoint == null ? "(application)" : RemoteEndPoint.ToString())}";

    internal void AddBytesSent(long count) => Interlocked.Add(ref bytesSent, count);

    internal void AddSkip() => Interlocked.Increment(ref skipCount);

    internal void Attach(IViewerQueue viewerQueue)
    {
        bool end;
        bool discard;
        lock (sync)
        {
            queue = viewerQueue;
            end = ending;
            discard = discardWhenEnding;
        }

        if (end) viewerQueue.Complete(discard);
    }

    /// <summary>
    /// Lets the viewer's sending task finish: after what is queued, or (discard) after what is being sent now. When
    /// that takes longer than the grace time it is cut off.
    /// </summary>
    internal void End(bool discard, TimeSpan grace)
    {
        IViewerQueue attached;
        lock (sync)
        {
            ending = true;
            discardWhenEnding |= discard;
            attached = queue;
        }

        attached?.Complete(discard);

        // The timer, not this thread, runs whatever the cancellation sets off. The source is never disposed, so a
        // late End cannot fail; without a pending timer there is nothing in it to release.
        lifetime.CancelAfter(grace);
    }
}
