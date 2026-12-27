using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core.Client;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>
/// Gets a stream from an RTSP server, as a player does, and hands over its encoded pictures and sound: VP8 and Opus.
/// </summary>
/// <remarks>
/// <para>
/// A receiver makes one connection: <see cref="ConnectAsync" />, <see cref="ReceiveAsync" />, dispose. To connect again
/// after a loss, make a new one.
/// </para>
/// <para>
/// To pass the stream on to viewers of your own, give the packets to a <see cref="LiveStreamRelay" />:
/// <c>await receiver.ReceiveAsync(relay.Write, cancellationToken)</c>.
/// </para>
/// </remarks>
public sealed class RtspReceiver : IAsyncDisposable
{
    private const int MaxRedirects = 5;

    private readonly RtspReceiverOptions options;

    private RtspAddress address;
    private ReceiveConnection connection;
    private bool isConnecting;
    private bool isReceiving;

    /// <summary>Creates a receiver; <see cref="ConnectAsync" /> makes it connect.</summary>
    /// <param name="address">
    /// The address, for example <c>rtsp://server.example.com:8554/webcam</c>, or <c>rtsps://</c> for an encrypted
    /// connection. Without a port, 554 and 322 are used. A user name and password may be part of it.
    /// </param>
    /// <param name="options">How to log in and receive, or null for the defaults.</param>
    /// <exception cref="ArgumentException">The address or an option cannot be used; the message says why.</exception>
    public RtspReceiver(string address, RtspReceiverOptions options = null)
    {
        this.address = RtspAddress.Parse(address);
        this.options = (options ?? new RtspReceiverOptions()).CheckedCopy();
        if (this.address.IsSecure && this.options.UseUdp)
            throw new ArgumentException("With rtsps:// the media has to stay inside the encrypted connection. Switch UseUdp off.", nameof(options));
    }

    /// <summary>The address, without a user name, a password and what followed a question mark: safe to show.</summary>
    public string Address => address.SafeUrl;

    /// <summary>The server's network address, or null before <see cref="ConnectAsync" />.</summary>
    public IPEndPoint RemoteEndPoint => connection?.RemoteEndPoint;

    /// <summary>The bytes of media received so far, packet headers included.</summary>
    public long BytesReceived => connection == null ? 0 : connection.BytesReceived;

    /// <summary>The network packets lost so far. Always 0 over TCP.</summary>
    public long PacketsLost => connection == null ? 0 : connection.PacketsLost;

    /// <summary>Connects, logs in and has the server begin to send. Follows the server when it names another address.</summary>
    /// <param name="cancellationToken">Ends the attempt.</param>
    /// <returns>What the stream contains.</returns>
    /// <exception cref="InvalidOperationException">The receiver has been used already.</exception>
    /// <exception cref="RtspConnectionException">There is no connection, or no stream that can be received; the message says why.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken" /> was cancelled.</exception>
    public async Task<LiveMediaDescription> ConnectAsync(CancellationToken cancellationToken)
    {
        if (isConnecting) throw new InvalidOperationException("A receiver connects once only. Make a new one.");
        isConnecting = true;

        RtspReceiverOptions current = options;
        for (int redirects = 0; ; redirects++)
        {
            ReceiveConnection attempt = new ReceiveConnection(address, current);
            try
            {
                await attempt.ConnectAsync(cancellationToken).ConfigureAwait(false);
                connection = attempt;
                return attempt.Description;
            }
            catch (Exception failure)
            {
                await attempt.DisposeAsync().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                RtspConnectionException known = ConnectionFailure.Explain(failure, address, "Receiving");
                if (known.RedirectAddress == null || redirects == MaxRedirects) throw known;
                current = Follow(known.RedirectAddress, current);
            }
        }
    }

    /// <summary>
    /// Hands over every packet, one after the other, until the server ends the stream. The packets come on a background
    /// thread; take them quickly, because the connection is not read meanwhile.
    /// </summary>
    /// <param name="onPacket">Gets the packets. An exception from it ends receiving and is passed on to the caller.</param>
    /// <param name="cancellationToken">Ends receiving; the server is told.</param>
    /// <returns>A task that ends when the server says that the stream has ended.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="onPacket" /> is null.</exception>
    /// <exception cref="InvalidOperationException">The receiver is not connected, or has been used already.</exception>
    /// <exception cref="RtspConnectionException">The connection was lost, or nothing came for too long.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken" /> was cancelled.</exception>
    public async Task ReceiveAsync(Action<LivePacket> onPacket, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onPacket);
        if (connection == null) throw new InvalidOperationException("Connect first.");
        if (isReceiving) throw new InvalidOperationException("A receiver receives once only. Make a new one.");
        isReceiving = true;

        Exception fromHandler = null;
        try
        {
            await connection.ReceiveAsync(Pass, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            if (failure == fromHandler) throw;
            throw ConnectionFailure.Explain(failure, address, "Receiving");
        }

        void Pass(LivePacket packet)
        {
            try
            {
                onPacket(packet);
            }
            catch (Exception failure)
            {
                fromHandler = failure;
                throw;
            }
        }
    }

    /// <summary>Closes the connection.</summary>
    /// <returns>A task that ends when it has closed.</returns>
    public async ValueTask DisposeAsync()
    {
        if (connection != null) await connection.DisposeAsync().ConfigureAwait(false);
    }

    private RtspReceiverOptions Follow(string target, RtspReceiverOptions current)
    {
        RtspAddress next;
        try
        {
            next = RtspAddress.Parse(target);
        }
        catch (ArgumentException)
        {
            throw new RtspConnectionException("The server names another address that is not an RTSP address.");
        }

        if (address.IsSecure && !next.IsSecure)
            throw new RtspConnectionException("The server names another address without encryption. It is not followed.");

        // A password is for the server it was meant for, not for whatever server that one names.
        bool isSameServer = next.Host.Equals(address.Host, StringComparison.OrdinalIgnoreCase);
        RtspReceiverOptions result = isSameServer ? current : current.WithoutLogin();
        if (isSameServer && next.UserName == null && result.UserName == null && address.UserName != null)
            result = result.WithLogin(address.UserName, address.Password);
        address = next;
        return result;
    }
}
