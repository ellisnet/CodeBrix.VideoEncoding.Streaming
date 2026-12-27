using System;
using System.Diagnostics;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtp;

/// <summary>Sends one viewer's packets from the server's pair of UDP sockets.</summary>
internal sealed class UdpTransport : IRtpTransport
{
    // A shorter wait than timers can keep is saved up until it is worth one.
    private static readonly TimeSpan ShortestWait = TimeSpan.FromMilliseconds(1);

    private readonly UdpPortPair ports;
    private readonly StreamViewer viewer;
    private readonly CancellationToken cancellationToken;
    private readonly SendPacer pacer = new SendPacer();
    private readonly long started = Stopwatch.GetTimestamp();

    public UdpTransport(UdpPortPair ports, StreamViewer viewer, CancellationToken cancellationToken)
    {
        this.ports = ports;
        this.viewer = viewer;
        this.cancellationToken = cancellationToken;
    }

    public async ValueTask SendAsync(RtpTrack track, bool isControl, ReadOnlyMemory<byte> packet)
    {
        TimeSpan wait = pacer.Take(packet.Length, Stopwatch.GetElapsedTime(started));
        if (wait >= ShortestWait) await Task.Delay(wait, cancellationToken).ConfigureAwait(false);

        try
        {
            await (isControl ? ports.Control : ports.Media).SendToAsync(
                packet,
                SocketFlags.None,
                isControl ? track.ControlAddress : track.MediaAddress,
                cancellationToken).ConfigureAwait(false);
            viewer.AddBytesSent(packet.Length);
        }
        catch (SocketException)
        {
            // UDP promises nothing. A viewer that cannot be reached at all stops giving signs of life, and that ends it.
        }
    }

    public ValueTask FlushAsync() => ValueTask.CompletedTask;
}
