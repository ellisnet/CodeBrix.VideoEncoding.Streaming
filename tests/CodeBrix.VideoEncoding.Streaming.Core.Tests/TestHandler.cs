using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

/// <summary>A handler that answers as a test tells it to, and remembers what it was asked.</summary>
internal sealed class TestHandler : ILiveServerHandler
{
    private int openLeases;

    public Func<LiveServerRequest, LiveServerReply> Answer { get; set; } = _ => LiveServerReply.Refuse(404);

    public ConcurrentQueue<LiveServerRequest> Requests { get; } = new ConcurrentQueue<LiveServerRequest>();

    public int OpenLeases => Volatile.Read(ref openLeases);

    public IDisposable Lease()
    {
        Interlocked.Increment(ref openLeases);
        return new Held(this);
    }

    public ValueTask<LiveServerReply> AnswerAsync(LiveServerRequest request, CancellationToken cancellationToken)
    {
        Requests.Enqueue(request);
        return ValueTask.FromResult(Answer(request));
    }

    private sealed class Held : IDisposable
    {
        private readonly TestHandler owner;

        public Held(TestHandler owner)
        {
            this.owner = owner;
        }

        public void Dispose() => Interlocked.Decrement(ref owner.openLeases);
    }
}
