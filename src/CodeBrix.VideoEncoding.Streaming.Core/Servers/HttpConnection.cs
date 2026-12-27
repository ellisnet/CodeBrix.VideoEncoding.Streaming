using System;
using System.Collections.Generic;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace CodeBrix.VideoEncoding.Streaming.Core.Servers;

/// <summary>One HTTP request and its answer: a live WebM stream, or a short refusal.</summary>
internal sealed class HttpConnection : ClientConnection
{
    public HttpConnection(LiveServerHost host, Socket socket)
        : base(host, socket)
    {
    }

    /// <inheritdoc />
    protected override SslApplicationProtocol? ApplicationProtocol => SslApplicationProtocol.Http11;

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

        if (Host.Handler != null)
        {
            await AskHandlerAsync(request).ConfigureAwait(false);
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
            await FinishSendingAsync().ConfigureAwait(false);
            await IgnoreInputAsync().ConfigureAwait(false);
            return;
        }

        if (!Host.TryTakeViewerPlace(this))
        {
            await RefuseAsync(503, "Retry-After: 10\r\n").ConfigureAwait(false);
            return;
        }

        await StreamAsync(registration, null).ConfigureAwait(false);
    }

    private async Task AskHandlerAsync(RequestHead request)
    {
        byte[] body;
        try
        {
            if (request.Path == null) throw new RequestFormatException(400, "The path is malformed.");
            if (request["Transfer-Encoding"].Length > 0) throw new RequestFormatException(411, "Say how long the body is.");
            body = new byte[request.ContentLength(ServerLimits.MaxHttpBody)];
        }
        catch (RequestFormatException failure)
        {
            await RefuseAsync(failure.StatusCode, string.Empty).ConfigureAwait(false);
            return;
        }

        SetDeadline(Host.Options.RequestTimeout);
        if (!await Reader.ReadAsync(body, Token).ConfigureAwait(false)) return;
        ClearDeadline();

        LiveServerRequest question = new LiveServerRequest(
            LiveServerAction.Http, request.Method, request.Path, request.Query, request.Headers, RemoteEndPoint, IsSecure, null) { Body = body };
        LiveServerReply reply;
        try
        {
            reply = await Host.Handler.AnswerAsync(question, Token).ConfigureAwait(false) ?? LiveServerReply.Refuse(404);
        }
        catch (Exception) when (!Token.IsCancellationRequested)
        {
            reply = LiveServerReply.Refuse(500);
        }

        try
        {
            await SendReplyAsync(request, reply).ConfigureAwait(false);
        }
        finally
        {
            reply.Lease?.Dispose();
        }
    }

    private async Task SendReplyAsync(RequestHead request, LiveServerReply reply)
    {
        bool headOnly = request.Method == "HEAD";
        if (reply.Stream != null && !headOnly)
        {
            if (!Host.TryTakeViewerPlace(this)) await RefuseAsync(503, "Retry-After: 10\r\n").ConfigureAwait(false);
            else await StreamAsync(new StreamRegistration(request.Path, reply.Stream), reply).ConfigureAwait(false);
            return;
        }

        StringBuilder head = new StringBuilder(HeadOf(reply));
        if (reply.Stream == null) head.Append("Content-Length: ").Append(reply.Body.Length).Append("\r\n");
        byte[] start = Encoding.ASCII.GetBytes(head.Append("Connection: close\r\n\r\n").ToString());
        byte[] answer = new byte[start.Length + (headOnly ? 0 : reply.Body.Length)];
        start.CopyTo(answer, 0);
        if (!headOnly) reply.Body.CopyTo(answer.AsMemory(start.Length));
        using (TimedWriter writer = new TimedWriter(Stream, Host.Options.RequestTimeout, Token)) await writer.WriteAsync(answer).ConfigureAwait(false);
        await FinishSendingAsync().ConfigureAwait(false);
        await IgnoreInputAsync().ConfigureAwait(false);
    }

    private static string HeadOf(LiveServerReply reply)
    {
        StringBuilder head = new StringBuilder($"HTTP/1.1 {reply.StatusCode} {StatusText.Of(reply.StatusCode)}\r\n");
        foreach (KeyValuePair<string, string> header in reply.Headers) head.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
        return head.ToString();
    }

    private async Task StreamAsync(StreamRegistration registration, LiveServerReply reply)
    {
        StreamViewer viewer = new StreamViewer(ViewerTransport.Http, RemoteEndPoint, registration.Path) { IsSecure = IsSecure, Tag = reply?.Tag };
        Use(registration, viewer);

        TimeSpan timeout = registration.Stream.Options.ViewerTimeout;
        if (reply == null) await SendHeadAsync(timeout).ConfigureAwait(false);
        else await SendAsync(HeadOf(reply) + "Connection: close\r\n\r\n", timeout).ConfigureAwait(false);

        // Reading is the only way to notice a client that leaves while there is nothing to send it.
        Task input = WatchInputAsync(viewer);
        try
        {
            await registration.Stream.ServeWebMAsync(Stream, viewer, Token).ConfigureAwait(false);
            await FinishSendingAsync().ConfigureAwait(false);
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
        string reason = StatusText.Of(statusCode);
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
        await FinishSendingAsync().ConfigureAwait(false);
        await IgnoreInputAsync().ConfigureAwait(false);
    }

    private async Task SendAsync(string text, TimeSpan timeout)
    {
        using TimedWriter writer = new TimedWriter(Stream, timeout, Token);
        await writer.WriteAsync(Encoding.ASCII.GetBytes(text)).ConfigureAwait(false);
    }
}
