using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CodeBrix.VideoEncoding.Streaming.Core.Servers;

/// <summary>Writes to a stream, giving up when it accepts nothing for too long. One write at a time.</summary>
internal sealed class TimedWriter : IDisposable
{
    // The time limit is per piece, so a slow connection that does move is never mistaken for a dead one.
    private const int LargestPiece = 32 * 1024;

    private readonly Stream stream;
    private readonly CancellationToken outerToken;
    private readonly CancellationTokenSource source;

    public TimedWriter(Stream stream, TimeSpan timeout, CancellationToken cancellationToken)
    {
        this.stream = stream;
        Timeout = timeout;
        outerToken = cancellationToken;
        source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    }

    /// <summary>How long the stream may accept nothing. Changed only while nothing is being written.</summary>
    public TimeSpan Timeout { get; set; }

    /// <summary>Writes everything.</summary>
    /// <exception cref="TimeoutException">The stream accepted nothing for the whole time limit.</exception>
    public async ValueTask WriteAsync(ReadOnlyMemory<byte> data)
    {
        try
        {
            while (!data.IsEmpty)
            {
                ReadOnlyMemory<byte> piece = data.Slice(0, Math.Min(data.Length, LargestPiece));
                source.CancelAfter(Timeout);
                await stream.WriteAsync(piece, source.Token).ConfigureAwait(false);
                data = data.Slice(piece.Length);
            }

            source.CancelAfter(System.Threading.Timeout.InfiniteTimeSpan);
        }
        catch (OperationCanceledException) when (!outerToken.IsCancellationRequested)
        {
            throw NotAccepted();
        }
    }

    /// <summary>Passes on what the stream itself may still hold back.</summary>
    /// <exception cref="TimeoutException">The stream did not finish within the time limit.</exception>
    public async ValueTask FlushAsync()
    {
        try
        {
            source.CancelAfter(Timeout);
            await stream.FlushAsync(source.Token).ConfigureAwait(false);
            source.CancelAfter(System.Threading.Timeout.InfiniteTimeSpan);
        }
        catch (OperationCanceledException) when (!outerToken.IsCancellationRequested)
        {
            throw NotAccepted();
        }
    }

    public void Dispose() => source.Dispose();

    private TimeoutException NotAccepted() =>
        new TimeoutException($"The viewer's connection accepted no data for {Timeout.TotalSeconds:0.#} seconds.");
}
