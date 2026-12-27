using System;
using CodeBrix.VideoEncoding.Streaming.Files;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Tests;

public class MediaQueueTests
{
    private const int Rate = 48000;

    [Fact]
    public void Take_waits_for_sound_that_is_still_missing()
    {
        //Arrange
        MediaQueue queue = new MediaQueue(16, 16, Rate);
        queue.AddSound(new float[100 * 2]);
        QueuedPicture current = null;

        //Act
        QueueResult result = queue.Take(new float[1600 * 2], ref current);

        //Assert
        result.Should().Be(QueueResult.NotReady);
        queue.Position.Should().Be(0);
    }

    [Fact]
    public void Take_does_not_wait_for_pictures_when_there_is_no_sound()
    {
        //Arrange
        MediaQueue queue = new MediaQueue(16, 16, Rate);
        queue.AddSilenceUntil(100, true);
        QueuedPicture current = null;

        //Act
        QueueResult result = queue.Take(new float[1600 * 2], ref current);

        //Assert
        result.Should().Be(QueueResult.Taken);
        queue.Position.Should().Be(1600);
        queue.SoundEnd.Should().Be(1600);
    }

    [Fact]
    public void Take_gives_the_newest_picture_that_is_due_and_then_the_end()
    {
        //Arrange
        MediaQueue queue = new MediaQueue(16, 16, Rate);
        QueuedPicture[] pictures = { new QueuedPicture(null, 0), new QueuedPicture(null, 1000), new QueuedPicture(null, 1601), new QueuedPicture(null, 3000) };
        foreach (QueuedPicture picture in pictures) queue.AddPicture(picture, picture.Start + 1);
        float[] sound = new float[3300 * 2];
        sound.AsSpan().Fill(1);
        queue.AddSound(sound);
        queue.Finish();
        QueuedPicture current = null;
        float[] taken = new float[1600 * 2];

        //Act
        queue.Take(taken, ref current);
        QueuedPicture first = current;
        queue.Take(taken, ref current);
        QueuedPicture second = current;
        QueueResult last = queue.Take(taken, ref current);
        QueuedPicture third = current;
        QueueResult end = queue.Take(new float[1600 * 2], ref current);

        //Assert - the last piece is shorter and filled up with silence
        first.Should().BeSameAs(pictures[0]);
        second.Should().BeSameAs(pictures[2]);
        third.Should().BeSameAs(pictures[3]);
        last.Should().Be(QueueResult.Taken);
        taken[199].Should().Be(1);
        taken[200].Should().Be(0);
        end.Should().Be(QueueResult.End);
    }

    [Fact]
    public void WaitForNeed_puts_sound_first_when_it_runs_short()
    {
        //Arrange
        MediaQueue queue = new MediaQueue(16, 16, Rate);

        //Act
        MediaQueue.Need atTheStart = queue.WaitForNeed(true, true, true);
        MediaQueue.Need withoutSound = queue.WaitForNeed(true, true, false);
        queue.AddSound(new float[Rate * 2]);
        MediaQueue.Need withSound = queue.WaitForNeed(true, true, false);
        queue.Stop();
        MediaQueue.Need stopped = queue.WaitForNeed(true, true, false);

        //Assert
        atTheStart.Should().Be(MediaQueue.Need.Picture);
        withoutSound.Should().Be(MediaQueue.Need.Sound);
        withSound.Should().Be(MediaQueue.Need.Picture);
        stopped.Should().Be(MediaQueue.Need.Nothing);
    }
}
