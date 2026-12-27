using System;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;
using CodeBrix.VideoProcessing.Core.Encoding;
using CodeBrix.VideoProcessing.Core.Media;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>
/// Describes the video and sound a <see cref="LiveStream" /> will be given, and how it treats its viewers.
/// <see cref="Width" /> and <see cref="Height" /> are required; everything else has a default.
/// </summary>
/// <remarks>The stream takes a copy when it is created; later changes to the options have no effect on it.</remarks>
public sealed class LiveStreamOptions
{
    internal const string DefaultName = "Live";

    /// <summary>
    /// What players show as the title of the stream: the WebM title and the RTSP session name. Default "Live".
    /// </summary>
    public string Name { get; set; } = DefaultName;

    /// <summary>
    /// The codec of the video packets: <see cref="VideoCodecIds.Vp8" /> (the default) or
    /// <see cref="VideoCodecIds.Vp9" />. Only VP8 can be served over RTSP.
    /// </summary>
    public string VideoCodecId { get; set; } = VideoCodecIds.Vp8;

    /// <summary>The width of the pictures in pixels. Required, and fixed for the life of the stream.</summary>
    public int Width { get; set; }

    /// <summary>The height of the pictures in pixels. Required, and fixed for the life of the stream.</summary>
    public int Height { get; set; }

    /// <summary>
    /// The nominal frame rate, as information for players only; packet times never come from it. Default
    /// unspecified.
    /// </summary>
    public FrameRate FrameRate { get; set; }

    /// <summary>The YUV matrix players should use, written to WebM. Default unspecified (nothing is written).</summary>
    public VideoColorMatrix ColorMatrix { get; set; }

    /// <summary>The sample range, written to WebM. Default unspecified (nothing is written).</summary>
    public VideoColorRange ColorRange { get; set; }

    /// <summary>The colour primaries, written to WebM. Default unspecified (nothing is written).</summary>
    public VideoColorPrimaries ColorPrimaries { get; set; }

    /// <summary>The transfer characteristics, written to WebM. Default unspecified (nothing is written).</summary>
    public VideoColorTransfer ColorTransfer { get; set; }

    /// <summary>
    /// The Opus identification header ("OpusHead", RFC 7845) of the sound, as an Opus encoder supplies it. Empty (the
    /// default) means the stream has no sound.
    /// </summary>
    public ReadOnlyMemory<byte> OpusHeader { get; set; }

    /// <summary>
    /// The shortest time between two key frames that <see cref="LiveStream.TakeKeyFrameRequest" /> asks for, however
    /// many viewers join. Default one second.
    /// </summary>
    public TimeSpan MinKeyFrameRequestInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How far a viewer may fall behind before the packets waiting for it are thrown away and it goes on from the
    /// next key frame. Default five seconds.
    /// </summary>
    public TimeSpan MaxViewerBacklog { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a viewer's connection may accept no data at all before it is closed. Default 15 seconds.</summary>
    public TimeSpan ViewerTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The longest time a WebM packet is held back so that sound and video leave in time order. Default 150
    /// milliseconds; zero never waits.
    /// </summary>
    public TimeSpan InterleaveDelay { get; set; } = TimeSpan.FromMilliseconds(150);

    internal bool HasAudio => !OpusHeader.IsEmpty;

    internal bool IsVp8 => string.Equals(VideoCodecId, VideoCodecIds.Vp8, StringComparison.OrdinalIgnoreCase);

    internal bool IsVp9 => string.Equals(VideoCodecId, VideoCodecIds.Vp9, StringComparison.OrdinalIgnoreCase);

    internal LiveStreamOptions Copy() => (LiveStreamOptions)MemberwiseClone();

    internal LiveStreamOptions CheckedCopy()
    {
        if (string.IsNullOrWhiteSpace(Name)) throw new ArgumentException("The stream needs a name.", nameof(Name));
        if (!IsVp8 && !IsVp9)
            throw new ArgumentException($"'{VideoCodecId}' cannot be streamed. Use VideoCodecIds.Vp8 or VideoCodecIds.Vp9.", nameof(VideoCodecId));

        int largest = IsVp8 ? 16383 : 65535;
        if (Width < 1 || Width > largest) throw new ArgumentOutOfRangeException(nameof(Width), Width, $"The width must be 1 to {largest}.");
        if (Height < 1 || Height > largest) throw new ArgumentOutOfRangeException(nameof(Height), Height, $"The height must be 1 to {largest}.");
        if (!Enum.IsDefined(ColorMatrix)) throw new ArgumentOutOfRangeException(nameof(ColorMatrix), ColorMatrix, "Unknown colour matrix.");
        if (!Enum.IsDefined(ColorRange)) throw new ArgumentOutOfRangeException(nameof(ColorRange), ColorRange, "Unknown colour range.");
        if (!Enum.IsDefined(ColorPrimaries)) throw new ArgumentOutOfRangeException(nameof(ColorPrimaries), ColorPrimaries, "Unknown colour primaries.");
        if (!Enum.IsDefined(ColorTransfer)) throw new ArgumentOutOfRangeException(nameof(ColorTransfer), ColorTransfer, "Unknown colour transfer.");
        if (HasAudio && !OpusHeaderInfo.TryRead(OpusHeader.Span, out _))
            throw new ArgumentException("The bytes are not an Opus identification header (OpusHead).", nameof(OpusHeader));

        TimeSpan longest = TimeSpan.FromHours(1);
        CheckTime(MinKeyFrameRequestInterval, TimeSpan.Zero, longest, nameof(MinKeyFrameRequestInterval));
        CheckTime(MaxViewerBacklog, TimeSpan.FromMilliseconds(100), longest, nameof(MaxViewerBacklog));
        CheckTime(ViewerTimeout, TimeSpan.FromMilliseconds(100), longest, nameof(ViewerTimeout));
        CheckTime(InterleaveDelay, TimeSpan.Zero, TimeSpan.FromSeconds(5), nameof(InterleaveDelay));

        LiveStreamOptions copy = Copy();
        copy.OpusHeader = OpusHeader.ToArray();
        return copy;
    }

    private static void CheckTime(TimeSpan value, TimeSpan smallest, TimeSpan largest, string name)
    {
        if (value < smallest || value > largest)
            throw new ArgumentOutOfRangeException(name, value, $"The time must be {smallest} to {largest}.");
    }
}
