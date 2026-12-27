using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core.Servers;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>What an <see cref="ILiveServerHandler" /> answers. Made with the static methods.</summary>
public sealed class LiveServerReply
{
    private readonly Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    private LiveServerReply(int statusCode)
    {
        StatusCode = statusCode;
    }

    /// <summary>The status code; the numbers of HTTP and RTSP mean the same for everything used here.</summary>
    public int StatusCode { get; }

    /// <summary>
    /// The headers to send with an HTTP answer, the content type included. More can be added with <see cref="WithHeader" />.
    /// </summary>
    public IReadOnlyDictionary<string, string> Headers => headers;

    /// <summary>The stream to watch, or null when the answer is something else.</summary>
    public LiveStream Stream { get; private init; }

    /// <summary>The body of an answer that is not a stream. A refusal has its explanation here.</summary>
    public ReadOnlyMemory<byte> Body { get; private init; }

    internal LiveStreamRelay Relay { get; private init; }

    internal IDisposable Lease { get; private init; }

    internal object Tag { get; private init; }

    internal string Realm { get; private init; }

    /// <summary>For a publisher: the addresses to give to viewers, or null.</summary>
    internal string[] ViewerAddresses { get; set; }

    /// <summary>Lets the client watch a stream.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="lease">
    /// Disposed when the client has finished, whether or not it ever got a picture. Use it to count who is there. May be
    /// null.
    /// </param>
    /// <param name="tag">Anything; it becomes <see cref="StreamViewer.Tag" />.</param>
    /// <returns>The answer.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream" /> is null.</exception>
    public static LiveServerReply Watch(LiveStream stream, IDisposable lease = null, object tag = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        LiveServerReply reply = new LiveServerReply(200) { Stream = stream, Lease = lease, Tag = tag };
        return reply.WithHeader("Content-Type", "video/webm")
            .WithHeader("Cache-Control", "no-store")
            .WithHeader("Accept-Ranges", "none")
            .WithHeader("X-Content-Type-Options", "nosniff");
    }

    /// <summary>Takes the stream a client wants to send in (RTSP only).</summary>
    /// <param name="relay">Where its packets go, made for the <see cref="LiveServerRequest.Description" /> of the request.</param>
    /// <param name="lease">Disposed when the client has finished. May be null.</param>
    /// <returns>The answer.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="relay" /> is null.</exception>
    public static LiveServerReply Publish(LiveStreamRelay relay, IDisposable lease = null)
    {
        ArgumentNullException.ThrowIfNull(relay);
        return new LiveServerReply(200) { Relay = relay, Lease = lease };
    }

    /// <summary>
    /// Asks for a user name and password, or says that those given are wrong. Take a moment before answering a wrong
    /// one, so that guessing stays slow.
    /// </summary>
    /// <param name="realm">The name a player shows when it asks; plain ASCII without quotation marks and backslashes.</param>
    /// <returns>The answer.</returns>
    /// <exception cref="ArgumentException">The name is empty or has characters that are not allowed.</exception>
    public static LiveServerReply AskLogin(string realm = "Live video")
    {
        if (string.IsNullOrEmpty(realm) || !LiveServerOptions.IsPlainQuotable(realm))
            throw new ArgumentException("The realm must be plain ASCII text without quotation marks and backslashes.", nameof(realm));
        return AsText(new LiveServerReply(401) { Realm = realm, Body = ToLine("Unauthorized") })
            .WithHeader("WWW-Authenticate", $"Basic realm=\"{realm}\", charset=\"UTF-8\"");
    }

    /// <summary>Refuses the request.</summary>
    /// <param name="statusCode">The reason, 400 to 599: 403 not allowed, 404 no such stream, 503 full or not ready.</param>
    /// <param name="message">A line for the user, sent over HTTP only; null for the usual words.</param>
    /// <returns>The answer.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="statusCode" /> is not a refusal.</exception>
    public static LiveServerReply Refuse(int statusCode, string message = null)
    {
        if (statusCode is < 400 or > 599)
            throw new ArgumentOutOfRangeException(nameof(statusCode), statusCode, "A refusal has a status of 400 to 599.");
        return AsText(new LiveServerReply(statusCode) { Body = ToLine(message ?? StatusText.Of(statusCode)) });
    }

    /// <summary>Sends the player to another address.</summary>
    /// <param name="address">The full address, or for HTTP a path.</param>
    /// <returns>The answer.</returns>
    /// <exception cref="ArgumentException">The address is empty or contains a space or control character.</exception>
    public static LiveServerReply Redirect(string address)
    {
        ArgumentException.ThrowIfNullOrEmpty(address);
        return new LiveServerReply(302).WithHeader("Location", address).WithHeader("Cache-Control", "no-store");
    }

    /// <summary>Answers an HTTP request with data, for example JSON.</summary>
    /// <param name="statusCode">The status code.</param>
    /// <param name="contentType">The content type, for example "application/json", or null when there is no body.</param>
    /// <param name="body">The data; it must not change afterwards.</param>
    /// <returns>The answer.</returns>
    public static LiveServerReply Content(int statusCode, string contentType, ReadOnlyMemory<byte> body)
    {
        LiveServerReply reply = new LiveServerReply(statusCode) { Body = body }.WithHeader("Cache-Control", "no-store");
        return contentType == null ? reply : reply.WithHeader("Content-Type", contentType).WithHeader("X-Content-Type-Options", "nosniff");
    }

    /// <summary>Adds a header to an HTTP answer, or replaces the one with this name.</summary>
    /// <param name="name">The name.</param>
    /// <param name="value">The value: printable ASCII.</param>
    /// <returns>The same answer.</returns>
    /// <exception cref="ArgumentException">The name or value cannot stand in a header.</exception>
    public LiveServerReply WithHeader(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);
        foreach (char c in name)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_') throw new ArgumentException("The header name is malformed.", nameof(name));
        }

        foreach (char c in value)
        {
            if (c < ' ' || c > '~') throw new ArgumentException("A header value must be printable ASCII.", nameof(value));
        }

        headers[name] = value;
        return this;
    }

    /// <summary>
    /// Writes the body, from an application with a web server of its own: the live WebM for as long as the client
    /// watches, or the few bytes of any other answer. Send the status code and the headers first.
    /// </summary>
    /// <param name="request">The request this is the answer to.</param>
    /// <param name="destination">The body of the HTTP answer. It is flushed after every write, and not closed.</param>
    /// <param name="cancellationToken">Cancelled when the client has gone.</param>
    /// <returns>A task that ends when everything has been written, or the client has gone or been disconnected.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request" /> or <paramref name="destination" /> is null.</exception>
    /// <exception cref="TimeoutException">The client took no data for too long.</exception>
    /// <exception cref="IOException">The connection has failed.</exception>
    public async Task WriteBodyAsync(LiveServerRequest request, Stream destination, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(destination);
        try
        {
            if (request.Method == "HEAD") return;
            if (Stream == null)
            {
                await destination.WriteAsync(Body, cancellationToken).ConfigureAwait(false);
                return;
            }

            StreamViewer viewer = new StreamViewer(ViewerTransport.Http, request.RemoteEndPoint, request.Path) { IsSecure = request.IsSecure, Tag = Tag };
            if (!Stream.IsCompleted) await Stream.ServeWebMAsync(destination, viewer, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The client has gone: the ordinary end of watching.
        }
        finally
        {
            Lease?.Dispose();
        }
    }

    private static LiveServerReply AsText(LiveServerReply reply) =>
        reply.WithHeader("Content-Type", "text/plain; charset=utf-8").WithHeader("Cache-Control", "no-store");

    private static byte[] ToLine(string text) => Encoding.UTF8.GetBytes(text + "\n");
}
