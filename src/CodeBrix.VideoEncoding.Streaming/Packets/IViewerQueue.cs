namespace CodeBrix.VideoEncoding.Streaming.Packets;

/// <summary>The end of a viewer's packet queue that the viewer itself needs.</summary>
internal interface IViewerQueue
{
    /// <summary>Accepts nothing more; what is queued is still delivered unless it is discarded.</summary>
    void Complete(bool discard);
}
