using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace CodeBrix.VideoEncoding.Streaming.Core.Servers;

/// <summary>
/// What both servers have in common: the paths, the listening socket, the connections and the limits on them.
/// </summary>
internal abstract class LiveServerHost
{
    private readonly object sync = new object();
    private readonly int defaultPort;
    private readonly Dictionary<string, StreamRegistration> streams = new Dictionary<string, StreamRegistration>(StringComparer.Ordinal);
    private readonly HashSet<ClientConnection> connections = new HashSet<ClientConnection>();
    private readonly Dictionary<IPAddress, int> pendingByAddress = new Dictionary<IPAddress, int>();

    // A server for many viewers must also cope with many that come at the same moment.
    private readonly int maxPending;
    private readonly int maxPendingPerAddress;

    private Run current;
    private int pending;
    private int viewers;
    private bool disposed;

    protected LiveServerHost(LiveServerOptions options, ILiveServerHandler handler, int defaultPort)
    {
        Options = (options ?? new LiveServerOptions()).CheckedCopy();
        Handler = handler;
        this.defaultPort = defaultPort;
        if (handler != null && (Options.RequiresLogin || Options.AllowConnection != null))
            throw new ArgumentException("With a handler, the handler checks who may do what. Leave UserName, Password and AllowConnection unset.", nameof(options));
        maxPending = Math.Max(ServerLimits.MaxPendingConnections, Options.MaxViewers / 4);
        maxPendingPerAddress = Math.Max(ServerLimits.MaxPendingPerAddress, Options.MaxViewers / 16);
        if (Options.RequiresLogin) Credentials = new Credentials(Options.UserName, Options.Password, Options.Realm);
    }

    public LiveServerOptions Options { get; }

    /// <summary>Decides about every request, or null when the paths and options here do.</summary>
    public ILiveServerHandler Handler { get; }

    /// <summary>Null when no log-in is needed, or the handler asks for it.</summary>
    public Credentials Credentials { get; }

    public bool IsRunning
    {
        get
        {
            lock (sync) return current != null && current.Stopped == null;
        }
    }

    public IPEndPoint LocalEndPoint
    {
        get
        {
            lock (sync) return current == null || current.Stopped != null ? null : current.LocalEndPoint;
        }
    }

    public void AddStream(string path, LiveStream stream)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(stream);
        if (Handler != null) throw new InvalidOperationException("The server was created with a handler, which finds the streams itself.");
        if (path.Contains('?') || path.Contains('#') || path.Any(char.IsControl))
            throw new ArgumentException("A path cannot contain a question mark, a number sign or a control character.", nameof(path));

        string normalized = RequestHead.NormalizePath(path);
        lock (sync)
        {
            if (!streams.TryAdd(normalized, new StreamRegistration(normalized, stream)))
                throw new ArgumentException($"There is already a stream at '{normalized}'.", nameof(path));
        }
    }

    public bool RemoveStream(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ClientConnection[] open;
        lock (sync)
        {
            if (!streams.Remove(RequestHead.NormalizePath(path), out StreamRegistration registration)) return false;
            registration.IsRemoved = true;
            open = connections.ToArray();
        }

        foreach (ClientConnection connection in open) connection.EndIfRemoved();
        return true;
    }

    /// <summary>The stream at a path, or null when there is none that can still be watched.</summary>
    public StreamRegistration Find(string path)
    {
        if (path == null) return null;
        lock (sync)
        {
            return streams.TryGetValue(path, out StreamRegistration registration) && !registration.Stream.IsCompleted ? registration : null;
        }
    }

    /// <summary>Asks the application whether a client may watch.</summary>
    public bool IsAllowed(ClientConnection connection, string path, RequestHead request)
    {
        if (Options.AllowConnection == null) return true;
        try
        {
            return Options.AllowConnection(new StreamAccessRequest(connection.RemoteEndPoint, path, request.Query, request["User-Agent"]));
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Takes one of the places for viewers. False when the server is full.</summary>
    public bool TryTakeViewerPlace(ClientConnection connection)
    {
        lock (sync)
        {
            if (connection.Role == ConnectionRole.Viewer) return true;
            if (viewers >= Options.MaxViewers) return false;
            viewers++;
            connection.Role = ConnectionRole.Viewer;
            RemovePending(connection);
            return true;
        }
    }

    /// <summary>Counts a connection no longer among those of which nothing is known. The handler limits publishers.</summary>
    public void MakePublisher(ClientConnection connection)
    {
        lock (sync)
        {
            if (connection.Role != ConnectionRole.Pending) return;
            connection.Role = ConnectionRole.Publisher;
            RemovePending(connection);
        }
    }

    public void Start()
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (current != null) throw new InvalidOperationException("The server is already running, or has not finished stopping.");

            IPAddress address = Options.ListenAddress;
            Socket listener = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                if (address.Equals(IPAddress.IPv6Any)) listener.DualMode = true;
                listener.Bind(new IPEndPoint(address, Options.Port ?? defaultPort));
                listener.Listen(512);
                OnStarting();
            }
            catch
            {
                listener.Dispose();
                throw;
            }

            Run run = new Run(listener);
            current = run;
            run.Accepting = Task.Run(() => AcceptAsync(run));
            run.Watching = Task.Run(() => WatchAsync(run));
        }
    }

    public Task StopAsync()
    {
        lock (sync)
        {
            Run run = current;
            if (run == null) return Task.CompletedTask;
            run.Stopped ??= StopAsync(run, connections.ToArray(), abort: false);
            return run.Stopped;
        }
    }

    /// <summary>Closes everything without waiting for it.</summary>
    public void Dispose()
    {
        lock (sync)
        {
            disposed = true;
            if (current == null) return;
            current.Stopped ??= StopAsync(current, connections.ToArray(), abort: true);
            foreach (ClientConnection connection in connections) connection.Abort();
        }
    }

    protected abstract ClientConnection CreateConnection(Socket socket);

    /// <summary>Opens what the server needs besides its listening socket.</summary>
    protected virtual void OnStarting()
    {
    }

    /// <summary>Closes what <see cref="OnStarting" /> opened, after the last connection has ended.</summary>
    protected virtual void OnStopped()
    {
    }

    // Called with the lock held: everything up to the first await happens before the lock is released.
    private async Task StopAsync(Run run, ClientConnection[] open, bool abort)
    {
        run.Source.CancelAfter(TimeSpan.Zero);
        run.Listener.Dispose();
        foreach (ClientConnection connection in open)
        {
            if (abort) connection.Abort();
            else connection.End();
        }

        Task all = Task.WhenAll(open.Select(connection => connection.Completion).Append(run.Accepting).Append(run.Watching));
        try
        {
            await all.WaitAsync(ServerLimits.EndGrace + ServerLimits.CloseGrace + ServerLimits.CloseGrace).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            foreach (ClientConnection connection in open) connection.Abort();
            try
            {
                await all.WaitAsync(ServerLimits.StopTimeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // An application's event handler has not returned. Its connection ends when it does.
            }
        }

        OnStopped();
        lock (sync) current = null;
    }

    private async Task AcceptAsync(Run run)
    {
        CancellationToken token = run.Source.Token;
        while (!token.IsCancellationRequested)
        {
            Socket socket;
            try
            {
                socket = await run.Listener.AcceptAsync(token).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                // A client that gave up, or no sockets left for the moment: neither may end the server.
                await Task.Delay(50, CancellationToken.None).ConfigureAwait(false);
                continue;
            }

            if (!TryAdd(run, socket)) socket.Dispose();
        }
    }

    private bool TryAdd(Run run, Socket socket)
    {
        ClientConnection connection;
        try
        {
            connection = CreateConnection(socket);
        }
        catch (Exception failure) when (failure is SocketException or ObjectDisposedException or System.IO.IOException)
        {
            // The client has gone again already.
            return false;
        }

        lock (sync)
        {
            IPAddress address = connection.RemoteEndPoint.Address;
            int fromAddress = pendingByAddress.GetValueOrDefault(address);
            if (current != run || run.Stopped != null
                || pending >= maxPending || fromAddress >= maxPendingPerAddress)
            {
                return false;
            }

            pending++;
            pendingByAddress[address] = fromAddress + 1;
            connections.Add(connection);
            connection.Completion = Task.Run(async () =>
            {
                await connection.RunAsync().ConfigureAwait(false);
                Remove(connection);
            });
            return true;
        }
    }

    private void Remove(ClientConnection connection)
    {
        lock (sync)
        {
            connections.Remove(connection);
            if (connection.Role == ConnectionRole.Viewer) viewers--;
            else if (connection.Role == ConnectionRole.Pending) RemovePending(connection);
        }
    }

    private void RemovePending(ClientConnection connection)
    {
        pending--;
        IPAddress address = connection.RemoteEndPoint.Address;
        int left = pendingByAddress.GetValueOrDefault(address) - 1;
        if (left > 0) pendingByAddress[address] = left;
        else pendingByAddress.Remove(address);
    }

    private async Task WatchAsync(Run run)
    {
        TimeSpan shortest = Options.RequestTimeout < Options.SessionTimeout ? Options.RequestTimeout : Options.SessionTimeout;
        using PeriodicTimer timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Clamp(shortest.TotalMilliseconds / 4, 20, 1000)));
        try
        {
            while (await timer.WaitForNextTickAsync(run.Source.Token).ConfigureAwait(false))
            {
                ClientConnection[] open;
                lock (sync) open = connections.ToArray();
                foreach (ClientConnection connection in open) connection.CheckDeadline(Environment.TickCount64);
            }
        }
        catch (OperationCanceledException)
        {
            // The server has stopped.
        }
    }

    /// <summary>The time from Start to the end of StopAsync.</summary>
    private sealed class Run
    {
        public Run(Socket listener)
        {
            Listener = listener;
            LocalEndPoint = (IPEndPoint)listener.LocalEndPoint;
        }

        public Socket Listener { get; }

        public IPEndPoint LocalEndPoint { get; }

        public CancellationTokenSource Source { get; } = new CancellationTokenSource();

        public Task Accepting { get; set; }

        public Task Watching { get; set; }

        /// <summary>Set when stopping begins; ends when everything has closed.</summary>
        public Task Stopped { get; set; }
    }
}
