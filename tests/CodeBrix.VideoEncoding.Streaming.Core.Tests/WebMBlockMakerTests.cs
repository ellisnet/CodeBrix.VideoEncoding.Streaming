using System;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;
using CodeBrix.VideoEncoding.Streaming.Core.WebM;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class WebMBlockMakerTests
{
    private readonly WebMBlockMaker maker = new WebMBlockMaker();

    [Fact]
    public void Make_starts_with_a_key_frame()
    {
        //Act
        WebMBlock before = Make(Video(0));
        WebMBlock key = Make(Video(40, key: true));
        WebMBlock after = Make(Video(80));

        //Assert
        before.Should().BeNull();
        key.StartsCluster.Should().BeTrue();
        key.ClusterMilliseconds.Should().Be(40);
        after.StartsCluster.Should().BeFalse();
        Convert.ToHexString(key.Header.Span).Should().Be("A3878100" + "0080");
        Convert.ToHexString(after.Header.Span).Should().Be("A3878100" + "2800");
    }

    [Fact]
    public void Make_starts_a_cluster_at_least_every_five_seconds()
    {
        //Arrange
        Make(Video(0, key: true));

        //Act
        WebMBlock before = Make(Audio(4999));
        WebMBlock at = Make(Audio(5000));
        WebMBlock key = Make(Video(5020, key: true));

        //Assert
        before.StartsCluster.Should().BeFalse();
        at.StartsCluster.Should().BeTrue();
        key.StartsCluster.Should().BeTrue();
    }

    [Fact]
    public void Make_sets_a_cluster_back_for_sound_that_is_still_to_come()
    {
        //Act
        WebMBlock key = maker.Make(Video(1000, key: true), TestMedia.Ms(700));
        WebMBlock late = maker.Make(Audio(720), TestMedia.Ms(720));
        WebMBlock tooLate = maker.Make(Audio(690), TestMedia.Ms(690));

        //Assert
        key.ClusterMilliseconds.Should().Be(700);
        Convert.ToHexString(key.Header.Span.Slice(3, 2)).Should().Be("012C");
        Convert.ToHexString(late.Header.Span.Slice(3, 2)).Should().Be("0014");
        tooLate.Should().BeNull();
    }

    private static MediaPacket Video(double ms, bool key = false) => MediaPacket.Video(new byte[3], TestMedia.Ms(ms), key, 0);

    private static MediaPacket Audio(double ms) => MediaPacket.Audio(new byte[3], TestMedia.Ms(ms), 0, false);

    private WebMBlock Make(MediaPacket packet) => maker.Make(packet, packet.Time);
}
