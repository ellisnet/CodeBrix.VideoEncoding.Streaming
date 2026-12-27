using CodeBrix.VideoEncoding.Streaming.Core.Rtp;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class RtpTrackTests
{
    [Fact]
    public void NoteLoss_reports_new_losses_only()
    {
        //Arrange
        RtpTrack track = new RtpTrack(true, 1);

        //Act
        bool[] answers = { track.NoteLoss(-1), track.NoteLoss(0), track.NoteLoss(3), track.NoteLoss(3), track.NoteLoss(4) };

        //Assert - duplicates can make the count negative; getting back to zero is a loss again
        answers.Should().Equal(false, true, true, false, true);
    }
}
