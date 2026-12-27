namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>What a client wants from a server.</summary>
public enum LiveServerAction
{
    /// <summary>To watch the stream at a path, over RTSP.</summary>
    Watch = 0,

    /// <summary>To send a stream in at a path, over RTSP.</summary>
    Publish = 1,

    /// <summary>An HTTP request of any kind. Its method and path say what it is about.</summary>
    Http = 2
}
