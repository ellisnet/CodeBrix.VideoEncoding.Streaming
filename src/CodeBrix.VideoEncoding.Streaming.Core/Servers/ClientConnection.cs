using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace CodeBrix.VideoEncoding.Streaming.Core.Servers;

/// <summary>One accepted TCP connection: its lifetime, its time limit, and the viewer it has become, if any.</summary>
internal abstract class ClientConnection
{
    private readonly object sync = new object();
    private readonly CancellationTokenSource lifetime = new CancellationTokenSource();

    private StreamRegistration registration;
    private StreamViewer viewer;
    private long deadline = long.MaxValue;

    protected ClientConnection(LiveServerHost host, Socket socket)
    {
        Host = host;
        Socket = socket;
        socket.NoDelay = true;
        socket.SendBufferSize = ServerLimits.SendBufferSize;
        PeerAddress = ((IPEndPoint)socket.RemoteEndPoint).Address;
        RemoteEndPoint = WithoutMapping((IPEndPoint)socket.RemoteEndPoint);
        LocalEndPoint = WithoutMapping((IPEndPoint)socket.LocalEndPoint);
        Stream = new NetworkStream(socket, ownsSocket: true);
    }

    /// <summary>The client, with an IPv4 address shown as one even when it came in through an IPv6 socket.</summary>
    public IPEndPoint RemoteEndPoint { get; }

    /// <summary>What the host counts this connection as. Protected by the host's lock.</summary>
    public ConnectionRole Role { get; set; }

    /// <summary>Ends when the connection has closed. Set by the host.</summary>
    public Task Completion { get; set; } = Task.CompletedTask;

    protected LiveServerHost Host { get; }

    protected Socket Socket { get; }

    /// <summary>True when the connection is encrypted.</summary>
    protected bool IsSecure => Host.Options.Certificate != null;

    /// <summary>What the client sends and gets, on the inside of the encryption if there is one.</summary>
    protected Stream Stream { get; private set; }

    protected ConnectionReader Reader { get; private set; }

    /// <summary>What an encrypted connection says it carries, or null when players do not ask.</summary>
    protected virtual SslApplicationProtocol? ApplicationProtocol => null;

    /// <summary>The client's address in the form its own socket family uses.</summary>
    protected IPAddress PeerAddress { get; }

    protected IPEndPoint LocalEndPoint { get; }

    /// <summary>Cancelled when the connection must close now.</summary>
    protected CancellationToken Token => lifetime.Token;

    /// <summary>Serves the client until it, the stream or the server has finished. Never throws.</summary>
    public async Task RunAsync()
    {
        try
        {
            if (IsSecure) await EncryptAsync().ConfigureAwait(false);
            Reader = new ConnectionReader(Stream);
            await ServeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Whatever a client, its network or an application's callback did ends this connection only.
        }
        finally
        {
            await Stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Ends the connection in an orderly way if it is watching, and at once if it is not.</summary>
    public void End()
    {
        StreamViewer current;
        lock (sync) current = viewer;

        if (current == null) Abort();
        else current.End(discard: true, ServerLimits.EndGrace);
    }

    /// <summary>Ends the connection if it uses a registration that has been removed.</summary>
    public void EndIfRemoved()
    {
        bool isRemoved;
        lock (sync) isRemoved = registration != null && registration.IsRemoved;
        if (isRemoved) End();
    }

    /// <summary>Closes the connection now, on another thread.</summary>
    public void Abort() => lifetime.CancelAfter(TimeSpan.Zero);

    /// <summary>Closes the connection when its time is over. Called regularly by the host.</summary>
    public void CheckDeadline(long now)
    {
        if (now >= Volatile.Read(ref deadline)) Abort();
    }

    protected abstract Task ServeAsync();

    protected void SetDeadline(TimeSpan fromNow) =>
        Volatile.Write(ref deadline, Environment.TickCount64 + (long)fromNow.TotalMilliseconds);

    protected void ClearDeadline() => Volatile.Write(ref deadline, long.MaxValue);

    /// <summary>Remembers what this connection is about, so that removing the stream ends it.</summary>
    protected void Use(StreamRegistration streamRegistration, StreamViewer streamViewer)
    {
        lock (sync)
        {
            registration = streamRegistration;
            viewer = streamViewer;
        }

        // The stream may have been removed since it was looked up; then nobody else would end this connection.
        EndIfRemoved();
    }

    /// <summary>
    /// Tells the client that nothing more comes. Closing at once could make the client's system throw away the last
    /// data, so the client then gets a moment to close first; after it, the connection token is cancelled.
    /// </summary>
    protected async Task FinishSendingAsync()
    {
        lifetime.CancelAfter(ServerLimits.CloseGrace);
        try
        {
            if (Stream is SslStream secure) await secure.ShutdownAsync().WaitAsync(Token).ConfigureAwait(false);
            Socket.Shutdown(SocketShutdown.Send);
        }
        catch (Exception failure) when (failure is SocketException or ObjectDisposedException or IOException or InvalidOperationException or OperationCanceledException)
        {
            // Already closed from the other side.
        }
    }

    /// <summary>Reads and ignores what the client sends until it closes, sends too much, or the token is cancelled.</summary>
    protected async Task IgnoreInputAsync()
    {
        byte[] ignored = new byte[1024];
        int total = 0;
        try
        {
            while (total <= ServerLimits.MaxInputAfterRequest)
            {
                int read = await Stream.ReadAsync(ignored, Token).ConfigureAwait(false);
                if (read == 0) return;
                total += read;
            }
        }
        catch (Exception)
        {
            // A connection that fails while its input is ignored has simply ended.
        }
    }

    private async Task EncryptAsync()
    {
        SetDeadline(Host.Options.RequestTimeout);
        SslServerAuthenticationOptions settings = new SslServerAuthenticationOptions
        {
            ServerCertificateContext = Host.Options.Certificate.Current(),
            ClientCertificateRequired = false
        };
        if (ApplicationProtocol != null) settings.ApplicationProtocols = [ApplicationProtocol.Value];

        SslStream secure = new SslStream(Stream);
        Stream = secure;
        await secure.AuthenticateAsServerAsync(settings, Token).ConfigureAwait(false);
    }

    private static IPEndPoint WithoutMapping(IPEndPoint endPoint) =>
        endPoint.Address.IsIPv4MappedToIPv6 ? new IPEndPoint(endPoint.Address.MapToIPv4(), endPoint.Port) : endPoint;
}
