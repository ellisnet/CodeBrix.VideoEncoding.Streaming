using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Rtp;
using CodeBrix.VideoEncoding.Streaming.Servers;

namespace CodeBrix.VideoEncoding.Streaming.Rtsp;

/// <summary>The common server with RTSP connections and the pair of UDP ports they share.</summary>
internal sealed class RtspServerHost : LiveServerHost
{
    public const int DefaultPort = 8554;

    private const int LargestControlPacket = 2048;

    private readonly ConcurrentDictionary<uint, RtspConnection> sources = new ConcurrentDictionary<uint, RtspConnection>();

    public RtspServerHost(LiveServerOptions options)
        : base(options, DefaultPort)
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

    protected override ClientConnection CreateConnection(Socket socket) => new RtspConnection(this, socket);

    protected override void OnStarting()
    {
        if (!Options.AllowUdp) return;
        UdpPortPair ports = UdpPortPair.Open(Options.ListenAddress, Options.UdpPort);
        UdpPorts = ports;
        Task.Run(() => ReceiveReportsAsync(ports.Control));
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
}
