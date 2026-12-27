using System;

namespace CodeBrix.VideoEncoding.Streaming;

/// <summary>Tells that a file could not be opened, or not be decoded to its end.</summary>
public sealed class VideoFileFailedEventArgs : EventArgs
{
    internal VideoFileFailedEventArgs(string file, Exception error)
    {
        File = file;
        Error = error;
    }

    /// <summary>The file.</summary>
    public string File { get; }

    /// <summary>What went wrong.</summary>
    public Exception Error { get; }
}
