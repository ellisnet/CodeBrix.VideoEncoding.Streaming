using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core.Client;
using CodeBrix.VideoEncoding.Streaming.Core.Rtp;
using CodeBrix.VideoEncoding.Streaming.Core.Servers;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>
/// Sends a <see cref="LiveStream" /> to an RTSP server that passes it on, such as a media relay. This computer then sends
/// the stream once, however many people watch it there, and need not be reachable from outside.
/// </summary>
/// <remarks>
/// <para>
/// To the stream, the server is one more viewer (<see cref="ViewerTransport.RtspPublish" />) while the connection lasts.
/// It starts at a key frame, skips ahead when the connection is too slow, and never holds up the encoder. The same stream
/// can be served locally and published to several servers at once.
/// </para>
/// <para>
/// The people watching there join at the server, which cannot ask for a key frame. They wait for the next regular one, so
/// let the encoder make one at least every 2 to 4 seconds.
/// </para>
/// <para>All members can be used from any thread. The publisher never disposes the stream.</para>
/// </remarks>
public sealed class RtspPublisher : IDisposable, IAsyncDisposable
{
    // A connection that has lasted this long was a good one; the next failure is a new matter.
    private static readonly TimeSpan GoodConnection = TimeSpan.FromSeconds(10);

    private readonly object sync = new object();
    private readonly LiveStream stream;
    private readonly RtspAddress address;
    private readonly RtspPublisherOptions options;

    private CancellationTokenSource stop;
    private Task running = Task.CompletedTask;
    private RtspPublisherState state;
    private RtspConnectionException lastError;
    private IReadOnlyList<string> viewerAddresses = [];
    private bool disposed;

    /// <summary>Creates a publisher; <see cref="Start" /> makes it connect.</summary>
    /// <param name="stream">The stream to send: VP8 video, with or without mono or stereo Opus sound.</param>
    /// <param name="address">
    /// The address, for example <c>rtsp://relay.example.com:8554/webcam</c>, or <c>rtsps://</c> for an encrypted
    /// connection. Without a port, 554 and 322 are used. A user name and password may be part of it.
    /// </param>
    /// <param name="options">How to log in, send and reconnect, or null for the defaults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stream" /> or <paramref name="address" /> is null.</exception>
    /// <exception cref="ArgumentException">The address or an option cannot be used; the message says why.</exception>
    /// <exception cref="NotSupportedException">The stream's video is not VP8, or its sound has more than two channels.</exception>
    public RtspPublisher(LiveStream stream, string address, RtspPublisherOptions options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        RtpSupport.Check(stream.Options);
        this.stream = stream;
        this.address = RtspAddress.Parse(address);
        this.options = (options ?? new RtspPublisherOptions()).CheckedCopy();
        if (this.address.IsSecure && this.options.UseUdp)
            throw new ArgumentException("With rtsps:// the media has to stay inside the encrypted connection. Switch UseUdp off.", nameof(options));
        if (this.options.ViewerAccess != null && !this.options.ViewerAccess.IsAnonymous && !this.address.IsSecure && !this.options.AllowUnencryptedViewerPassword)
            throw new ArgumentException("The viewers' password would travel readably. Use rtsps://, or set AllowUnencryptedViewerPassword.", nameof(options));
    }

    /// <summary>
    /// <see cref="State" /> has changed. Raised on a background thread, never under a lock; an exception from a handler is
    /// ignored. Do not wait for <see cref="StopAsync" /> in a handler: it waits for the handler.
    /// </summary>
    public event EventHandler StateChanged;

    /// <summary>What the publisher is doing now.</summary>
    public RtspPublisherState State
    {
        get
        {
            lock (sync) return state;
        }
    }

    /// <summary>Why the last attempt failed or the last connection was lost; null once the server takes the stream.</summary>
    public RtspConnectionException LastError
    {
        get
        {
            lock (sync) return lastError;
        }
    }

    /// <summary>The address the stream is sent to, without a user name, a password and what followed a question mark: safe to show.</summary>
    public string Address => address.SafeUrl;

    /// <summary>
    /// Where to watch the stream, as the server said when it took it: complete addresses to show to the user, the best one
    /// first. When viewers need a password, <c>{password}</c> stands in its place. Empty until the state is
    /// <see cref="RtspPublisherState.Publishing" />, and when the server does not tell; servers that have not been made
    /// with these libraries do not.
    /// </summary>
    public IReadOnlyList<string> ViewerAddresses
    {
        get
        {
            lock (sync) return viewerAddresses;
        }
    }

    /// <summary>
    /// Connects in the background, and again whenever the connection is lost. A publisher that has stopped or failed can
    /// be started again.
    /// </summary>
    /// <exception cref="InvalidOperationException">The publisher is already running.</exception>
    /// <exception cref="ObjectDisposedException">The publisher has been disposed.</exception>
    public void Start()
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!running.IsCompleted) throw new InvalidOperationException("The publisher is already running.");
            stop = new CancellationTokenSource();
            CancellationToken token = stop.Token;
            running = Task.Run(() => RunAsync(token));
        }
    }

    /// <summary>Tells the server that the stream ends, and closes the connection.</summary>
    /// <returns>A task that ends when the connection has closed, which takes a few seconds at most.</returns>
    public Task StopAsync()
    {
        lock (sync)
        {
            stop?.CancelAfter(TimeSpan.Zero);
            return running;
        }
    }

    /// <summary>
    /// Stops for good without waiting for the connection to close. Prefer <see cref="DisposeAsync" /> when the program is
    /// about to end.
    /// </summary>
    public void Dispose()
    {
        lock (sync) disposed = true;
        _ = StopAsync();
    }

    /// <summary>Stops for good, as <see cref="StopAsync" /> does.</summary>
    /// <returns>A task that ends when the connection has closed.</returns>
    public async ValueTask DisposeAsync()
    {
        lock (sync) disposed = true;
        await StopAsync().ConfigureAwait(false);
    }

    private async Task RunAsync(CancellationToken stopToken)
    {
        TimeSpan delay = Shorter(options.ReconnectDelay, options.MaxReconnectDelay);
        while (!stopToken.IsCancellationRequested && !stream.IsCompleted)
        {
            Change(RtspPublisherState.Connecting, LastError);
            long started = Stopwatch.GetTimestamp();
            RtspConnectionException failure = await TryPublishAsync(stopToken).ConfigureAwait(false);
            if (stopToken.IsCancellationRequested || stream.IsCompleted) break;

            if (failure.IsLoginRefused || !options.AutoReconnect)
            {
                Change(RtspPublisherState.Failed, failure);
                return;
            }

            if (State == RtspPublisherState.Publishing && Stopwatch.GetElapsedTime(started) >= GoodConnection)
                delay = Shorter(options.ReconnectDelay, options.MaxReconnectDelay);
            Change(RtspPublisherState.Waiting, failure);
            await Task.Delay(delay, stopToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            delay = Shorter(delay * 2, options.MaxReconnectDelay);
        }

        Change(RtspPublisherState.Stopped, LastError);
    }

    /// <summary>Makes one connection and uses it as long as it lasts. Returns why it ended.</summary>
    private async Task<RtspConnectionException> TryPublishAsync(CancellationToken stopToken)
    {
        await using PublishConnection connection = new PublishConnection(stream, address, options);
        try
        {
            await connection.ConnectAsync(stopToken).ConfigureAwait(false);
            lock (sync) viewerAddresses = connection.ViewerAddresses;
            Change(RtspPublisherState.Publishing, null);
            await connection.PublishAsync(stopToken).ConfigureAwait(false);
            return new RtspConnectionException("The application has disconnected the server.");
        }
        catch (Exception failure)
        {
            return ConnectionFailure.Explain(failure, address, "Publishing");
        }
    }

    private void Change(RtspPublisherState newState, RtspConnectionException error)
    {
        lock (sync)
        {
            lastError = error;
            if (state == newState) return;
            state = newState;
        }

        EventHandler handlers = StateChanged;
        if (handlers == null) return;
        foreach (EventHandler handler in Delegate.EnumerateInvocationList(handlers))
        {
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch (Exception)
            {
                // The application's problem must not end the connection.
            }
        }
    }

    private static TimeSpan Shorter(TimeSpan first, TimeSpan second) => first < second ? first : second;
}
