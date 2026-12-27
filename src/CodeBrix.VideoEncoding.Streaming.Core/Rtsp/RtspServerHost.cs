using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core.Rtp;
using CodeBrix.VideoEncoding.Streaming.Core.Servers;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtsp;

/// <summary>The common server with RTSP connections and the pair of UDP ports they share.</summary>
internal sealed class RtspServerHost : LiveServerHost
{
    public const int DefaultPort = 8554;

    private const int LargestControlPacket = 2048;

    // Streams that are sent in arrive in bursts, all of them at the same socket.
    private const int MediaReceiveBuffer = 4 * 1024 * 1024;

    private readonly ConcurrentDictionary<uint, RtspConnection> sources = new ConcurrentDictionary<uint, RtspConnection>();
    private readonly ConcurrentDictionary<SocketAddress, (RtspConnection Connection, PublisherTrack Track)> publishers =
        new ConcurrentDictionary<SocketAddress, (RtspConnection Connection, PublisherTrack Track)>();

    public RtspServerHost(LiveServerOptions options, ILiveServerHandler handler)
        : base(options, handler, DefaultPort)
    {
    }

    /// <summary>Null while the server does not run, or runs without UDP.</summary>
    public UdpPortPair UdpPorts { get; private set; }

    /// <summary>Gives out a source number no other viewer has, by which receiver reports find their viewer.</summary>
    public uint AddSource(RtspConnection connection)
    {
        while (true)
        {
            uint ssrc = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
            if (sources.TryAdd(ssrc, connection)) return ssrc;
        }
    }

    public void RemoveSource(uint ssrc) => sources.TryRemove(ssrc, out _);

    /// <summary>Has the packets from two addresses passed to a connection. False when one of them is in use.</summary>
    public bool TryAddPublisher(RtspConnection connection, PublisherTrack track)
    {
        if (!publishers.TryAdd(track.MediaAddress, (connection, track))) return false;
        if (publishers.TryAdd(track.ControlAddress, (connection, track))) return true;
        publishers.TryRemove(track.MediaAddress, out _);
        return false;
    }

    public void RemovePublisher(PublisherTrack track)
    {
        publishers.TryRemove(track.MediaAddress, out _);
        publishers.TryRemove(track.ControlAddress, out _);
    }

    protected override ClientConnection CreateConnection(Socket socket) => new RtspConnection(this, socket);

    protected override void OnStarting()
    {
        // An encrypted connection beside open packets would protect nothing.
        if (!Options.AllowUdp || Options.Certificate != null) return;
        UdpPortPair ports = UdpPortPair.Open(Options.ListenAddress, Options.UdpPort);
        UdpPorts = ports;
        Task.Run(() => ReceiveReportsAsync(ports.Control));
        if (Handler == null) return;
        ports.Media.ReceiveBufferSize = MediaReceiveBuffer;
        Task.Run(() => ReceiveMediaAsync(ports.Media));
    }

    protected override void OnStopped()
    {
        UdpPorts?.Dispose();
        UdpPorts = null;
    }

    private async Task ReceiveReportsAsync(Socket socket)
    {
        byte[] buffer = new byte[LargestControlPacket];
        IPEndPoint any = new IPEndPoint(socket.AddressFamily == AddressFamily.InterNetwork ? IPAddress.Any : IPAddress.IPv6Any, 0);
        List<ReceptionReport> reports = new List<ReceptionReport>();
        while (true)
        {
            try
            {
                SocketReceiveFromResult received = await socket.ReceiveFromAsync(buffer, any).ConfigureAwait(false);
                if (!publishers.IsEmpty && publishers.TryGetValue(received.RemoteEndPoint.Serialize(), out (RtspConnection Connection, PublisherTrack Track) publisher))
                {
                    publisher.Connection.OnPublished(publisher.Track, isControl: true, buffer.AsSpan(0, received.ReceivedBytes));
                    continue;
                }

                reports.Clear();
                RtcpReader.Read(buffer.AsSpan(0, received.ReceivedBytes), reports);
                foreach (ReceptionReport report in reports)
                {
                    // The random source number is known to the viewer only; the address has to fit as well.
                    if (sources.TryGetValue(report.Ssrc, out RtspConnection connection)
                        && connection.IsFrom(((IPEndPoint)received.RemoteEndPoint).Address))
                    {
                        connection.OnReport(report);
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException failure) when (failure.SocketErrorCode == SocketError.OperationAborted)
            {
                return;
            }
            catch (SocketException)
            {
                // A packet that was too large, or an answer to something sent earlier: not the end of the socket.
                await Task.Delay(1).ConfigureAwait(false);
            }
        }
    }
    /// <summary>Passes on the media of everybody who sends a stream in over UDP.</summary>
    private async Task ReceiveMediaAsync(Socket socket)
    {
        byte[] buffer = new byte[65535];
        SocketAddress from = new SocketAddress(socket.AddressFamily);
        while (true)
        {
            try
            {
                int length = await socket.ReceiveFromAsync(buffer, SocketFlags.None, from).ConfigureAwait(false);
                if (publishers.TryGetValue(from, out (RtspConnection Connection, PublisherTrack Track) publisher))
                    publisher.Connection.OnPublished(publisher.Track, isControl: false, buffer.AsSpan(0, length));
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException failure) when (failure.SocketErrorCode == SocketError.OperationAborted)
            {
                return;
            }
            catch (SocketException)
            {
                await Task.Delay(1).ConfigureAwait(false);
            }
        }
    }
}
