namespace CodeBrix.VideoEncoding.Streaming.Core.Rtsp;

/// <summary>One track in a session description that can be received here.</summary>
internal sealed class MediaTrackInfo
{
    public MediaTrackInfo(bool isVideo, int payloadType, string control)
    {
        IsVideo = isVideo;
        PayloadType = payloadType;
        Control = control;
    }

    public bool IsVideo { get; }

    public int PayloadType { get; }

    /// <summary>The track's own address, or the end of it; empty when the session has one track without an address.</summary>
    public string Control { get; }
}
