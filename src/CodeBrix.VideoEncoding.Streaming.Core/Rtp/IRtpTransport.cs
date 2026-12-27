using System;
using System.Threading.Tasks;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtp;

/// <summary>The way one viewer's RTP and RTCP packets travel.</summary>
internal interface IRtpTransport
{
    /// <summary>Sends a packet, or keeps a copy until <see cref="FlushAsync" />. The buffer may be reused afterwards.</summary>
    ValueTask SendAsync(RtpTrack track, bool isControl, ReadOnlyMemory<byte> packet);

    /// <summary>Sends what has been kept.</summary>
    ValueTask FlushAsync();
}
