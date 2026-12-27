using System;
using System.Threading;

namespace CodeBrix.VideoEncoding.Streaming.Overlay;

/// <summary>
/// Calls an application's drawing callback on a thread of its own. Always the same thread, because some drawing
/// libraries tie what they create to it.
/// </summary>
/// <remarks>
/// Only the newest wanted time is remembered. A callback that takes longer than a picture therefore skips times; it
/// never has a queue to work off.
/// </remarks>
internal sealed class OverlayAnimator
{
    private readonly object sync = new object();
    private readonly OverlayLayer layer;
    private readonly OverlayDraw draw;
    private readonly int width;
    private readonly int height;
    private readonly Thread thread;

    private TimeSpan wantedTime;
    private bool isWanted;
    private bool isStopping;

    public OverlayAnimator(OverlayLayer layer, int width, int height, OverlayDraw draw)
    {
        this.layer = layer;
        this.width = width;
        this.height = height;
        this.draw = draw;
        thread = new Thread(Run) { IsBackground = true, Name = "CodeBrix overlay drawing" };
        thread.Start();
    }

    /// <summary>Asks for a frame. Never waits for one.</summary>
    public void Request(TimeSpan streamTime)
    {
        lock (sync)
        {
            wantedTime = streamTime;
            isWanted = true;
            Monitor.Pulse(sync);
        }
    }

    /// <summary>
    /// Ends the thread. A callback that is running is waited for, so that the application may dispose of what it
    /// draws with; unless it is the callback itself that asks.
    /// </summary>
    public void Stop()
    {
        lock (sync)
        {
            isStopping = true;
            Monitor.Pulse(sync);
        }

        if (Thread.CurrentThread != thread) thread.Join();
    }

    private void Run()
    {
        byte[] rgba = new byte[width * height * 4];
        while (true)
        {
            TimeSpan time;
            lock (sync)
            {
                while (!isWanted && !isStopping) Monitor.Wait(sync);
                if (isStopping) return;
                isWanted = false;
                time = wantedTime;
            }

            try
            {
                rgba.AsSpan().Clear();
                draw(rgba, width, height, time);
                layer.FinishFrame(this, rgba, width, height);
            }
            catch (Exception exception)
            {
                // The last finished frame stays, and the next picture asks again.
                layer.ReportFailure(this, new OverlayDrawFailedEventArgs(exception, time));
            }
        }
    }
}
