using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

/// <summary>An RTSP player as far as the protocol goes: it asks, answers log-in questions and collects packets.</summary>
internal sealed class RtspTestClient : IDisposable
{
    private readonly RawClient connection;
    private readonly Socket[] sockets = new Socket[4];
    private int sequence;

    private RtspTestClient(RawClient connection, IPEndPoint server, string path)
    {
        this.connection = connection;
        Url = $"rtsp://{server}{path}";
    }

    public string Url { get; }

    public string Session { get; private set; }

    public string Nonce { get; private set; }

    public (string User, string Password)? Login { get; set; }

    public RtpReceiver Video { get; } = new RtpReceiver();

    public RtpReceiver Audio { get; } = new RtpReceiver();

    public RawClient Connection => connection;

    public static Task<RtspTestClient> ConnectAsync(RtspLiveServer server, string path = "/webcam") => ConnectAsync(server.LocalEndPoint, path);

    public static async Task<RtspTestClient> ConnectAsync(IPEndPoint server, string path = "/webcam") =>
        new RtspTestClient(await RawClient.ConnectAsync(server), server, path);

    /// <summary>Sends a request and returns the answer's head, with the body behind it.</summary>
    public async Task<string> AskAsync(string method, string suffix = "", string headers = "", string body = "")
    {
        await SendAsync(method, suffix, headers, body);
        return await ReadAnswerAsync();
    }

    public Task SendAsync(string method, string suffix = "", string headers = "", string body = "")
    {
        string address = Url + suffix;
        StringBuilder text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{method} {address} RTSP/1.0\r\nCSeq: {++sequence}\r\n");
        if (Session != null) text.Append("Session: ").Append(Session).Append("\r\n");
        if (Login != null && Nonce != null)
        {
            string secret = Md5($"{Login.Value.User}:Live video:{Login.Value.Password}");
            string answer = Md5($"{secret}:{Nonce}:{Md5($"{method}:{address}")}");
            text.Append(CultureInfo.InvariantCulture, $"Authorization: Digest username=\"{Login.Value.User}\", realm=\"Live video\", nonce=\"{Nonce}\", uri=\"{address}\", response=\"{answer}\"\r\n");
        }

        text.Append(headers);
        if (body.Length > 0) text.Append(CultureInfo.InvariantCulture, $"Content-Length: {body.Length}\r\n");
        return connection.SendAsync(text.Append("\r\n").Append(body).ToString());
    }

    public async Task<string> ReadAnswerAsync()
    {
        // Media may come before the answer.
        byte[] first = await connection.ReadAsync(1);
        while (first[0] == '$')
        {
            await ReadInterleavedAsync(hasDollar: true);
            first = await connection.ReadAsync(1);
        }

        string answer = (char)first[0] + await connection.ReadHeadAsync();
        Match length = Regex.Match(answer, "Content-Length: ([0-9]+)");
        if (length.Success) answer += Encoding.UTF8.GetString(await connection.ReadAsync(int.Parse(length.Groups[1].Value, CultureInfo.InvariantCulture)));
        Match nonce = Regex.Match(answer, "nonce=\"([0-9a-f]+)\"");
        if (nonce.Success) Nonce = nonce.Groups[1].Value;
        Match session = Regex.Match(answer, "Session: ([0-9a-f]+)");
        if (session.Success) Session = session.Groups[1].Value;
        return answer;
    }

    /// <summary>Asks for both tracks over TCP and starts.</summary>
    public async Task<string> PlayTcpAsync()
    {
        await AskAsync("SETUP", "/trackID=0", "Transport: RTP/AVP/TCP;unicast;interleaved=0-1\r\n");
        await AskAsync("SETUP", "/trackID=1", "Transport: RTP/AVP/TCP;unicast;interleaved=2-3\r\n");
        return await AskAsync("PLAY");
    }

    /// <summary>Asks for both tracks over UDP and starts. Returns the answer to the first SETUP.</summary>
    public async Task<string> PlayUdpAsync(IPAddress address)
    {
        for (int i = 0; i < 4; i++)
        {
            sockets[i] = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp) { ReceiveBufferSize = 1 << 20 };
            sockets[i].Bind(new IPEndPoint(address, 0));
        }

        string setup = await AskAsync("SETUP", "/trackID=0", $"Transport: RTP/AVP;unicast;client_port={Port(0)}-{Port(1)}\r\n");
        await AskAsync("SETUP", "/trackID=1", $"Transport: RTP/AVP;unicast;client_port={Port(2)}-{Port(3)}\r\n");
        await AskAsync("PLAY");
        return setup;
    }

    /// <summary>Reads packets inside the connection until there are enough.</summary>
    public async Task ReceiveTcpAsync(Func<bool> isEnough)
    {
        while (!isEnough()) await ReadInterleavedAsync(hasDollar: false);
    }

    /// <summary>Reads UDP packets until there are enough.</summary>
    public async Task ReceiveUdpAsync(Func<bool> isEnough)
    {
        byte[] buffer = new byte[2048];
        await Wait.Until(
            () =>
            {
                for (int i = 0; i < 4; i++)
                {
                    while (sockets[i].Available > 0)
                    {
                        int length = sockets[i].Receive(buffer);
                        Add(i, buffer.AsSpan(0, length));
                    }
                }

                return isEnough();
            },
            "the UDP packets");
    }

    /// <summary>Sends a receiver report for the video, over the way the media comes.</summary>
    public async Task ReportAsync(int packetsLost, IPEndPoint controlEndPoint = null)
    {
        byte[] report = new byte[32];
        report[0] = 0x81;
        report[1] = 201;
        report[3] = 7;
        BinaryPrimitives.WriteUInt32BigEndian(report.AsSpan(8), Video.Ssrc);
        BinaryPrimitives.WriteInt32BigEndian(report.AsSpan(12), packetsLost & 0xFFFFFF);
        if (controlEndPoint == null) await connection.SendAsync(new byte[] { (byte)'$', 1, 0, 32 });
        if (controlEndPoint == null) await connection.SendAsync(report);
        else await sockets[1].SendToAsync(report, controlEndPoint, TestContext.Current.CancellationToken);
    }

    public void Dispose()
    {
        connection.Dispose();
        foreach (Socket socket in sockets) socket?.Dispose();
    }

    private static string Md5(string text) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text)));

    private int Port(int index) => ((IPEndPoint)sockets[index].LocalEndPoint).Port;

    private async Task ReadInterleavedAsync(bool hasDollar)
    {
        byte[] start = await connection.ReadAsync(hasDollar ? 3 : 4);
        ReadOnlyMemory<byte> fields = start.AsMemory(hasDollar ? 0 : 1);
        byte[] packet = await connection.ReadAsync(BinaryPrimitives.ReadUInt16BigEndian(fields.Span.Slice(1)));
        Add(fields.Span[0], packet);
    }

    private void Add(int channel, ReadOnlySpan<byte> packet)
    {
        RtpReceiver receiver = channel < 2 ? Video : Audio;
        if (channel % 2 == 0) receiver.AddMedia(packet);
        else receiver.AddControl(packet);
    }
}
