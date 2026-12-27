using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using CodeBrix.VideoEncoding.Streaming.Core.Servers;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>
/// One request to a server, as an <see cref="ILiveServerHandler" /> sees it. An application with a web server of its own
/// can make one from an HTTP request there.
/// </summary>
public sealed class LiveServerRequest
{
    private readonly IReadOnlyDictionary<string, string> headers;
    private readonly Func<string, string, bool> checkDigest;

    /// <summary>Describes an HTTP request that another web server has received.</summary>
    /// <param name="method">The method, for example "GET".</param>
    /// <param name="path">The path, decoded, with its leading slash.</param>
    /// <param name="query">What follows the question mark, not decoded; empty or null when there is nothing.</param>
    /// <param name="headers">
    /// The headers, with names compared without regard to case. "Authorization" and "User-Agent" are used here.
    /// </param>
    /// <param name="body">The body of the request; empty when there is none.</param>
    /// <param name="remoteEndPoint">
    /// The client's address. Behind a proxy, give the address the proxy reports if the proxy can be trusted.
    /// </param>
    /// <param name="isSecure">Whether the client's connection is encrypted.</param>
    /// <exception cref="ArgumentNullException">The method, path, headers or address is null.</exception>
    public LiveServerRequest(
        string method,
        string path,
        string query,
        IReadOnlyDictionary<string, string> headers,
        ReadOnlyMemory<byte> body,
        IPEndPoint remoteEndPoint,
        bool isSecure)
        : this(LiveServerAction.Http, method, path, query, headers, remoteEndPoint, isSecure, null)
    {
        Body = body;
    }

    internal LiveServerRequest(
        LiveServerAction action,
        string method,
        string path,
        string query,
        IReadOnlyDictionary<string, string> headers,
        IPEndPoint remoteEndPoint,
        bool isSecure,
        Func<string, string, bool> checkDigest)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(remoteEndPoint);
        Action = action;
        Method = method;
        Path = RequestHead.NormalizePath(path);
        Query = query == null ? string.Empty : query.TrimStart('?');
        this.headers = headers;
        RemoteEndPoint = remoteEndPoint;
        IsSecure = isSecure;
        this.checkDigest = checkDigest;
        ReadAuthorization(GetHeader("Authorization"));
        Host = WithoutPort(GetHeader("Host"));
    }

    /// <summary>What the client wants.</summary>
    public LiveServerAction Action { get; }

    /// <summary>The method of the request, for example "GET" or "DESCRIBE".</summary>
    public string Method { get; }

    /// <summary>The path, decoded, with a slash at its start and none at its end, for example "/webcam".</summary>
    public string Path { get; }

    /// <summary>What followed the question mark in the address, not decoded; empty when there was nothing.</summary>
    public string Query { get; }

    /// <summary>The body of an HTTP request; empty when there was none.</summary>
    public ReadOnlyMemory<byte> Body { get; internal init; }

    /// <summary>Where the connection comes from: the client, or a proxy in front of the server.</summary>
    public IPEndPoint RemoteEndPoint { get; }

    /// <summary>True when the client's connection is encrypted.</summary>
    public bool IsSecure { get; }

    /// <summary>For <see cref="LiveServerAction.Publish" />: what the stream contains. Null otherwise.</summary>
    public LiveMediaDescription Description { get; internal init; }

    /// <summary>
    /// The host name or address the client used to reach this server, without the port; empty when it does not say.
    /// </summary>
    public string Host { get; internal init; }

    /// <summary>What the client says it is; empty when it does not say. Easily forged.</summary>
    public string UserAgent => GetHeader("User-Agent");

    /// <summary>
    /// The user name the client gave, or null when it gave none. With <see cref="IsDigest" /> it is only a claim until
    /// <see cref="CheckDigest" /> has confirmed it.
    /// </summary>
    public string UserName { get; private set; }

    /// <summary>The password the client gave with its user name, or null when it gave none or sent only a checksum.</summary>
    public string Password { get; private set; }

    /// <summary>The token from an "Authorization: Bearer" header, or null. A token in the address is found with <see cref="GetQueryValue" />.</summary>
    public string BearerToken { get; private set; }

    /// <summary>True when the client sent a checksum of its password; use <see cref="CheckDigest" />.</summary>
    public bool IsDigest { get; private set; }

    /// <summary>True when the client gave a user name or token in a header.</summary>
    public bool HasLogin => UserName != null || BearerToken != null;

    /// <summary>Whether the checksum the client sent belongs to a user name and password.</summary>
    /// <param name="userName">The expected user name.</param>
    /// <param name="password">The expected password.</param>
    /// <returns>False also when the client sent no checksum.</returns>
    public bool CheckDigest(string userName, string password) =>
        IsDigest && checkDigest != null && checkDigest(userName, password);

    /// <summary>A header of the request.</summary>
    /// <param name="name">Its name; case does not matter.</param>
    /// <returns>Its value, or an empty string.</returns>
    public string GetHeader(string name) => headers.TryGetValue(name, out string value) && value != null ? value : string.Empty;

    /// <summary>A value from the query, decoded.</summary>
    /// <param name="name">Its name, for example "token" for <c>?token=...</c>.</param>
    /// <returns>The first value with this name, or null when there is none.</returns>
    public string GetQueryValue(string name)
    {
        foreach (string pair in Query.Split('&'))
        {
            int equals = pair.IndexOf('=');
            string found = equals < 0 ? pair : pair.Substring(0, equals);
            if (Decode(found) == name) return equals < 0 ? string.Empty : Decode(pair.Substring(equals + 1));
        }

        return null;
    }

    private static string WithoutPort(string host)
    {
        int colon = host.LastIndexOf(':');
        return colon > host.LastIndexOf(']') ? host.Substring(0, colon) : host;
    }

    private static string Decode(string text) => Uri.UnescapeDataString(text.Replace('+', ' '));

    private void ReadAuthorization(string authorization)
    {
        if (authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            BearerToken = authorization.Substring(7).Trim();
            return;
        }

        if (authorization.StartsWith("Digest ", StringComparison.OrdinalIgnoreCase))
        {
            if (!Credentials.ReadFields(authorization.Substring(7)).TryGetValue("username", out string claimed)) return;
            UserName = Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(claimed));
            IsDigest = true;
            return;
        }

        if (!authorization.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) return;
        byte[] decoded = new byte[authorization.Length];
        if (!Convert.TryFromBase64String(authorization.Substring(6).Trim(), decoded, out int length)) return;
        string pair = Encoding.UTF8.GetString(decoded, 0, length);
        int colon = pair.IndexOf(':');
        if (colon < 0) return;
        UserName = pair.Substring(0, colon);
        Password = pair.Substring(colon + 1);
    }
}
