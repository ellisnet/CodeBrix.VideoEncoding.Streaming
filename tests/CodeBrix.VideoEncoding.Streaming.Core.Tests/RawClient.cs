using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

/// <summary>A TCP client that sends exactly what a test tells it to, right or wrong.</summary>
internal sealed class RawClient : IDisposable
{
    private readonly TcpClient client;
    private readonly List<byte> received = new List<byte>();

    private RawClient(TcpClient client)
    {
        this.client = client;
        Stream = client.GetStream();
    }

    public NetworkStream Stream { get; }

    public static async Task<RawClient> ConnectAsync(IPEndPoint server)
    {
        TcpClient client = new TcpClient(server.AddressFamily);
        await client.ConnectAsync(server, TestContext.Current.CancellationToken);
        return new RawClient(client);
    }

    public Task SendAsync(string text) => SendAsync(Encoding.Latin1.GetBytes(text));

    public Task SendAsync(byte[] bytes) => Stream.WriteAsync(bytes, TestContext.Current.CancellationToken).AsTask();

    /// <summary>Reads a status line and headers up to the empty line.</summary>
    public async Task<string> ReadHeadAsync()
    {
        StringBuilder head = new StringBuilder();
        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            byte[] one = await ReadAsync(1);
            head.Append((char)one[0]);
        }

        return head.ToString();
    }

    public async Task<byte[]> ReadAsync(int count)
    {
        byte[] bytes = new byte[count];
        await Wait.For(Stream.ReadExactlyAsync(bytes, TestContext.Current.CancellationToken).AsTask());
        return bytes;
    }

    /// <summary>Everything until the server closes; a reset counts as closing.</summary>
    public async Task<byte[]> ReadToEndAsync()
    {
        using MemoryStream all = new MemoryStream();
        try
        {
            await Wait.For(Stream.CopyToAsync(all, TestContext.Current.CancellationToken));
        }
        catch (IOException)
        {
            // Closed with unread input: the operating system answers with a reset.
        }

        return all.ToArray();
    }

    /// <summary>Reads WebM until it fulfils a condition.</summary>
    public async Task<WebMDocument> ReadWebMAsync(Func<WebMDocument, bool> isEnough)
    {
        byte[] buffer = new byte[64 * 1024];
        while (true)
        {
            WebMDocument document = WebMDocument.Read(received.ToArray());
            if (isEnough(document)) return document;
            int read = await Wait.For(Stream.ReadAsync(buffer, TestContext.Current.CancellationToken).AsTask());
            if (read == 0) throw new EndOfStreamException("The server closed the connection.");
            received.AddRange(buffer.AsSpan(0, read));
        }
    }

    public void Dispose() => client.Dispose();
}
