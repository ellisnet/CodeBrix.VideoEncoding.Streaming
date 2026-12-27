using System;
using System.Linq;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;
using CodeBrix.VideoEncoding.Streaming.Core.Rtp;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class RtpSenderTests
{
    private static readonly DateTime Started = new DateTime(2030, 5, 6, 7, 8, 9, DateTimeKind.Utc);

    private readonly Loopback loopback = new Loopback();

    [Fact]
    public async Task pictures_arrive_as_they_were_sent_across_every_wrap_around()
    {
        //Arrange - sequence, time and picture number are all about to start again at zero
        RtpTrack track = new RtpTrack(true, 0xAABBCCDD, 65530, uint.MaxValue - 5000);
        RtpSender sender = Sender(track, null, maxPacketSize: 300);
        int[] lengths = { 5000, 1, 284, 285, 40_000, 77, 568, 569 };

        //Act
        for (int i = 0; i < lengths.Length; i++) await sender.SendAsync(Video(i * 40, 0x7FFC + i, lengths[i]));

        //Assert
        RtpReceiver video = loopback.Video;
        video.StartedWithReport.Should().BeTrue();
        video.Ssrc.Should().Be(0xAABBCCDD);
        video.LargestPacket.Should().BeLessThanOrEqualTo(300);
        video.Units.Should().HaveCount(lengths.Length);
        for (int i = 0; i < lengths.Length; i++)
        {
            video.Units[i].Data.Should().Equal(Video(0, 0x7FFC + i, lengths[i]).Data.ToArray());
            video.Units[i].PictureNumber.Should().Be((0x7FFC + i) & 0x7FFF);
            video.Units[i].Timestamp.Should().Be(unchecked(uint.MaxValue - 5000 + (uint)(i * 3600)));
        }
    }

    [Fact]
    public async Task reports_put_sound_and_picture_on_one_clock()
    {
        //Arrange - the sound's own clock runs 10 ms ahead of its sample count
        RtpTrack video = new RtpTrack(true, 1, 0, 1000);
        RtpTrack audio = new RtpTrack(false, 2, 0, 2000);
        RtpSender sender = Sender(video, audio, preSkip: 480);

        //Act
        await sender.SendAsync(Video(100, 1, 100));
        await sender.SendAsync(MediaPacket.Audio(TestMedia.Audio(0), TestMedia.Ms(110), 100 * 48, followsGap: false));
        await sender.SendAsync(MediaPacket.Audio(TestMedia.Audio(1), TestMedia.Ms(130), 120 * 48, followsGap: true));
        await sender.SendGoodbyeAsync();

        //Assert - the sound's warm-up of 10 ms is taken off
        RtpReceiver.Report picture = loopback.Video.Reports[0];
        RtpReceiver.Report sound = loopback.Audio.Reports[0];
        (picture.Time - Started).TotalMilliseconds.Should().BeApproximately(100, 0.01);
        picture.Timestamp.Should().Be(1000 + 9000);
        (sound.Time - Started).TotalMilliseconds.Should().BeApproximately(100, 0.01);
        sound.Timestamp.Should().Be(2000 + 4800);
        sound.Packets.Should().Be(0);
        sound.Name.Should().Be(picture.Name).And.Be("somebody");
        loopback.Audio.Units.Select(unit => unit.Timestamp).Should().Equal(6800, 7760);
        loopback.Audio.Units.Select(unit => unit.Marker).Should().Equal(false, true);
        loopback.Audio.Units[1].Data.Should().Equal(TestMedia.Audio(1));
        loopback.Video.Reports.Should().HaveCount(2);
        loopback.Audio.Reports.Last().IsGoodbye.Should().BeTrue();
        loopback.Audio.Reports.Last().Packets.Should().Be(2);
        loopback.Audio.Reports.Last().Bytes.Should().Be((uint)loopback.Audio.PayloadBytes);
        loopback.Video.Reports.Last().Bytes.Should().Be((uint)loopback.Video.PayloadBytes);
    }

    [Fact]
    public async Task a_track_that_was_not_asked_for_is_left_out()
    {
        //Arrange
        RtpSender sender = Sender(null, new RtpTrack(false, 2));

        //Act
        await sender.SendAsync(Video(0, 0, 100));
        await sender.SendAsync(MediaPacket.Audio(TestMedia.Audio(0), TimeSpan.Zero, 0, false));
        await sender.SendGoodbyeAsync();

        //Assert
        loopback.Video.PacketCount.Should().Be(0);
        loopback.Video.Reports.Should().BeEmpty();
        loopback.Audio.Units.Should().HaveCount(1);
    }

    private static MediaPacket Video(double ms, int number, int length) =>
        MediaPacket.Video(TestMedia.Video(number, true, length).Data, TestMedia.Ms(ms), true, number);

    private RtpSender Sender(RtpTrack video, RtpTrack audio, int maxPacketSize = 1200, int preSkip = 0) =>
        new RtpSender(video, audio, loopback, () => Started, preSkip, maxPacketSize, TimeSpan.FromHours(1), "somebody");

    private sealed class Loopback : IRtpTransport
    {
        public RtpReceiver Video { get; } = new RtpReceiver();

        public RtpReceiver Audio { get; } = new RtpReceiver();

        public ValueTask SendAsync(RtpTrack track, bool isControl, ReadOnlyMemory<byte> packet)
        {
            RtpReceiver receiver = track.IsVideo ? Video : Audio;
            if (isControl) receiver.AddControl(packet.Span);
            else receiver.AddMedia(packet.Span);
            return ValueTask.CompletedTask;
        }

        public ValueTask FlushAsync() => ValueTask.CompletedTask;
    }
}
