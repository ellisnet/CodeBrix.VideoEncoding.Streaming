using System;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>One encoded picture or piece of sound that has been received from another computer.</summary>
public readonly struct LivePacket
{
    /// <summary>Creates a packet.</summary>
    /// <param name="isVideo">True for a picture (VP8), false for sound (Opus).</param>
    /// <param name="data">The encoded bytes. They must not change afterwards.</param>
    /// <param name="time">When it was captured, on a clock that sound and video share.</param>
    /// <param name="isKeyFrame">For a picture: whether a decoder can start with it.</param>
    /// <param name="followsLoss">Whether something of the same track is missing before it.</param>
    public LivePacket(bool isVideo, ReadOnlyMemory<byte> data, TimeSpan time, bool isKeyFrame, bool followsLoss)
    {
        IsVideo = isVideo;
        Data = data;
        Time = time;
        IsKeyFrame = isKeyFrame;
        FollowsLoss = followsLoss;
    }

    /// <summary>True for a picture (VP8), false for sound (Opus).</summary>
    public bool IsVideo { get; }

    /// <summary>The encoded bytes: one whole picture, or one Opus packet. Nobody changes them, so they can be kept.</summary>
    public ReadOnlyMemory<byte> Data { get; }

    /// <summary>
    /// When it was captured. The clock starts anywhere; what counts is that sound and video use the same one, so that
    /// what belongs together has the same time.
    /// </summary>
    public TimeSpan Time { get; }

    /// <summary>For a picture: true when a decoder can start with it.</summary>
    public bool IsKeyFrame { get; }

    /// <summary>
    /// True when something of the same track was lost on the way before this packet. Pictures up to the next key frame
    /// may then show faults.
    /// </summary>
    public bool FollowsLoss { get; }
}
