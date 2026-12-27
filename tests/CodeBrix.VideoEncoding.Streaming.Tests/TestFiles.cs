using System;
using CodeBrix.VideoPlayback.Authoring;
using CodeBrix.VideoPlayback.Authoring.Live;
using CodeBrix.VideoProcessing.Core.Frames;
using CodeBrix.VideoProcessing.Core.Media;

namespace CodeBrix.VideoEncoding.Streaming.Tests;

/// <summary>
/// Makes small video files whose content tells the time: during one "flash" the picture is white and a tone is heard,
/// the rest is dark grey and silent.
/// </summary>
internal static class TestFiles
{
    public static readonly TimeSpan FlashLength = TimeSpan.FromSeconds(0.2);

    public static string Create(string path, VideoAuthoringFlavour flavour, Action<TestFileOptions> configure = null)
    {
        TestFileOptions options = new TestFileOptions();
        configure?.Invoke(options);

        LiveAuthoringRequest request = new LiveAuthoringRequest
        {
            Flavour = flavour,
            OutputPath = path,
            Width = options.Width,
            Height = options.Height,
            FrameRate = options.Rate,
            ColorMatrix = options.Matrix,
            ColorRange = VideoColorRange.Limited,
            ValidateProfile = false,
        };
        request.Video.CpuUsed = 9;
        request.Video.ConstantRateFactor = 30;
        request.Video.KeyframeIntervalFrames = 15;
        request.Audio.Include = options.HasSound;
        request.Audio.SampleRateHz = options.SampleRate;
        request.Audio.Channels = options.Channels;
        if (options.BitDepth > 8) request.Video.BitDepth = options.BitDepth;

        using LiveAuthoringWriter writer = new LiveAuthoringWriter(request);
        long samplesWritten = 0;
        for (int i = 0; i < options.Pictures; i++)
        {
            TimeSpan time = options.Rate.TimestampOf(i);
            writer.WriteFrame(Picture(options, i, IsFlash(time, options)));
            if (!options.HasSound) continue;

            long end = (long)Math.Round(options.Rate.TimestampOf(i + 1).TotalSeconds * options.SampleRate);
            float[] sound = new float[(end - samplesWritten) * options.Channels];
            for (int s = 0; s < sound.Length; s++)
            {
                long sample = samplesWritten + (s / options.Channels);
                if (IsFlash(TimeSpan.FromSeconds((double)sample / options.SampleRate), options))
                    sound[s] = (float)(0.5 * Math.Sin(2 * Math.PI * 1000 * sample / options.SampleRate));
            }

            writer.WriteAudio(sound);
            samplesWritten = end;
        }

        writer.Finish();
        return path;
    }

    private static bool IsFlash(TimeSpan time, TestFileOptions options) => time >= options.FlashStart && time < options.FlashStart + FlashLength;

    private static VideoFrameData Picture(TestFileOptions options, long index, bool isFlash)
    {
        int scale = options.BitDepth > 8 ? 4 : 1;
        int bytes = options.BitDepth > 8 ? 2 : 1;
        int chromaWidth = (options.Width + 1) / 2;
        int chromaHeight = (options.Height + 1) / 2;
        (int y, int u, int v) = isFlash ? (235, 128, 128) : options.Color;
        VideoPlane alpha = default;
        if (options.HasAlpha)
        {
            // The left half can be seen, the right half is transparent.
            byte[] plane = Plane(options.Width, options.Height, 0, bytes);
            for (int row = 0; row < options.Height; row++) plane.AsSpan(row * options.Width * bytes, options.Width / 2 * bytes).Fill(255);
            if (bytes == 2)
            {
                for (int i = 1; i < plane.Length; i += 2) plane[i] &= 3;
            }

            alpha = VideoPlane.FromArray(plane, options.Width * bytes, options.Height);
        }

        return VideoFrameData.CreateI420(
            options.Width,
            options.Height,
            VideoPlane.FromArray(Plane(options.Width, options.Height, y * scale, bytes), options.Width * bytes, options.Height),
            VideoPlane.FromArray(Plane(chromaWidth, chromaHeight, u * scale, bytes), chromaWidth * bytes, chromaHeight),
            VideoPlane.FromArray(Plane(chromaWidth, chromaHeight, v * scale, bytes), chromaWidth * bytes, chromaHeight),
            options.Rate.TimestampOf(index),
            index,
            alpha,
            options.BitDepth);
    }

    private static byte[] Plane(int width, int height, int value, int bytes)
    {
        byte[] plane = new byte[width * height * bytes];
        for (int i = 0; i < width * height; i++)
        {
            plane[i * bytes] = (byte)value;
            if (bytes == 2) plane[(i * bytes) + 1] = (byte)(value >> 8);
        }

        return plane;
    }
}
