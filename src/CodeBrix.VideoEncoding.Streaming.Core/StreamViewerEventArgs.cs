using System;

namespace CodeBrix.VideoEncoding.Streaming.Core;

/// <summary>Names the viewer that has joined or left a <see cref="LiveStream" />.</summary>
public sealed class StreamViewerEventArgs : EventArgs
{
    internal StreamViewerEventArgs(StreamViewer viewer)
    {
        Viewer = viewer;
    }

    /// <summary>The viewer the event is about.</summary>
    public StreamViewer Viewer { get; }
}
