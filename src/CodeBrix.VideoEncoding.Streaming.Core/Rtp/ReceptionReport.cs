namespace CodeBrix.VideoEncoding.Streaming.Core.Rtp;

/// <summary>What a receiver says about one of the sources it receives.</summary>
internal readonly struct ReceptionReport
{
    public ReceptionReport(uint ssrc, int packetsLost)
    {
        Ssrc = ssrc;
        PacketsLost = packetsLost;
    }

    /// <summary>The source the report is about.</summary>
    public uint Ssrc { get; }

    /// <summary>The packets lost since the start; duplicates can make it negative.</summary>
    public int PacketsLost { get; }
}
