using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CodeBrix.VideoEncoding.Streaming.Core.Servers;

/// <summary>Reads what a client sends, never keeping more than one request head of it.</summary>
internal sealed class ConnectionReader
{
    private readonly Stream stream;
    private readonly byte[] buffer = new byte[ServerLimits.MaxRequestHead];

    private int start;
    private int end;

    /// <summary>Turns the bytes of a head, its empty line included, into an object.</summary>
    public delegate T HeadParser<T>(ReadOnlySpan<byte> bytes);

    public ConnectionReader(Stream stream)
    {
        this.stream = stream;
    }

    /// <summary>The next byte, left in place; -1 when the client has closed its side.</summary>
    public async ValueTask<int> PeekAsync(CancellationToken cancellationToken)
    {
        if (start == end && !await FillAsync(cancellationToken).ConfigureAwait(false)) return -1;
        return buffer[start];
    }

    /// <summary>Reads a request up to its empty line. Null when the client closed without sending one.</summary>
    /// <exception cref="RequestFormatException">The request is malformed or too large.</exception>
    public ValueTask<RequestHead> ReadHeadAsync(CancellationToken cancellationToken) =>
        ReadHeadAsync(static bytes => RequestHead.Parse(bytes), cancellationToken);

    /// <summary>Reads up to an empty line and has it parsed. Null when the other side closed without sending one.</summary>
    /// <exception cref="RequestFormatException">The head is malformed or too large.</exception>
    public async ValueTask<T> ReadHeadAsync<T>(HeadParser<T> parse, CancellationToken cancellationToken)
        where T : class
    {
        // Empty lines between requests are allowed and mean nothing.
        while (true)
        {
            int next = await PeekAsync(cancellationToken).ConfigureAwait(false);
            if (next < 0) return null;
            if (next != '\r' && next != '\n') break;
            start++;
        }

        int searched = 0;
        while (true)
        {
            int length = FindEnd(buffer.AsSpan(start, end - start), searched);
            if (length > 0)
            {
                T head = parse(buffer.AsSpan(start, length));
                start += length;
                return head;
            }

            searched = Math.Max(0, end - start - 3);
            if (end - start == buffer.Length) throw new RequestFormatException(431, "The request is too large.");
            if (!await FillAsync(cancellationToken).ConfigureAwait(false)) return null;
        }
    }

    /// <summary>Reads exactly as many bytes as the target holds. False when the client closed before.</summary>
    public async ValueTask<bool> ReadAsync(Memory<byte> target, CancellationToken cancellationToken)
    {
        while (!target.IsEmpty)
        {
            if (start == end && !await FillAsync(cancellationToken).ConfigureAwait(false)) return false;
            int length = Math.Min(target.Length, end - start);
            buffer.AsMemory(start, length).CopyTo(target);
            start += length;
            target = target.Slice(length);
        }

        return true;
    }

    /// <summary>Reads and forgets a number of bytes. False when the client closed before.</summary>
    public async ValueTask<bool> SkipAsync(int count, CancellationToken cancellationToken)
    {
        while (count > 0)
        {
            if (start == end && !await FillAsync(cancellationToken).ConfigureAwait(false)) return false;
            int length = Math.Min(count, end - start);
            start += length;
            count -= length;
        }

        return true;
    }

    private static int FindEnd(ReadOnlySpan<byte> bytes, int from)
    {
        for (int i = from; i < bytes.Length; i++)
        {
            if (bytes[i] != '\n') continue;
            if (i + 1 < bytes.Length && bytes[i + 1] == '\n') return i + 2;
            if (i + 2 < bytes.Length && bytes[i + 1] == '\r' && bytes[i + 2] == '\n') return i + 3;
        }

        return 0;
    }

    private async ValueTask<bool> FillAsync(CancellationToken cancellationToken)
    {
        if (start == end)
        {
            start = 0;
            end = 0;
        }
        else if (end == buffer.Length)
        {
            buffer.AsSpan(start, end - start).CopyTo(buffer);
            end -= start;
            start = 0;
        }

        int read = await stream.ReadAsync(buffer.AsMemory(end), cancellationToken).ConfigureAwait(false);
        end += read;
        return read > 0;
    }
}
