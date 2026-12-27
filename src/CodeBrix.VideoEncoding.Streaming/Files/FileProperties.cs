using CodeBrix.VideoProcessing.Core.Media;

namespace CodeBrix.VideoEncoding.Streaming.Files;

/// <summary>What the stream takes from its first file, unless the application says otherwise.</summary>
internal readonly record struct FileProperties(int Width, int Height, FrameRate FrameRate, bool HasSound);
