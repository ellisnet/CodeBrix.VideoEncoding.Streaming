using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core.Servers;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests.Client;

/// <summary>An RTSP server that takes a stream in, as far as the protocol goes. One connection after the other.</summary>
internal sealed class TestRelay : IAsyncDisposable
{
    private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new CancellationTokenSource();
    private readonly Socket[] sockets = new Socket[4];
    private readonly Task serving;

    private TcpClient current;

    public TestRelay()
    {
        listener.Start();
        serving = ServeAsync();
    }

    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    /// <summary>Makes the relay talk TLS.</summary>
    public X509Certificate2 Certificate { get; set; }

    /// <summary>Gives the whole answer to a request instead of the usual one, when it is not null.</summary>
    public Func<RequestHead, string> Answer { get; set; } = _ => null;

    public ConcurrentQueue<RequestHead> Requests { get; } = new ConcurrentQueue<RequestHead>();

    public string Description { get; private set; }

    public int ConnectionCount { get; private set; }

    public bool IsRecording { get; private set; }

    /// <summary>Protected by itself: it is filled while a test looks.</summary>
    public RtpReceiver Video { get; private set; } = new RtpReceiver();

    public RtpReceiver Audio { get; private set; } = new RtpReceiver();

    public Exception Failure { get; private set; }

    public string Url(string path = "/webcam") => $"{(Certificate == null ? "rtsp" : "rtsps")}://127.0.0.1:{Port}{path}";

    public int VideoCount
    {
        get
        {
            lock (sockets) return Video.Units.Count;
        }
    }

    public int AudioCount
    {
        get
        {
            lock (sockets) return Audio.Units.Count;
        }
    }

    /// <summary>Cuts the connection without a word.</summary>
    public void Drop() => current.Close();

    /// <summary>Reports lost video packets over UDP.</summary>
    public async Task ReportLossAsync(int lost)
    {
        byte[] report = new byte[32];
        report[0] = 0x81;
        report[1] = 201;
        report[3] = 7;
        BinaryPrimitives.WriteUInt32BigEndian(report.AsSpan(8), Video.Ssrc);
        BinaryPrimitives.WriteInt32BigEndian(report.AsSpan(12), lost);
        int port = int.Parse(Regex.Match(ClientPorts[0], "[0-9]+$").Value, CultureInfo.InvariantCulture);
        await sockets[1].SendToAsync(report, new IPEndPoint(IPAddress.Loopback, port));
    }

    public List<string> ClientPorts { get; } = new List<string>();

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        listener.Stop();
        current?.Dispose();
        await serving;
        foreach (Socket socket in sockets) socket?.Dispose();
    }

    private async Task ServeAsync()
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                current = await listener.AcceptTcpClientAsync(stop.Token);
                ConnectionCount++;
                lock (sockets) (Video, Audio) = (new RtpReceiver(), new RtpReceiver());
                await ServeConnectionAsync(current);
            }
            catch (InvalidDataException failure)
            {
                Failure = failure;
            }
            catch (Exception)
            {
                // The connection is over; the publisher may come back.
            }
            finally
            {
                IsRecording = false;
                current?.Dispose();
            }
        }
    }

    private async Task ServeConnectionAsync(TcpClient client)
    {
        Stream stream = client.GetStream();
        if (Certificate != null)
        {
            SslStream secure = new SslStream(stream);
            await secure.AuthenticateAsServerAsync(Certificate);
            stream = secure;
        }

        ConnectionReader reader = new ConnectionReader(stream);
        while (true)
        {
            int next = await reader.PeekAsync(stop.Token);
            if (next < 0) return;
            if (next == '$')
            {
                byte[] frame = new byte[4];
                await reader.ReadAsync(frame, stop.Token);
                byte[] packet = new byte[BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(2))];
                if (!await reader.ReadAsync(packet, stop.Token)) return;
                Add(frame[1], packet);
                continue;
            }

            RequestHead request = await reader.ReadHeadAsync(stop.Token);
            if (request == null) return;
            byte[] body = new byte[request.ContentLength()];
            await reader.ReadAsync(body, stop.Token);
            if (request.Method == "ANNOUNCE") Description = Encoding.UTF8.GetString(body);
            string answer = Answer(request) ?? Accept(request);
            if (answer.Length > 0)
            {
                string end = answer.EndsWith("\r\n", StringComparison.Ordinal) ? "\r\n" : "\r\n\r\n";
                answer = $"RTSP/1.0 {answer}{end}".Replace("CSEQ", $"CSeq: {request["CSeq"]}", StringComparison.Ordinal);
                await stream.WriteAsync(Encoding.Latin1.GetBytes(answer), stop.Token);
            }

            if (request.Method == "RECORD") IsRecording = answer.Contains(" 200 ", StringComparison.Ordinal);
            Requests.Enqueue(request);
        }
    }

    private string Accept(RequestHead request)
    {
        if (request.Method != "SETUP") return "200 OK\r\nCSEQ\r\nSession: abc123;timeout=60";

        string transport = request["Transport"];
        Match ports = Regex.Match(transport, "client_port=([0-9]+-[0-9]+)");
        if (ports.Success)
        {
            int first = ClientPorts.Count * 2;
            ClientPorts.Add(ports.Groups[1].Value);
            for (int i = first; i < first + 2; i++)
            {
                sockets[i] = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveBufferSize = 1 << 20 };
                sockets[i].Bind(new IPEndPoint(IPAddress.Loopback, 0));
                _ = ReceiveAsync(i);
            }

            transport += $";server_port={Port(first)}-{Port(first + 1)}";
        }

        return $"200 OK\r\nCSEQ\r\nSession: abc123;timeout=60\r\nTransport: {transport}";

        int Port(int index) => ((IPEndPoint)sockets[index].LocalEndPoint).Port;
    }

    private async Task ReceiveAsync(int index)
    {
        byte[] buffer = new byte[4096];
        try
        {
            while (true)
            {
                int length = await sockets[index].ReceiveAsync(buffer, SocketFlags.None, stop.Token);
                Add(index, buffer.AsMemory(0, length).ToArray());
            }
        }
        catch (Exception failure)
        {
            if (failure is InvalidDataException) Failure = failure;
        }
    }

    private void Add(int channel, byte[] packet)
    {
        lock (sockets)
        {
            RtpReceiver receiver = channel < 2 ? Video : Audio;
            if (channel % 2 == 0) receiver.AddMedia(packet);
            else receiver.AddControl(packet);
        }
    }
}
