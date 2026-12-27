using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CodeBrix.Audio.Opus;
using CodeBrix.VideoEncoding.Vpx;
using CodeBrix.VideoProcessing.Core.Encoding;
using CodeBrix.VideoProcessing.Core.Frames;
using CodeBrix.VideoProcessing.Core.Media;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

/// <summary>The whole way with real codecs: encode, serve, receive, decode, compare.</summary>
public class EndToEndDecode
{
    private const int Width = 160;
    private const int Height = 96;
    private const int Pictures = 60;

    [Fact]
    public async Task vp8_and_opus_reach_a_late_viewer_over_http_and_rtsp()
    {
        //Arrange
        using OpusPacketEncoder sound = new OpusPacketEncoder(1, 48000);
        await using Broadcast broadcast = new Broadcast(VideoCodecIds.Vp8, sound);
        await using RtspLiveServer rtsp = new RtspLiveServer(new LiveServerOptions { Port = 0 });
        rtsp.AddStream("/live", broadcast.Stream);
        rtsp.Start();
        using Vp8Encoder encoder = new Vp8Encoder(Request(), new Vp8EncoderOptions { Deadline = VpxDeadline.Realtime });

        //Act - nobody watches the first 20 pictures, so they contain a single key frame that is gone
        broadcast.Encode(encoder, 0, 20);
        using RawClient web = await broadcast.WatchAsync();
        using RtspTestClient player = await RtspTestClient.ConnectAsync(rtsp, "/live");
        await player.PlayTcpAsync();
        await Wait.Until(() => broadcast.Stream.ViewerCount == 2, "both viewers");
        broadcast.Encode(encoder, 20, Pictures);
        broadcast.Stream.Complete();
        WebMDocument document = WebMDocument.Read(await web.ReadToEndAsync());
        await player.ReceiveTcpAsync(() => player.Video.HasGoodbye && player.Audio.HasGoodbye);

        //Assert
        CheckPictures(VpxCodec.Vp8, document.Video.Select(block => block.Data), firstPicture: 20);
        CheckPictures(VpxCodec.Vp8, player.Video.Units.Select(unit => unit.Data), firstPicture: 20);
        document.Audio.Select(block => Convert.ToHexString(block.Data)).Should().Equal(
            broadcast.SoundPackets.Where(packet => packet.Time >= Time(20)).Select(packet => Convert.ToHexString(packet.Data.Span)));
        document.Audio.First().Milliseconds.Should().BeInRange(0, 20);
    }

    [Fact]
    public async Task vp9_without_sound_reaches_a_viewer_over_http()
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast(VideoCodecIds.Vp9, null);
        using Vp9Encoder encoder = new Vp9Encoder(Request(), new Vp9EncoderOptions { Deadline = VpxDeadline.Realtime });

        //Act
        using RawClient web = await broadcast.WatchAsync();
        await Wait.Until(() => broadcast.Stream.HasViewers, "the viewer");
        broadcast.Encode(encoder, 0, Pictures);
        broadcast.Stream.Complete();
        WebMDocument document = WebMDocument.Read(await web.ReadToEndAsync());

        //Assert
        CheckPictures(VpxCodec.Vp9, document.Video.Select(block => block.Data), firstPicture: 0);
    }

    private static TimeSpan Time(int picture) => TimeSpan.FromSeconds(picture / 25.0);

    private static VideoEncoderRequest Request() => new VideoEncoderRequest { Width = Width, Height = Height, FrameRate = new FrameRate(25, 1) };

    /// <summary>A grey ramp whose brightness tells which picture it is.</summary>
    private static VideoFrameData Picture(int index)
    {
        byte[] luma = new byte[Width * Height];
        for (int i = 0; i < luma.Length; i++) luma[i] = (byte)(40 + (index * 2) + (i % Width / 8));
        byte[] grey = new byte[Width * Height / 4];
        Array.Fill(grey, (byte)128);
        return VideoFrameData.CreateI420(
            Width,
            Height,
            VideoPlane.FromArray(luma, Width, Height),
            VideoPlane.FromArray(grey, Width / 2, Height / 2),
            VideoPlane.FromArray(grey, Width / 2, Height / 2),
            TimeSpan.Zero,
            index);
    }

    private static void CheckPictures(VpxCodec codec, IEnumerable<byte[]> packets, int firstPicture)
    {
        using VpxDecoder decoder = new VpxDecoder(codec);
        int index = firstPicture;
        foreach (byte[] packet in packets)
        {
            decoder.Decode(packet, TimeSpan.Zero, out VideoFrameData frame).Should().BeTrue();
            double difference = Average(frame) - Average(Picture(index));
            Math.Abs(difference).Should().BeLessThan(1.0, $"picture {index} should look like the original");
            index++;
        }

        index.Should().Be(Pictures);
    }

    private static double Average(VideoFrameData frame) => frame.Y.ToArray().Average(value => (double)value);

    /// <summary>A stream on an HTTP server, fed as fast as the encoders go.</summary>
    private sealed class Broadcast : IAsyncDisposable
    {
        private readonly HttpLiveServer server = new HttpLiveServer(new LiveServerOptions { Port = 0 });
        private readonly OpusPacketEncoder sound;
        private readonly SampleClock clock = new SampleClock(48000);

        public Broadcast(string codec, OpusPacketEncoder sound)
        {
            this.sound = sound;
            Stream = new LiveStream(new LiveStreamOptions
            {
                VideoCodecId = codec,
                Width = Width,
                Height = Height,
                OpusHeader = sound == null ? default : sound.IdentificationHeader
            });
            server.AddStream("/live", Stream);
            server.Start();
        }

        public LiveStream Stream { get; }

        public List<(TimeSpan Time, ReadOnlyMemory<byte> Data)> SoundPackets { get; } = new List<(TimeSpan Time, ReadOnlyMemory<byte> Data)>();

        public async Task<RawClient> WatchAsync()
        {
            RawClient client = await RawClient.ConnectAsync(server.LocalEndPoint);
            await client.SendAsync("GET /live HTTP/1.1\r\n\r\n");
            await client.ReadHeadAsync();
            return client;
        }

        public void Encode(IVideoEncoder encoder, int first, int end)
        {
            float[] samples = new float[48000 / 25];
            for (int i = first; i < end; i++)
            {
                encoder.Encode(Picture(i), Stream.TakeKeyFrameRequest());
                while (encoder.TryReadPacket(out EncodedVideoPacket packet)) Stream.WriteVideo(packet, Time(i));
                if (sound == null) continue;

                for (int n = 0; n < samples.Length; n++) samples[n] = 0.4f * MathF.Sin(n * MathF.Tau * 1000 / 48000);
                clock.AddCaptured(Time(i), samples.Length);
                sound.Encode(samples);
                while (sound.TryReadPacket(out OpusPacket packet))
                {
                    TimeSpan time = clock.GetCaptureTime(packet.FirstSample, 48000);
                    SoundPackets.Add((time, packet.Data));
                    Stream.WriteAudio(packet.Data, time);
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            Stream.Dispose();
            await server.DisposeAsync();
        }
    }
}
