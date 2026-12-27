using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class ViewerQueueTests
{
    private readonly StreamViewer viewer = new StreamViewer(ViewerTransport.ApplicationStream, null, null);
    private readonly ViewerQueue<MediaPacket> queue;

    public ViewerQueueTests()
    {
        queue = new ViewerQueue<MediaPacket>(viewer, TestMedia.Ms(1000));
    }

    [Fact]
    public void Enqueue_starts_at_a_key_frame_without_older_sound()
    {
        //Act
        bool waiting = queue.Enqueue(Video(0));
        queue.Enqueue(Audio(10));
        bool stillWaiting = queue.Enqueue(Video(33, key: true));
        queue.Enqueue(Audio(20));
        queue.Enqueue(Audio(40));

        //Assert
        waiting.Should().BeTrue();
        stillWaiting.Should().BeFalse();
        Content().Should().Equal(33, 40);
    }

    [Fact]
    public void Enqueue_empties_a_queue_that_is_too_far_behind_and_waits_for_a_key_frame()
    {
        //Arrange
        queue.Enqueue(Video(0, key: true));
        queue.Enqueue(Video(1000));

        //Act
        bool waiting = queue.Enqueue(Video(1001));
        List<double> left = Content();
        queue.Enqueue(Video(1100));
        queue.Enqueue(Video(1200, key: true));

        //Assert
        waiting.Should().BeTrue();
        left.Should().BeEmpty();
        Content().Should().Equal(1200);
        viewer.SkipCount.Should().Be(1);
    }

    [Fact]
    public void Enqueue_goes_straight_on_when_the_packet_that_is_too_much_is_a_key_frame()
    {
        //Arrange
        queue.Enqueue(Video(0, key: true));

        //Act
        bool waiting = queue.Enqueue(Video(2000, key: true));

        //Assert
        waiting.Should().BeFalse();
        Content().Should().Equal(2000);
    }

    [Fact]
    public async Task WaitAsync_ends_when_the_queue_is_complete_and_empty()
    {
        //Arrange
        queue.Enqueue(Video(0, key: true));
        queue.Complete(discard: false);
        queue.Enqueue(Video(33));

        //Act
        bool first = await queue.WaitAsync(TestContext.Current.CancellationToken);
        List<double> content = Content();
        bool second = await queue.WaitAsync(TestContext.Current.CancellationToken);

        //Assert
        first.Should().BeTrue();
        content.Should().Equal(0);
        second.Should().BeFalse();
    }

    private static MediaPacket Video(double ms, bool key = false) => MediaPacket.Video(new byte[1], TestMedia.Ms(ms), key, 0);

    private static MediaPacket Audio(double ms) => MediaPacket.Audio(new byte[1], TestMedia.Ms(ms), 0, false);

    private List<double> Content()
    {
        List<double> times = new List<double>();
        while (queue.TryDequeue(out MediaPacket packet)) times.Add(packet.Time.TotalMilliseconds);
        return times;
    }
}
