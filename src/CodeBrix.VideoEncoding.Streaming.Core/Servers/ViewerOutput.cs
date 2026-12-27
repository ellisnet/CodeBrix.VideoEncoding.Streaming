using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CodeBrix.VideoEncoding.Streaming.Core.Servers;

/// <summary>
/// Collects the small pieces written for one viewer, so that they leave in few network writes, and counts the bytes.
/// Large pieces are not copied.
/// </summary>
internal sealed class ViewerOutput : IDisposable
{
    private readonly byte[] buffer = new byte[16 * 1024];
    private readonly StreamViewer viewer;
    private readonly CancellationTokenSource lifetime;
    private readonly TimedWriter writer;

    private int buffered;

    public ViewerOutput(Stream stream, StreamViewer viewer, TimeSpan timeout, CancellationToken cancellationToken)
    {
        this.viewer = viewer;
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(viewer.Token, cancellationToken);
        writer = new TimedWriter(stream, timeout, lifetime.Token);
    }

    /// <summary>Cancelled when the viewer has to go, for whatever reason.</summary>
    public CancellationToken Token => lifetime.Token;

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> data)
    {
        if (data.Length > buffer.Length - buffered) await WriteBufferAsync().ConfigureAwait(false);

        if (data.Length > buffer.Length / 2)
        {
            await WriteBufferAsync().ConfigureAwait(false);
            await writer.WriteAsync(data).ConfigureAwait(false);
            viewer.AddBytesSent(data.Length);
            return;
        }

        data.CopyTo(buffer.AsMemory(buffered));
        buffered += data.Length;
    }

    public async ValueTask FlushAsync()
    {
        await WriteBufferAsync().ConfigureAwait(false);
        await writer.FlushAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        writer.Dispose();
        lifetime.Dispose();
    }

    private async ValueTask WriteBufferAsync()
    {
        if (buffered == 0) return;

        await writer.WriteAsync(buffer.AsMemory(0, buffered)).ConfigureAwait(false);
        viewer.AddBytesSent(buffered);
        buffered = 0;
    }
}
