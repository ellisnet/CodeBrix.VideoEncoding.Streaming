namespace CodeBrix.VideoEncoding.Streaming.Core.Servers;

/// <summary>A stream under a path of one server.</summary>
internal sealed class StreamRegistration
{
    private volatile bool removed;

    public StreamRegistration(string path, LiveStream stream)
    {
        Path = path;
        Stream = stream;
    }

    public string Path { get; }

    public LiveStream Stream { get; }

    /// <summary>True once the server has stopped offering it. Set before its viewers are ended.</summary>
    public bool IsRemoved
    {
        get => removed;
        set => removed = value;
    }
}
