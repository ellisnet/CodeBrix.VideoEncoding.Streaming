namespace CodeBrix.VideoEncoding.Streaming;

/// <summary>Whether the stream of a <see cref="VideoFileStreamer" /> has sound.</summary>
public enum StreamSoundMode
{
    /// <summary>
    /// The stream has sound when its first file has. Later files without sound are streamed with silence; the sound
    /// of later files is left out when the first one had none.
    /// </summary>
    Auto,

    /// <summary>
    /// The stream always has sound, and carries silence where a file has none. The right choice for a list that
    /// mixes files with and without sound.
    /// </summary>
    Always,

    /// <summary>The stream has no sound, whatever the files contain.</summary>
    Never,
}
