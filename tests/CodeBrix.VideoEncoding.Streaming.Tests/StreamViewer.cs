using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core;

namespace CodeBrix.VideoEncoding.Streaming.Tests;

/// <summary>Watches a stream as WebM, as a player would, and takes it apart afterwards.</summary>
internal sealed class StreamViewer
{
    private readonly MemoryStream received = new MemoryStream();
    private readonly Task watching;

    public StreamViewer(LiveStream stream, CancellationToken cancellationToken)
    {
        watching = stream.WriteWebMAsync(received, cancellationToken);
    }

    /// <summary>Waits for the end of the stream and gives what it contained.</summary>
    public async Task<ReceivedStream> FinishAsync()
    {
        await watching.WaitAsync(TimeSpan.FromSeconds(60));
        return new ReceivedStream(received.ToArray());
    }
}
