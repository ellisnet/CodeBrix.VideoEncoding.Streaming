using System;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace CodeBrix.VideoEncoding.Streaming.Servers;

/// <summary>One HTTP request and its answer: a live WebM stream, or a short refusal.</summary>
internal sealed class HttpConnection : ClientConnection
{
    public HttpConnection(LiveServerHost host, Socket socket)
        : base(host, socket)
    {
    }

    protected override async Task ServeAsync()
    {
        SetDeadline(Host.Options.RequestTimeout);

        RequestHead request;
        try
        {
            request = await Reader.ReadHeadAsync(Token).ConfigureAwait(false);
        }
        catch (RequestFormatException failure)
        {
            await RefuseAsync(failure.StatusCode, string.Empty).ConfigureAwait(false);
            return;
        }

        if (request == null) return;
        ClearDeadline();

        if (!request.Protocol.StartsWith("HTTP/1.", StringComparison.Ordinal))
        {
            await RefuseAsync(505, string.Empty).ConfigureAwait(false);
            return;
        }

        if (Host.Credentials != null && !Host.Credentials.IsBasicValid(request["Authorization"]))
        {
            await RefuseAsync(401, $"WWW-Authenticate: {Host.Credentials.BasicChallenge}\r\n").ConfigureAwait(false);
            return;
        }

        bool headOnly = request.Method == "HEAD";
        if (request.Method != "GET" && !headOnly)
        {
            await RefuseAsync(405, "Allow: GET, HEAD\r\n").ConfigureAwait(false);
            return;
        }

        StreamRegistration registration = Host.Find(request.Path);
        if (registration == null)
        {
            await RefuseAsync(404, string.Empty).ConfigureAwait(false);
            return;
        }

        if (!Host.IsAllowed(this, registration.Path, request))
        {
            await RefuseAsync(403, string.Empty).ConfigureAwait(false);
            return;
        }

        if (headOnly)
        {
            await SendHeadAsync(registration.Stream.Options.ViewerTimeout).ConfigureAwait(false);
            FinishSending();
            await IgnoreInputAsync().ConfigureAwait(false);
            return;
        }

        if (!Host.TryTakeViewerPlace(this))
        {
            await RefuseAsync(503, "Retry-After: 10\r\n").ConfigureAwait(false);
            return;
        }

        await StreamAsync(registration).ConfigureAwait(false);
    }

    private async Task StreamAsync(StreamRegistration registration)
    {
        StreamViewer viewer = new StreamViewer(ViewerTransport.Http, RemoteEndPoint, registration.Path);
        Use(registration, viewer);

        await SendHeadAsync(registration.Stream.Options.ViewerTimeout).ConfigureAwait(false);

        // Reading is the only way to notice a client that leaves while there is nothing to send it.
        Task input = WatchInputAsync(viewer);
        try
        {
            await registration.Stream.ServeWebMAsync(Stream, viewer, Token).ConfigureAwait(false);
            FinishSending();
        }
        catch (Exception)
        {
            Abort();
            throw;
        }
        finally
        {
            await input.ConfigureAwait(false);
        }
    }

    private async Task WatchInputAsync(StreamViewer viewer)
    {
        await IgnoreInputAsync().ConfigureAwait(false);
        viewer.End(discard: true, TimeSpan.Zero);
    }

    private Task SendHeadAsync(TimeSpan timeout) => SendAsync(
        "HTTP/1.1 200 OK\r\n"
        + "Content-Type: video/webm\r\n"
        + "Cache-Control: no-store\r\n"
        + "Accept-Ranges: none\r\n"
        + "X-Content-Type-Options: nosniff\r\n"
        + "Connection: close\r\n\r\n",
        timeout);

    private async Task RefuseAsync(int statusCode, string extraHeaders)
    {
        string reason = Reason(statusCode);
        string body = reason + "\r\n";
        await SendAsync(
            $"HTTP/1.1 {statusCode} {reason}\r\n"
            + extraHeaders
            + "Content-Type: text/plain\r\n"
            + "Cache-Control: no-store\r\n"
            + $"Content-Length: {body.Length}\r\n"
            + "Connection: close\r\n\r\n"
            + body,
            Host.Options.RequestTimeout).ConfigureAwait(false);
        FinishSending();
        await IgnoreInputAsync().ConfigureAwait(false);
    }

    private async Task SendAsync(string text, TimeSpan timeout)
    {
        using TimedWriter writer = new TimedWriter(Stream, timeout, Token);
        await writer.WriteAsync(Encoding.ASCII.GetBytes(text)).ConfigureAwait(false);
    }

    private static string Reason(int statusCode) => statusCode switch
    {
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        413 => "Content Too Large",
        431 => "Request Header Fields Too Large",
        503 => "Service Unavailable",
        505 => "HTTP Version Not Supported",
        _ => "Error"
    };
}
