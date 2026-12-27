using System;

namespace CodeBrix.VideoEncoding.Streaming.Core.Client;

/// <summary>Where to send a stream to or get one from: an "rtsp://" or "rtsps://" address, taken apart.</summary>
internal sealed class RtspAddress
{
    private const int PlainPort = 554;
    private const int SecurePort = 322;

    private RtspAddress(Uri uri, bool isSecure)
    {
        IsSecure = isSecure;
        Host = uri.IdnHost;
        Port = uri.Port > 0 ? uri.Port : isSecure ? SecurePort : PlainPort;
        Url = uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped).TrimEnd('/');
        int question = Url.IndexOf('?');
        SafeUrl = question < 0 ? Url : Url.Substring(0, question).TrimEnd('/');
        Path = Uri.UnescapeDataString(uri.AbsolutePath);

        if (uri.UserInfo.Length == 0) return;
        int colon = uri.UserInfo.IndexOf(':');
        UserName = Uri.UnescapeDataString(colon < 0 ? uri.UserInfo : uri.UserInfo.Substring(0, colon));
        Password = colon < 0 ? string.Empty : Uri.UnescapeDataString(uri.UserInfo.Substring(colon + 1));
    }

    /// <summary>True for "rtsps://": the connection is encrypted with TLS.</summary>
    public bool IsSecure { get; }

    public string Host { get; }

    public int Port { get; }

    /// <summary>The address as it is sent to the server: without a user name and password.</summary>
    public string Url { get; }

    /// <summary>The address without what follows a question mark, which may be a secret: safe to show and to log.</summary>
    public string SafeUrl { get; }

    public string Path { get; }

    /// <summary>The user name in the address, or null.</summary>
    public string UserName { get; }

    /// <summary>The password in the address, or null when there is no user name either.</summary>
    public string Password { get; }

    /// <exception cref="ArgumentException">This is not an RTSP address.</exception>
    public static RtspAddress Parse(string address)
    {
        // The message does not repeat the address: there may be a password in it.
        ArgumentException.ThrowIfNullOrEmpty(address);
        bool isUri = Uri.TryCreate(address, UriKind.Absolute, out Uri uri);
        bool isSecure = isUri && uri.Scheme == "rtsps";
        if (!isUri || (!isSecure && uri.Scheme != "rtsp") || uri.Host.Length == 0)
            throw new ArgumentException("The address must look like rtsp://host:port/path or rtsps://host:port/path.", nameof(address));

        return new RtspAddress(uri, isSecure);
    }
}
