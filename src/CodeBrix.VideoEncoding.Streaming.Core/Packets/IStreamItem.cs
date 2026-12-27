using System;

namespace CodeBrix.VideoEncoding.Streaming.Core.Packets;

/// <summary>What a viewer's queue needs to know about a packet to start, skip and measure delay.</summary>
internal interface IStreamItem
{
    /// <summary>The packet's place on the stream's timeline.</summary>
    TimeSpan Time { get; }

    /// <summary>True for a video packet a decoder can start at.</summary>
    bool IsVideoKeyFrame { get; }
}
