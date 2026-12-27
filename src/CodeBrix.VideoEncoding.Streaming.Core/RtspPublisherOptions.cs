using System;
using System.Net.Security;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>How an <see cref="RtspPublisher" /> logs in, sends and reconnects. A publisher takes a copy.</summary>
public sealed class RtspPublisherOptions
{
    /// <summary>
    /// The user name for the server, or null (the default) for none. A user name and password inside the address do the
    /// same; these two win.
    /// </summary>
    /// <remarks>
    /// Which kind of log-in is used is up to the server. With Basic, which many servers ask for, the password can be
    /// read by anybody on the way unless the address starts with <c>rtsps://</c>.
    /// </remarks>
    public string UserName { get; set; }

    /// <summary>The password for the server, or null (the default) for none.</summary>
    public string Password { get; set; }

    /// <summary>
    /// Who may watch the stream at the server, or null (the default) to leave that to the server's own rules. The server
    /// must allow publishers to decide it; one that does not is reported as a refusal. Where to watch is then in
    /// <see cref="RtspPublisher.ViewerAddresses" />.
    /// </summary>
    public ViewerAccess ViewerAccess { get; set; }

    /// <summary>
    /// Whether the password in <see cref="ViewerAccess" /> may be sent over an unencrypted <c>rtsp://</c> connection.
    /// Default false. Anybody on the way can read it then.
    /// </summary>
    public bool AllowUnencryptedViewerPassword { get; set; }

    /// <summary>
    /// Whether to send the media in separate UDP packets. Default false: it travels inside the RTSP connection, which
    /// passes firewalls and loses nothing. UDP is of use on a local network only, and not possible with
    /// <c>rtsps://</c>.
    /// </summary>
    public bool UseUdp { get; set; }

    /// <summary>
    /// The largest RTP packet in bytes, its header included, 256 to 65000. Default 1200, which passes every ordinary
    /// network, tunnels included.
    /// </summary>
    public int MaxPacketSize { get; set; } = 1200;

    /// <summary>How long connecting may take, until the server is ready for the stream. Default 10 seconds.</summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Whether to connect again after a failure or a lost connection. Default true. A refused log-in is not repeated.
    /// </summary>
    public bool AutoReconnect { get; set; } = true;

    /// <summary>The wait before connecting again. It doubles with every failure in a row. Default 1 second.</summary>
    public TimeSpan ReconnectDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest wait before connecting again. Default 30 seconds.</summary>
    public TimeSpan MaxReconnectDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// With <c>rtsps://</c>: decides whether the server's certificate is accepted. Null (the default) accepts what the
    /// operating system trusts. A server with a certificate of its own making needs a check that compares it with the
    /// expected one; a check that always says yes gives the protection away.
    /// </summary>
    public RemoteCertificateValidationCallback ServerCertificateCheck { get; set; }

    /// <summary>The time between two RTCP sender reports of a track.</summary>
    internal TimeSpan ReportInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The longest time between two signs of life in the RTSP connection.</summary>
    internal TimeSpan MaxKeepAliveInterval { get; set; } = TimeSpan.FromSeconds(30);

    internal RtspPublisherOptions CheckedCopy()
    {
        if (UserName == null && Password != null) throw new ArgumentException("There is a password but no user name.", nameof(UserName));
        if (UserName != null && UserName.Contains(':')) throw new ArgumentException("The user name must not contain a colon.", nameof(UserName));
        if (MaxPacketSize < 256 || MaxPacketSize > 65000)
            throw new ArgumentOutOfRangeException(nameof(MaxPacketSize), MaxPacketSize, "The packet size must be 256 to 65000 bytes.");
        CheckTime(ConnectTimeout, nameof(ConnectTimeout));
        CheckTime(ReconnectDelay, nameof(ReconnectDelay));
        CheckTime(MaxReconnectDelay, nameof(MaxReconnectDelay));
        return (RtspPublisherOptions)MemberwiseClone();
    }

    private static void CheckTime(TimeSpan time, string name)
    {
        if (time <= TimeSpan.Zero || time > TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(name, time, "The time must be more than zero and at most a day.");
    }
}
