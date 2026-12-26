using System.Net.Sockets;

namespace CodeBrix.VideoEncoding.Streaming.Servers;

/// <summary>The common server with HTTP connections.</summary>
internal sealed class HttpServerHost : LiveServerHost
{
    public const int DefaultPort = 8080;

    public HttpServerHost(LiveServerOptions options)
        : base(options, DefaultPort)
    {
    }

    protected override ClientConnection CreateConnection(Socket socket) => new HttpConnection(this, socket);
}
