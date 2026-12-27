using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core.Servers;

namespace CodeBrix.VideoEncoding.Streaming.Core.Client;

/// <summary>
/// One connection to an RTSP server (RFC 2326), as far as sending and receiving a stream have it in common: opening and
/// encrypting it, logging in, requests and their answers. It is used once.
/// </summary>
internal abstract class RtspClientConnection : IAsyncDisposable
{
    private const int LargestInterleavedPacket = 65535;

    private readonly RemoteCertificateValidationCallback certificateCheck;
    private readonly TimeSpan connectTimeout;
    private readonly LoginAnswer login;
    private readonly SemaphoreSlim sending = new SemaphoreSlim(1, 1);
    private readonly byte[] interleaved = new byte[LargestInterleavedPacket];

    private Stream connection;
    private ConnectionReader reader;
    private string session;
    private int lastRequest;
    private int goodbyeRequest = -1;
    private int answeredRequest;

    protected RtspClientConnection(
        RtspAddress address,
        string userName,
        string password,
        TimeSpan connectTimeout,
        TimeSpan keepAliveInterval,
        RemoteCertificateValidationCallback certificateCheck)
    {
        Address = address;
        this.connectTimeout = connectTimeout;
        KeepAliveInterval = keepAliveInterval;
        this.certificateCheck = certificateCheck;
        string name = userName ?? address.UserName;
        if (name != null) login = new LoginAnswer(name, userName != null ? password : address.Password);
    }

    protected RtspAddress Address { get; }

    protected CancellationTokenSource Lifetime { get; } = new CancellationTokenSource();

    protected TimedWriter Writer { get; private set; }

    protected IPEndPoint Server { get; private set; }

    protected IPAddress OwnAddress { get; private set; }

    /// <summary>Half the time after which the server would give the session up, or less.</summary>
    protected TimeSpan KeepAliveInterval { get; private set; }

    protected bool HasLogin => login != null;

    /// <summary>Ends when the server has answered the farewell.</summary>
    protected TaskCompletionSource GoodbyeAnswered { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Connects and gets the server ready for the stream.</summary>
    /// <exception cref="RtspConnectionException">The server did not answer in time, or refused.</exception>
    public async Task ConnectAsync(CancellationToken stop)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        using CancellationTokenRegistration end = limit.Token.UnsafeRegister(static state => ((CancellationTokenSource)state).Cancel(), Lifetime);
        limit.CancelAfter(connectTimeout);
        try
        {
            await OpenAsync().ConfigureAwait(false);
            await PrepareAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            throw new RtspConnectionException($"The server {Address.Host}:{Address.Port} was not ready within {connectTimeout.TotalSeconds:0.#} seconds.");
        }
    }

    public virtual async ValueTask DisposeAsync()
    {
        await Lifetime.CancelAsync().ConfigureAwait(false);
        if (connection != null) await connection.DisposeAsync().ConfigureAwait(false);
        Writer?.Dispose();
    }

    protected static RtspConnectionException Closed() => new RtspConnectionException("The server closed the connection.");

    /// <summary>Waits for a task whose failure does not matter: what ended the connection has been reported by the one that saw it first.</summary>
    protected static async Task ObserveAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // See above.
        }
    }

    /// <summary>Makes the requests that come before the media.</summary>
    protected abstract Task PrepareAsync();

    /// <summary>What a refusal means, in words for a user.</summary>
    protected abstract string Explain(string method, ResponseHead answer);

    /// <summary>Takes a packet that the server sent inside the connection.</summary>
    protected virtual void OnInterleaved(int channel, ReadOnlySpan<byte> packet)
    {
    }

    protected void TakeSession(ResponseHead answer)
    {
        string[] fields = answer["Session"].Split(';');
        if (fields[0].Trim().Length > 0) session = fields[0].Trim();
        foreach (string field in fields)
        {
            string text = field.Trim();
            if (!text.StartsWith("timeout=", StringComparison.OrdinalIgnoreCase)) continue;
            if (!int.TryParse(text.AsSpan(8), NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) || seconds < 1) continue;
            TimeSpan half = TimeSpan.FromSeconds(seconds / 2.0);
            if (half < KeepAliveInterval) KeepAliveInterval = half;
        }
    }

    /// <summary>Sends a request and waits for its answer. Only while nothing else reads from the connection.</summary>
    protected async Task<ResponseHead> AskAsync(string method, string url, string headers, byte[] body = null)
    {
        for (int attempt = 1; ; attempt++)
        {
            await RequestAsync(method, url, headers, body).ConfigureAwait(false);
            ResponseHead answer;
            do answer = await ReadAnswerAsync().ConfigureAwait(false);
            while (answer == null);

            if (answer.StatusCode is >= 200 and < 300) return answer;
            if (answer.StatusCode == 401 && attempt == 1 && login != null && login.TryAccept(answer.All("WWW-Authenticate"))) continue;
            throw new RtspConnectionException(answer.StatusCode, Explain(method, answer))
            {
                RedirectAddress = answer.StatusCode is 301 or 302 && answer["Location"].Length > 0 ? answer["Location"] : null
            };
        }
    }

    protected async ValueTask<int> RequestAsync(string method, string url, string headers = "", byte[] body = null)
    {
        await sending.WaitAsync(Lifetime.Token).ConfigureAwait(false);
        try
        {
            int number = ++lastRequest;
            if (method == "TEARDOWN") Volatile.Write(ref goodbyeRequest, number);
            StringBuilder text = new StringBuilder();
            text.Append(CultureInfo.InvariantCulture, $"{method} {url} RTSP/1.0\r\nCSeq: {number}\r\nUser-Agent: CodeBrix.VideoEncoding.Streaming.Core\r\n");
            if (session != null) text.Append("Session: ").Append(session).Append("\r\n");
            if (login != null)
            {
                lock (login) text.Append(login.HeaderFor(method, url));
            }

            text.Append(headers);
            if (body != null) text.Append(CultureInfo.InvariantCulture, $"Content-Length: {body.Length}\r\n");
            byte[] head = Encoding.Latin1.GetBytes(text.Append("\r\n").ToString());
            byte[] request = new byte[head.Length + (body?.Length ?? 0)];
            head.CopyTo(request, 0);
            body?.CopyTo(request, head.Length);
            await Writer.WriteAsync(request).ConfigureAwait(false);
            return number;
        }
        finally
        {
            sending.Release();
        }
    }

    /// <summary>Sends packets inside the connection, already framed.</summary>
    protected async ValueTask SendInterleavedAsync(ReadOnlyMemory<byte> data)
    {
        await sending.WaitAsync(Lifetime.Token).ConfigureAwait(false);
        try
        {
            await Writer.WriteAsync(data).ConfigureAwait(false);
        }
        finally
        {
            sending.Release();
        }
    }

    /// <summary>Reads answers and packets until the connection ends, which it reports as an exception.</summary>
    protected async Task ReadAsync()
    {
        while (true)
        {
            ResponseHead answer = await ReadAnswerAsync().ConfigureAwait(false);
            if (answer == null) continue;

            _ = int.TryParse(answer["CSeq"], NumberStyles.None, CultureInfo.InvariantCulture, out int number);
            Volatile.Write(ref answeredRequest, number);
            if (number == Volatile.Read(ref goodbyeRequest)) GoodbyeAnswered.TrySetResult();
            else if (answer.StatusCode == 454) throw new RtspConnectionException(454, "The server has ended the session.");
            else if (answer.StatusCode == 401 && login != null)
            {
                // The question has a time limit on some servers. The next sign of life answers the new one.
                lock (login) login.TryAccept(answer.All("WWW-Authenticate"));
            }
        }
    }

    /// <summary>Shows the server regularly that this side is alive.</summary>
    /// <param name="checksAnswers">Whether a missing answer ends the connection; needed over UDP, where nothing else shows it.</param>
    protected async Task KeepAliveAsync(bool checksAnswers)
    {
        while (true)
        {
            int number = await RequestAsync("OPTIONS", Address.Url).ConfigureAwait(false);
            await Task.Delay(KeepAliveInterval, Lifetime.Token).ConfigureAwait(false);
            if (checksAnswers && Volatile.Read(ref answeredRequest) < number)
                throw new RtspConnectionException($"The server has not answered for {KeepAliveInterval.TotalSeconds:0.#} seconds.");
        }
    }

    private async Task OpenAsync()
    {
        Socket socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.NoDelay = true;
            socket.SendBufferSize = ServerLimits.SendBufferSize;
            await socket.ConnectAsync(Address.Host, Address.Port, Lifetime.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            socket.Dispose();
            throw;
        }

        connection = new NetworkStream(socket, ownsSocket: true);
        Server = WithoutMapping((IPEndPoint)socket.RemoteEndPoint);
        OwnAddress = WithoutMapping((IPEndPoint)socket.LocalEndPoint).Address;
        if (Address.IsSecure)
        {
            SslStream secure = new SslStream(connection);
            connection = secure;
            await secure.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions
                {
                    TargetHost = Address.Host,
                    RemoteCertificateValidationCallback = certificateCheck
                },
                Lifetime.Token).ConfigureAwait(false);
        }

        reader = new ConnectionReader(connection);
        Writer = new TimedWriter(connection, connectTimeout, Lifetime.Token);
    }

    /// <summary>Reads the next thing the server sends. Null when it was not an answer.</summary>
    private async ValueTask<ResponseHead> ReadAnswerAsync()
    {
        int next = await reader.PeekAsync(Lifetime.Token).ConfigureAwait(false);
        if (next == '$')
        {
            await ReadInterleavedAsync().ConfigureAwait(false);
            return null;
        }

        ResponseHead head = next < 0
            ? null
            : await reader.ReadHeadAsync(static bytes => ResponseHead.Parse(bytes), Lifetime.Token).ConfigureAwait(false);
        if (head == null) throw Closed();

        int length = head.ContentLength();
        if (length > ServerLimits.MaxDescription) throw new RtspConnectionException("The server sent an answer that is too large.");
        if (length > 0)
        {
            head.Body = new byte[length];
            if (!await reader.ReadAsync(head.Body, Lifetime.Token).ConfigureAwait(false)) throw Closed();
        }

        return head.StatusCode == 0 ? null : head;
    }

    private async ValueTask ReadInterleavedAsync()
    {
        if (!await reader.ReadAsync(interleaved.AsMemory(0, 4), Lifetime.Token).ConfigureAwait(false)) throw Closed();
        int channel = interleaved[1];
        int length = BinaryPrimitives.ReadUInt16BigEndian(interleaved.AsSpan(2));
        if (!await reader.ReadAsync(interleaved.AsMemory(0, length), Lifetime.Token).ConfigureAwait(false)) throw Closed();
        OnInterleaved(channel, interleaved.AsSpan(0, length));
    }

    private static IPEndPoint WithoutMapping(IPEndPoint endPoint) =>
        endPoint.Address.IsIPv4MappedToIPv6 ? new IPEndPoint(endPoint.Address.MapToIPv4(), endPoint.Port) : endPoint;
}
