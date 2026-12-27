namespace CodeBrix.VideoEncoding.Streaming.Files;

/// <summary>What <see cref="MediaQueue.Take" /> found.</summary>
internal enum QueueResult
{
    /// <summary>The next moment.</summary>
    Taken,

    /// <summary>It has not been decoded yet.</summary>
    NotReady,

    /// <summary>Everything has been taken, and nothing more comes.</summary>
    End,
}
