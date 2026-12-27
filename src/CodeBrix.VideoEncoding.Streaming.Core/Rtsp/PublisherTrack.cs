using System.Net;
using CodeBrix.VideoEncoding.Streaming.Core.Rtp;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtsp;

/// <summary>One track that a client sends in, and the way it comes.</summary>
internal sealed class PublisherTrack
{
    public PublisherTrack(RtpTrackReceiver receiver)
    {
        Receiver = receiver;
    }

    public RtpTrackReceiver Receiver { get; }

    /// <summary>TCP only: the channel numbers inside the connection; -1 otherwise.</summary>
    public int MediaChannel { get; set; } = -1;

    public int ControlChannel { get; set; } = -1;

    /// <summary>UDP only: where the client sends from.</summary>
    public SocketAddress MediaAddress { get; set; }

    public SocketAddress ControlAddress { get; set; }
}
