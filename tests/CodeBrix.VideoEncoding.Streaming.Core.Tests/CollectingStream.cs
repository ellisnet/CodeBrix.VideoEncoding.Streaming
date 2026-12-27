using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

/// <summary>A write-only stream that keeps everything, and can stop accepting data as a slow network does.</summary>
internal sealed class CollectingStream : Stream
{
    private readonly object sync = new object();
    private readonly MemoryStream received = new MemoryStream();
    private TaskCompletionSource gate = Open();

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    /// <summary>True while a write is being held up.</summary>
    public bool IsHoldingAWrite { get; private set; }

    public void Stall() => gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Resume() => gate.TrySetResult();

    public WebMDocument Document()
    {
        lock (sync) return WebMDocument.Read(received.ToArray());
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        IsHoldingAWrite = !gate.Task.IsCompleted;
        await gate.Task.WaitAsync(cancellationToken);
        IsHoldingAWrite = false;
        lock (sync) received.Write(buffer.Span);
    }

    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public override void Flush() => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private static TaskCompletionSource Open()
    {
        TaskCompletionSource open = new TaskCompletionSource();
        open.SetResult();
        return open;
    }
}
