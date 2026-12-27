using System;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>How an <see cref="RtspReceiver" /> logs in and receives. A receiver takes a copy.</summary>
public sealed class RtspReceiverOptions
{
    /// <summary>
    /// The user name for the server, or null (the default) for none. A user name and password inside the address do the
    /// same; these two win.
    /// </summary>
    public string UserName { get; set; }

    /// <summary>The password for the server, or null (the default) for none. A server may take a token here.</summary>
    public string Password { get; set; }

    /// <summary>
    /// Whether to have the media sent in separate UDP packets. Default false: it travels inside the RTSP connection, which
    /// passes firewalls and loses nothing. Not possible with <c>rtsps://</c>.
    /// </summary>
    public bool UseUdp { get; set; }

    /// <summary>
    /// How long connecting may take, until the server has agreed to send. A server that has to fetch the stream first
    /// may need a while. Default 20 seconds.
    /// </summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>How long no picture and no sound may come before the connection counts as lost. Default 10 seconds.</summary>
    public TimeSpan ReceiveTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// With <c>rtsps://</c>: decides whether the server's certificate is accepted. Null (the default) accepts what the
    /// operating system trusts.
    /// </summary>
    public RemoteCertificateValidationCallback ServerCertificateCheck { get; set; }

    /// <summary>
    /// With <c>rtsps://</c>: the SHA-256 fingerprint of the one certificate to accept, 64 hexadecimal digits with or
    /// without colons, or null (the default). This is the way to use a server with a certificate of its own making.
    /// </summary>
    public string ServerCertificateFingerprint { get; set; }

    /// <summary>The time between two RTCP receiver reports.</summary>
    internal TimeSpan ReportInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The longest time between two signs of life in the RTSP connection.</summary>
    internal TimeSpan MaxKeepAliveInterval { get; set; } = TimeSpan.FromSeconds(30);

    internal RtspReceiverOptions CheckedCopy()
    {
        if (UserName == null && Password != null) throw new ArgumentException("There is a password but no user name.", nameof(UserName));
        if (UserName != null && UserName.Contains(':')) throw new ArgumentException("The user name must not contain a colon.", nameof(UserName));
        CheckTime(ConnectTimeout, nameof(ConnectTimeout));
        CheckTime(ReceiveTimeout, nameof(ReceiveTimeout));
        RtspReceiverOptions copy = (RtspReceiverOptions)MemberwiseClone();
        if (ServerCertificateFingerprint == null) return copy;

        if (ServerCertificateCheck != null)
            throw new ArgumentException("Set either the fingerprint or the check, not both.", nameof(ServerCertificateFingerprint));
        copy.ServerCertificateFingerprint = ServerCertificateFingerprint.Replace(":", string.Empty).Trim();
        bool isHash = copy.ServerCertificateFingerprint.Length == 64;
        foreach (char c in copy.ServerCertificateFingerprint) isHash &= char.IsAsciiHexDigit(c);
        if (!isHash) throw new ArgumentException("The fingerprint must have 64 hexadecimal digits (SHA-256).", nameof(ServerCertificateFingerprint));
        return copy;
    }

    internal RtspReceiverOptions WithoutLogin() => WithLogin(null, null);

    internal RtspReceiverOptions WithLogin(string userName, string password)
    {
        RtspReceiverOptions copy = (RtspReceiverOptions)MemberwiseClone();
        copy.UserName = userName;
        copy.Password = password;
        return copy;
    }

    internal RemoteCertificateValidationCallback CertificateCheck()
    {
        if (ServerCertificateFingerprint == null) return ServerCertificateCheck;
        byte[] expected = Convert.FromHexString(ServerCertificateFingerprint);
        return (_, certificate, _, _) =>
            certificate != null && CryptographicOperations.FixedTimeEquals(certificate.GetCertHash(HashAlgorithmName.SHA256), expected);
    }

    private static void CheckTime(TimeSpan time, string name)
    {
        if (time <= TimeSpan.Zero || time > TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(name, time, "The time must be more than zero and at most a day.");
    }
}
