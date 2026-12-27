using System;
using System.Net;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>
/// Where a server listens and who may connect. The same options serve <see cref="HttpLiveServer" /> and
/// <see cref="RtspLiveServer" />; some of them matter for RTSP only, and say so.
/// </summary>
/// <remarks>
/// The defaults let nobody in from outside: the server listens on this computer only until
/// <see cref="ListenAddress" /> is changed. A server takes a copy when it is created.
/// </remarks>
public sealed class LiveServerOptions
{
    /// <summary>
    /// The local address to listen on. Default <see cref="IPAddress.Loopback" />: this computer only. Use
    /// <see cref="IPAddress.Any" /> for every IPv4 network, or <see cref="IPAddress.IPv6Any" /> for every IPv6 and
    /// IPv4 network the computer is on.
    /// </summary>
    public IPAddress ListenAddress { get; set; } = IPAddress.Loopback;

    /// <summary>
    /// The TCP port. Null (the default) means 8080 for HTTP and 8554 for RTSP; 0 means any free port, which
    /// <c>LocalEndPoint</c> then tells.
    /// </summary>
    public int? Port { get; set; }

    /// <summary>The most viewers at one time, over all streams of the server. More are turned away. Default 16.</summary>
    public int MaxViewers { get; set; } = 16;

    /// <summary>
    /// The user name viewers must give, or null (the default) for no log-in. Set <see cref="Password" /> with it.
    /// It must not contain a colon.
    /// </summary>
    /// <remarks>
    /// HTTP uses Basic and RTSP uses Digest authentication. Neither encrypts the picture and the sound, and Basic does
    /// not hide the password either: beyond a network you trust, set <see cref="Certificate" />.
    /// </remarks>
    public string UserName { get; set; }

    /// <summary>The password viewers must give, or null (the default) for no log-in.</summary>
    public string Password { get; set; }

    /// <summary>The name a player shows when it asks for the user name and password. Default "Live video".</summary>
    public string Realm { get; set; } = "Live video";

    /// <summary>
    /// Decides whether a client may watch a path, after the log-in and before anything is sent. Null (the default)
    /// allows everybody. It runs on a background thread, possibly several at once; when it throws, the answer is no.
    /// </summary>
    public Func<StreamAccessRequest, bool> AllowConnection { get; set; }

    /// <summary>
    /// RTSP only: the largest RTP packet in bytes, its header included, 256 to 65000. Default 1200, which passes every
    /// ordinary network, tunnels included.
    /// </summary>
    public int MaxPacketSize { get; set; } = 1200;

    /// <summary>
    /// RTSP only: the UDP port the media is sent from; it must be even, and the next higher port is used with it. 0
    /// (the default) picks a free pair. Set it when a firewall must be opened.
    /// </summary>
    public int UdpPort { get; set; }

    /// <summary>
    /// RTSP only: whether media may go over UDP. Default true. When false, players are told to use TCP, which they do
    /// by themselves.
    /// </summary>
    public bool AllowUdp { get; set; } = true;

    /// <summary>
    /// The certificate for encrypted connections, or null (the default) for none. With it the server speaks
    /// <c>https://</c> or <c>rtsps://</c> only; run a second server for the unencrypted form.
    /// </summary>
    public ServerCertificate Certificate { get; set; }

    /// <summary>
    /// RTSP only: how players may log in when a <see cref="ILiveServerHandler" /> asks them to. Default
    /// <see cref="RtspLoginMethods.Basic" />. A server with <see cref="UserName" /> always uses Digest.
    /// </summary>
    public RtspLoginMethods RtspLogin { get; set; } = RtspLoginMethods.Basic;

    /// <summary>How long somebody who sends a stream in may send nothing before the connection is closed. Default 10 seconds.</summary>
    public TimeSpan PublisherTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How long a client may take to send its request.</summary>
    internal TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How long an RTSP session lives without a sign of life.</summary>
    internal TimeSpan SessionTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>The time between two RTCP sender reports of a track.</summary>
    internal TimeSpan ReportInterval { get; set; } = TimeSpan.FromSeconds(5);

    internal bool RequiresLogin => UserName != null;

    internal LiveServerOptions CheckedCopy()
    {
        if (ListenAddress == null) throw new ArgumentException("The listen address is missing.", nameof(ListenAddress));
        if (Port is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(Port), Port, "The port must be 0 to 65535.");
        if (MaxViewers < 1 || MaxViewers > 10000) throw new ArgumentOutOfRangeException(nameof(MaxViewers), MaxViewers, "The number of viewers must be 1 to 10000.");
        if ((UserName == null) != (Password == null))
            throw new ArgumentException("Set both the user name and the password, or neither.", UserName == null ? nameof(UserName) : nameof(Password));
        if (UserName != null && (UserName.Length == 0 || UserName.Contains(':') || HasControlCharacter(UserName)))
            throw new ArgumentException("The user name must not be empty or contain a colon or a control character.", nameof(UserName));
        if (Password != null && HasControlCharacter(Password))
            throw new ArgumentException("The password must not contain a control character.", nameof(Password));
        if (string.IsNullOrEmpty(Realm) || !IsPlainQuotable(Realm))
            throw new ArgumentException("The realm must be plain ASCII text without quotation marks and backslashes.", nameof(Realm));
        if (MaxPacketSize < 256 || MaxPacketSize > 65000)
            throw new ArgumentOutOfRangeException(nameof(MaxPacketSize), MaxPacketSize, "The packet size must be 256 to 65000 bytes.");
        if (UdpPort < 0 || UdpPort > 65534 || UdpPort % 2 != 0)
            throw new ArgumentOutOfRangeException(nameof(UdpPort), UdpPort, "The UDP port must be an even number up to 65534, or 0.");
        if ((RtspLogin & ~(RtspLoginMethods.Basic | RtspLoginMethods.Digest)) != 0 || RtspLogin == 0)
            throw new ArgumentOutOfRangeException(nameof(RtspLogin), RtspLogin, "Choose Basic, Digest or both.");
        if (PublisherTimeout < TimeSpan.FromMilliseconds(100) || PublisherTimeout > TimeSpan.FromHours(1))
            throw new ArgumentOutOfRangeException(nameof(PublisherTimeout), PublisherTimeout, "The time must be 100 milliseconds to one hour.");

        return (LiveServerOptions)MemberwiseClone();
    }

    internal static bool HasControlCharacter(string text)
    {
        foreach (char c in text)
        {
            if (char.IsControl(c)) return true;
        }

        return false;
    }

    internal static bool IsPlainQuotable(string text)
    {
        foreach (char c in text)
        {
            if (c < ' ' || c > '~' || c == '"' || c == '\\') return false;
        }

        return true;
    }
}
