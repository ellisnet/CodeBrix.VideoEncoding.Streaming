using System;
using CodeBrix.VideoProcessing.Core.Media;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>What a stream that comes from another computer contains, as far as is known before the first picture.</summary>
/// <remarks>The size of the pictures is not part of it: a sender does not say it, the first key frame shows it.</remarks>
public sealed class LiveMediaDescription
{
    internal LiveMediaDescription(string name, bool hasVideo, FrameRate frameRate, int audioChannels)
    {
        Name = name;
        HasVideo = hasVideo;
        FrameRate = frameRate;
        AudioChannels = audioChannels;
    }

    /// <summary>The title the sender gave the stream; empty when it gave none.</summary>
    public string Name { get; }

    /// <summary>True when there is VP8 video.</summary>
    public bool HasVideo { get; }

    /// <summary>True when there is Opus sound.</summary>
    public bool HasAudio => AudioChannels > 0;

    /// <summary>The channels of the sound: 1 or 2, or 0 when there is none.</summary>
    public int AudioChannels { get; }

    /// <summary>The nominal frame rate, or unspecified when the sender does not say.</summary>
    public FrameRate FrameRate { get; }
}
