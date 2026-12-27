using System;
using System.Net;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core.Servers;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>
/// Serves <see cref="LiveStream" />s as live WebM over HTTP. Viewers open <c>http://host:port/path</c> in VLC, a web
/// browser that plays WebM, or another player.
/// </summary>
/// <remarks>
/// It uses plain sockets and needs no administrator rights or web framework. All members can be used from any thread.
/// The server never disposes the streams it serves.
/// </remarks>
public sealed class HttpLiveServer : IDisposable, IAsyncDisposable
{
    private readonly HttpServerHost host;

    /// <summary>Creates a server; <see cref="Start" /> makes it listen.</summary>
    /// <param name="options">
    /// Where to listen and whom to let in, or null for the defaults: this computer only, port 8080, no log-in.
    /// </param>
    /// <exception cref="ArgumentException">An option is out of range; the message names it.</exception>
    public HttpLiveServer(LiveServerOptions options = null)
    {
        host = new HttpServerHost(options, null);
    }

    /// <summary>
    /// Creates a server that asks the application about every request, instead of offering a fixed list of streams.
    /// </summary>
    /// <param name="handler">Decides who gets what.</param>
    /// <param name="options">
    /// Where to listen, or null for the defaults: this computer only, port 8080. The log-in and access options must stay
    /// unset: that is the handler's task.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="handler" /> is null.</exception>
    /// <exception cref="ArgumentException">An option is out of range; the message names it.</exception>
    public HttpLiveServer(ILiveServerHandler handler, LiveServerOptions options = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        host = new HttpServerHost(options, handler);
    }

    /// <summary>True from <see cref="Start" /> until <see cref="StopAsync" /> or <see cref="Dispose" />.</summary>
    public bool IsRunning => host.IsRunning;

    /// <summary>The address and the actual port the server listens on, or null while it does not run.</summary>
    public IPEndPoint LocalEndPoint => host.LocalEndPoint;

    /// <summary>Offers a stream at a path. Possible before and after <see cref="Start" />.</summary>
    /// <param name="path">The path, with or without its leading slash, for example "/webcam". Upper and lower case differ.</param>
    /// <param name="stream">The stream. It may be offered at several paths and by several servers.</param>
    /// <exception cref="ArgumentException">The path is empty, malformed or already in use.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream" /> is null.</exception>
    /// <exception cref="InvalidOperationException">The server was created with a handler, which finds the streams itself.</exception>
    public void AddStream(string path, LiveStream stream) => host.AddStream(path, stream);

    /// <summary>
    /// Stops offering the stream at a path and disconnects who is watching it there. The stream itself goes on.
    /// </summary>
    /// <param name="path">The path given to <see cref="AddStream" />.</param>
    /// <returns>False when there was no stream at the path.</returns>
    public bool RemoveStream(string path) => host.RemoveStream(path);

    /// <summary>Starts listening. A server that has been stopped can be started again.</summary>
    /// <exception cref="InvalidOperationException">The server is already running.</exception>
    /// <exception cref="System.Net.Sockets.SocketException">The address or port cannot be used, for example because another program uses it.</exception>
    /// <exception cref="ObjectDisposedException">The server has been disposed.</exception>
    public void Start() => host.Start();

    /// <summary>
    /// Stops listening, lets the viewers' connections finish what they are sending, and closes them. A viewer that
    /// does not keep up is cut off after a few seconds.
    /// </summary>
    /// <returns>A task that ends when every connection has closed.</returns>
    public Task StopAsync() => host.StopAsync();

    /// <summary>
    /// Stops listening and cuts all connections, without waiting for them. Prefer <see cref="StopAsync" /> or
    /// <see cref="DisposeAsync" /> for an orderly end.
    /// </summary>
    public void Dispose() => host.Dispose();

    /// <summary>Stops the server as <see cref="StopAsync" /> does, for good.</summary>
    /// <returns>A task that ends when every connection has closed.</returns>
    public async ValueTask DisposeAsync()
    {
        await host.StopAsync().ConfigureAwait(false);
        host.Dispose();
    }
}
