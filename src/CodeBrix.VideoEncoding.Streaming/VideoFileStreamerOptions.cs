using System;
using CodeBrix.Imaging;
using CodeBrix.VideoEncoding.Streaming.Core;
using CodeBrix.VideoProcessing.Core.Encoding;
using CodeBrix.VideoProcessing.Core.Media;

namespace CodeBrix.VideoEncoding.Streaming;

/// <summary>How a <see cref="VideoFileStreamer" /> streams. Read once, when the streamer is created.</summary>
public sealed class VideoFileStreamerOptions
{
    /// <summary>
    /// Creates the video encoder. Must be set. The request it is given says what the encoder will receive: the size,
    /// the frame rate, 8-bit I420, the colour matrix, limited range, and how often a key frame is wanted. Return an
    /// encoder made with this request and set up for live use. The streamer disposes of it.
    /// </summary>
    /// <remarks>
    /// Called once, by the constructor of the streamer. An encoder that has a delay of several pictures works too, but
    /// makes viewers wait longer.
    /// </remarks>
    public Func<VideoEncoderRequest, IVideoEncoder> CreateEncoder { get; set; }

    /// <summary>What the encoder produces: <c>vp8</c> (the default) or <c>vp9</c>, as in <see cref="VideoCodecIds" />.</summary>
    public string VideoCodecId { get; set; } = VideoCodecIds.Vp8;

    /// <summary>Drawn over every picture, or null for nothing. It stays the caller's, who disposes of it afterwards.</summary>
    public OverlayCompositor Overlay { get; set; }

    /// <summary>True to begin again with the first file after the last one, until stopped. Default false.</summary>
    public bool Loop { get; set; }

    /// <summary>The name of the stream, as players show it. Default "Live".</summary>
    public string Name { get; set; } = new LiveStreamOptions().Name;

    /// <summary>
    /// The width of the stream in pixels; 0 (the default) to take the size of the first file. Set it together with
    /// <see cref="Height" />. Pictures of another size are scaled as a whole and centred on
    /// <see cref="BackgroundColor" />.
    /// </summary>
    public int Width { get; set; }

    /// <summary>The height of the stream in pixels, or 0. See <see cref="Width" />.</summary>
    public int Height { get; set; }

    /// <summary>
    /// The pictures per second of the stream; unspecified (the default) to take the rate of the first file. Files with
    /// another rate keep their speed: pictures are repeated or left out.
    /// </summary>
    public FrameRate FrameRate { get; set; }

    /// <summary>
    /// The colour matrix of the stream: <see cref="VideoColorMatrix.Bt601" /> (the default, and the only one VP8
    /// knows) or <see cref="VideoColorMatrix.Bt709" />. Files with another one are converted.
    /// </summary>
    public VideoColorMatrix ColorMatrix { get; set; } = VideoColorMatrix.Bt601;

    /// <summary>
    /// What is seen where a file has no picture: beside one with other proportions, and through the transparent parts
    /// of one with an alpha plane. Default black. Its own alpha is ignored.
    /// </summary>
    public Color BackgroundColor { get; set; } = Color.Black;

    /// <summary>Whether the stream has sound. Default <see cref="StreamSoundMode.Auto" />.</summary>
    public StreamSoundMode Sound { get; set; } = StreamSoundMode.Auto;

    /// <summary>The bit rate of the sound in bits per second, 6000 to 510000. Default 96000. Sound is always stereo.</summary>
    public int SoundBitrate { get; set; } = 96000;

    internal VideoFileStreamerOptions Copy() => (VideoFileStreamerOptions)MemberwiseClone();

    internal void Validate()
    {
        if (CreateEncoder == null) throw new ArgumentException($"{nameof(CreateEncoder)} must be set.", "options");
        if (Width != 0 || Height != 0)
        {
            const int Smallest = 16;
            const int Largest = 16383;
            if (Width < Smallest || Width > Largest || Height < Smallest || Height > Largest)
                throw new ArgumentException($"{nameof(Width)} and {nameof(Height)} must both be 0, or both {Smallest} to {Largest}; they are {Width} x {Height}.", "options");
        }

        if (!Streaming.Overlay.RgbWeights.IsSupported(ColorMatrix))
            throw new ArgumentException($"{nameof(ColorMatrix)} must be Bt601 or Bt709.", "options");
        if (Overlay != null && Overlay.ColorMatrix != ColorMatrix)
            throw new ArgumentException($"The overlay is made for {Overlay.ColorMatrix} pictures, the stream has {ColorMatrix}.", "options");
        if (Sound is < StreamSoundMode.Auto or > StreamSoundMode.Never) throw new ArgumentException($"{nameof(Sound)} is not a known value.", "options");
        if (SoundBitrate is < 6000 or > 510000) throw new ArgumentException($"{nameof(SoundBitrate)} must be 6000 to 510000.", "options");
    }
}
