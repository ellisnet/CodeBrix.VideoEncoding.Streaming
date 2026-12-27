using System;
using CodeBrix.VideoEncoding.Streaming.Core.Rtp;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class Vp8AssemblerTests
{
    private readonly Vp8Assembler assembler = new Vp8Assembler();

    [Theory]
    [InlineData("10", "00")]
    [InlineData("9080812A", "80808100")]
    [InlineData("9080" + "2A", "80802A")]
    [InlineData("90F0812A0540", "80F0812A0540")]
    [InlineData("9020" + "40", "802040")]
    public void every_form_of_the_descriptor_is_understood(string firstDescriptor, string nextDescriptor)
    {
        //Act
        bool early = Add(firstDescriptor + "0102", 9, false, out _);
        bool done = Add(nextDescriptor + "0304", 9, true, out byte[] picture);

        //Assert
        early.Should().BeFalse();
        done.Should().BeTrue();
        picture.Should().Equal(1, 2, 3, 4);
        assembler.HasLoss.Should().BeFalse();
    }

    [Fact]
    public void a_picture_with_a_missing_part_is_thrown_away()
    {
        //Act
        Add("1001", 9, false, out _);
        assembler.NoteLoss();
        bool damaged = Add("0003", 9, true, out _);
        bool next = Add("1004", 10, true, out byte[] picture);

        //Assert
        damaged.Should().BeFalse();
        next.Should().BeTrue();
        picture.Should().Equal(4);
        assembler.HasLoss.Should().BeTrue();
    }

    [Fact]
    public void a_picture_without_its_end_or_its_start_is_a_loss()
    {
        //Act
        Add("1001", 9, false, out _);
        bool second = Add("1002", 10, true, out _);
        bool lossAfterMissingEnd = assembler.HasLoss;
        assembler.ClearLoss();
        bool withoutStart = Add("0003", 11, true, out _);

        //Assert
        second.Should().BeTrue();
        lossAfterMissingEnd.Should().BeTrue();
        withoutStart.Should().BeFalse();
        assembler.HasLoss.Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("10")]
    [InlineData("90")]
    [InlineData("9080")]
    [InlineData("908081")]
    [InlineData("9040")]
    public void a_payload_that_is_too_short_is_ignored(string payload)
        => Add(payload, 9, true, out _).Should().BeFalse();

    [Fact]
    public void TryReadKeyFrame_reads_the_size_without_the_scaling_bits()
    {
        //Arrange
        byte[] picture = Convert.FromHexString("0000009D012A80428041");

        //Act
        bool isKeyFrame = Vp8Assembler.TryReadKeyFrame(picture, out int width, out int height);
        picture[0] = 1;
        bool isStillKeyFrame = Vp8Assembler.TryReadKeyFrame(picture, out _, out _);

        //Assert
        isKeyFrame.Should().BeTrue();
        (width, height).Should().Be((640, 384));
        isStillKeyFrame.Should().BeFalse();
    }

    private bool Add(string hex, uint time, bool marker, out byte[] picture)
    {
        bool isDone = assembler.TryAdd(Convert.FromHexString(hex), time, marker, out ReadOnlySpan<byte> found);
        picture = found.ToArray();
        return isDone;
    }
}
