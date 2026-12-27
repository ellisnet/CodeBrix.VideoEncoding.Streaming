using System;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtp;

/// <summary>The two UDP sockets, on neighbouring ports, that serve all viewers of one server.</summary>
internal sealed class UdpPortPair : IDisposable
{
    private const int Attempts = 100;
    private const int FirstAutomaticPort = 49152;

    // Windows: SIO_UDP_CONNRESET. Without it, one viewer whose port has closed makes the shared socket fail.
    private const int ReportConnectionReset = unchecked((int)0x9800000C);

    private UdpPortPair(Socket media, Socket control, int port)
    {
        Media = media;
        Control = control;
        Port = port;
    }

    /// <summary>Sends RTP. Nothing is expected to come in on it.</summary>
    public Socket Media { get; }

    /// <summary>Sends and receives RTCP, on <see cref="Port" /> plus one.</summary>
    public Socket Control { get; }

    /// <summary>The even port of the media socket.</summary>
    public int Port { get; }

    /// <summary>Opens the pair.</summary>
    /// <param name="address">The local address, the one the server listens on.</param>
    /// <param name="port">The even port, or 0 for any free pair.</param>
    /// <exception cref="SocketException">The ports are in use, or no free pair was found.</exception>
    public static UdpPortPair Open(IPAddress address, int port)
    {
        if (port != 0) return Bind(address, port);

        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return Bind(address, FirstAutomaticPort + (2 * RandomNumberGenerator.GetInt32((65536 - FirstAutomaticPort) / 2)));
            }
            catch (SocketException) when (attempt < Attempts)
            {
                // One of the two is in use; try another pair.
            }
        }
    }

    public void Dispose()
    {
        Media.Dispose();
        Control.Dispose();
    }

    private static UdpPortPair Bind(IPAddress address, int port)
    {
        Socket media = Create(address, port);
        try
        {
            return new UdpPortPair(media, Create(address, port + 1), port);
        }
        catch
        {
            media.Dispose();
            throw;
        }
    }

    private static Socket Create(IPAddress address, int port)
    {
        Socket socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            if (address.Equals(IPAddress.IPv6Any)) socket.DualMode = true;
            if (OperatingSystem.IsWindows()) socket.IOControl(ReportConnectionReset, new byte[4], null);
            socket.Bind(new IPEndPoint(address, port));
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
