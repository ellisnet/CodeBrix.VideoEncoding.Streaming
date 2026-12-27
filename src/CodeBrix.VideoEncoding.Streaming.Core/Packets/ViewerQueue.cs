using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CodeBrix.VideoEncoding.Streaming.Core.Packets;

/// <summary>
/// The packets waiting for one viewer. The writing side only ever adds, and never waits; the viewer's own task takes
/// them out. A viewer starts at a key frame, and one that falls too far behind starts again at the next one.
/// </summary>
internal sealed class ViewerQueue<T> : IViewerQueue
    where T : class, IStreamItem
{
    private readonly object sync = new object();
    private readonly Queue<T> items = new Queue<T>();
    private readonly SemaphoreSlim signal = new SemaphoreSlim(0, 1);
    private readonly TimeSpan maxBacklog;

    private bool waitingForKeyFrame = true;
    private bool completed;
    private TimeSpan startTime;

    public ViewerQueue(StreamViewer viewer, TimeSpan maxBacklog)
    {
        Viewer = viewer;
        this.maxBacklog = maxBacklog;
    }

    public StreamViewer Viewer { get; }

    /// <summary>Adds a packet, or drops it when the viewer cannot use it.</summary>
    /// <returns>True when the viewer is (still) waiting for a key frame.</returns>
    public bool Enqueue(T item)
    {
        lock (sync)
        {
            if (completed) return false;

            if (!waitingForKeyFrame && items.Count > 0 && item.Time - items.Peek().Time > maxBacklog)
            {
                items.Clear();
                waitingForKeyFrame = true;
                Viewer.AddSkip();
            }

            if (waitingForKeyFrame)
            {
                if (!item.IsVideoKeyFrame) return true;
                waitingForKeyFrame = false;
                startTime = item.Time;
            }
            else if (item.Time < startTime)
            {
                // Sound from before the picture this viewer starts with.
                return false;
            }

            items.Enqueue(item);
            if (signal.CurrentCount == 0) signal.Release();
            return false;
        }
    }

    public bool TryDequeue(out T item)
    {
        lock (sync) return items.TryDequeue(out item);
    }

    /// <summary>Waits for a packet. False means the queue has ended and is empty.</summary>
    public async ValueTask<bool> WaitAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            lock (sync)
            {
                if (items.Count > 0) return true;
                if (completed) return false;
            }

            await signal.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public void Complete(bool discard)
    {
        lock (sync)
        {
            completed = true;
            if (discard) items.Clear();
            if (signal.CurrentCount == 0) signal.Release();
        }
    }
}
