namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>The way packets reach a <see cref="StreamViewer" />.</summary>
public enum ViewerTransport
{
    /// <summary>A stream the application supplied to <see cref="LiveStream.WriteWebMAsync" />.</summary>
    ApplicationStream = 0,

    /// <summary>Live WebM over HTTP, from an <see cref="HttpLiveServer" />.</summary>
    Http = 1,

    /// <summary>RTSP with the media in separate UDP packets, from an <see cref="RtspLiveServer" />.</summary>
    RtspUdp = 2,

    /// <summary>RTSP with the media inside the RTSP connection (TCP), from an <see cref="RtspLiveServer" />.</summary>
    RtspTcp = 3,

    /// <summary>RTSP to a server that an <see cref="RtspPublisher" /> sends the stream to.</summary>
    RtspPublish = 4
}
