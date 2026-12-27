using System;
using System.IO;
using System.Net.Sockets;
using System.Security.Authentication;
using CodeBrix.VideoEncoding.Streaming.Core.Servers;

namespace CodeBrix.VideoEncoding.Streaming.Core.Client;

/// <summary>Puts what went wrong with a connection to an RTSP server into words for a user.</summary>
internal static class ConnectionFailure
{
    /// <param name="failure">What happened.</param>
    /// <param name="address">The server's address.</param>
    /// <param name="activity">What was being done, at the start of a sentence: "Publishing".</param>
    public static RtspConnectionException Explain(Exception failure, RtspAddress address, string activity) => failure switch
    {
        RtspConnectionException known => known,
        SocketException => new RtspConnectionException($"The server {address.Host}:{address.Port} cannot be reached: {failure.Message}", failure),
        AuthenticationException => new RtspConnectionException($"No encrypted connection with {address.Host}:{address.Port}: {failure.Message}", failure),
        TimeoutException => new RtspConnectionException("The connection has not taken any data for too long.", failure),
        RequestFormatException => new RtspConnectionException($"{address.Host}:{address.Port} does not answer like an RTSP server.", failure),
        IOException => new RtspConnectionException($"The connection was lost: {failure.Message}", failure),
        _ => new RtspConnectionException($"{activity} failed: {failure.Message}", failure)
    };
}
