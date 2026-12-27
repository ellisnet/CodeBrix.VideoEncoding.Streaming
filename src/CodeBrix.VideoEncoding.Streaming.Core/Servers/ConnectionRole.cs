namespace CodeBrix.VideoEncoding.Streaming.Core.Servers;

/// <summary>What a connection is to its server.</summary>
internal enum ConnectionRole
{
    /// <summary>Nobody knows yet, or it asks something and goes again. Only a few of these are allowed at a time.</summary>
    Pending = 0,

    /// <summary>It watches.</summary>
    Viewer = 1,

    /// <summary>It sends a stream in.</summary>
    Publisher = 2
}
