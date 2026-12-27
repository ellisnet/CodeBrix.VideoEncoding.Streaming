using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core.Rtp;

namespace CodeBrix.VideoEncoding.Streaming.Core.Client;

/// <summary>
/// Sends each track from a pair of UDP ports of its own: servers tell the tracks of a publisher apart by the port they
/// come from.
/// </summary>
internal sealed class ClientUdpTransport : IRtpTransport, IDisposable
{
    private readonly IPAddress server;
    private readonly UdpPortPair videoPorts;
    private readonly UdpPortPair audioPorts;

    private UdpTransport video;
    private UdpTransport audio;

    public ClientUdpTransport(IPAddress server, bool hasAudio)
    {
        this.server = server;
        IPAddress any = server.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any;
        videoPorts = UdpPortPair.Open(any, 0);
        if (hasAudio) audioPorts = UdpPortPair.Open(any, 0);
    }

    public int PortOf(bool isVideo) => (isVideo ? videoPorts : audioPorts).Port;

    /// <summary>Makes it ready to send on behalf of a viewer.</summary>
    public void Start(StreamViewer viewer, CancellationToken cancellationToken)
    {
        video = new UdpTransport(videoPorts, viewer, cancellationToken);
        if (audioPorts != null) audio = new UdpTransport(audioPorts, viewer, cancellationToken);
    }

    public ValueTask SendAsync(RtpTrack track, bool isControl, ReadOnlyMemory<byte> packet) =>
        (track.IsVideo ? video : audio).SendAsync(track, isControl, packet);

    public ValueTask FlushAsync() => ValueTask.CompletedTask;

    /// <summary>Passes on the server's reception reports until it is cancelled.</summary>
    public Task ReceiveAsync(Action<ReceptionReport> onReport, CancellationToken cancellationToken) => Task.WhenAll(
        ReceiveAsync(videoPorts.Control, onReport, cancellationToken),
        audioPorts == null ? Task.CompletedTask : ReceiveAsync(audioPorts.Control, onReport, cancellationToken));

    public void Dispose()
    {
        videoPorts.Dispose();
        audioPorts?.Dispose();
    }

    private async Task ReceiveAsync(Socket socket, Action<ReceptionReport> onReport, CancellationToken cancellationToken)
    {
        byte[] packet = new byte[2048];
        List<ReceptionReport> reports = new List<ReceptionReport>();
        EndPoint anybody = new IPEndPoint(socket.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
        while (true)
        {
            SocketReceiveFromResult received = await socket.ReceiveFromAsync(packet, SocketFlags.None, anybody, cancellationToken).ConfigureAwait(false);
            if (!((IPEndPoint)received.RemoteEndPoint).Address.Equals(server)) continue;

            reports.Clear();
            RtcpReader.Read(packet.AsSpan(0, received.ReceivedBytes), reports);
            foreach (ReceptionReport report in reports) onReport(report);
        }
    }
}
