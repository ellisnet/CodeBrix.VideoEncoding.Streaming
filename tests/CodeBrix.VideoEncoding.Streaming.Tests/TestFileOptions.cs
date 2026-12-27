using System;
using CodeBrix.VideoProcessing.Core.Media;

namespace CodeBrix.VideoEncoding.Streaming.Tests;

/// <summary>What a file made by <see cref="TestFiles" /> is like.</summary>
internal sealed class TestFileOptions
{
    public int Width { get; set; } = 96;

    public int Height { get; set; } = 64;

    public FrameRate Rate { get; set; } = new FrameRate(30, 1);

    public int Pictures { get; set; } = 30;

    public TimeSpan FlashStart { get; set; } = TimeSpan.FromSeconds(0.4);

    public (int Y, int U, int V) Color { get; set; } = (50, 128, 128);

    public VideoColorMatrix Matrix { get; set; } = VideoColorMatrix.Bt601;

    public bool HasSound { get; set; } = true;

    public int SampleRate { get; set; } = 48000;

    public int Channels { get; set; } = 2;

    public bool HasAlpha { get; set; }

    public int BitDepth { get; set; } = 8;
}
