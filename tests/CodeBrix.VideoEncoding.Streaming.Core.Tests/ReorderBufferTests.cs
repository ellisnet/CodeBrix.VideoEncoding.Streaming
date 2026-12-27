using System;
using System.Collections.Generic;
using System.Linq;
using CodeBrix.VideoEncoding.Streaming.Core.Rtp;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class ReorderBufferTests
{
    private readonly ReorderBuffer buffer = new ReorderBuffer();
    private readonly List<int> used = new List<int>();

    [Theory]
    [InlineData(100)]
    [InlineData(65534)]
    public void packets_that_overtook_each_other_come_out_in_order(int first)
    {
        //Act
        foreach (int i in new[] { 0, 2, 1, 1, 5, 4, 3, 0, 6 }) Take(first + i, 0);

        //Assert
        used.Should().Equal(Enumerable.Range(0, 7).Select(i => (first + i) & 0xFFFF));
    }

    [Fact]
    public void a_missing_packet_is_given_up_after_a_while()
    {
        //Act
        Take(1, 0);
        Take(3, 10);
        Take(4, 50);
        int before = used.Count;
        Take(5, 10 + (int)ReorderBuffer.MaxWait);
        Take(2, 200);
        Take(6, 200);

        //Assert
        before.Should().Be(1);
        used.Should().Equal(1, 3, 4, 5, 6);
    }

    [Fact]
    public void a_missing_packet_is_given_up_when_many_wait()
    {
        //Act
        Take(1, 0);
        for (int i = 0; i < ReorderBuffer.MaxWaiting; i++) Take(3 + i, 0);

        //Assert
        used.Should().Equal(Enumerable.Range(3, ReorderBuffer.MaxWaiting).Prepend(1));
    }

    [Fact]
    public void a_far_jump_is_a_new_start()
    {
        //Act
        Take(1, 0);
        Take(3, 0);
        Take(40000, 0);
        Take(40001, 0);

        //Assert
        used.Should().Equal(1, 40000, 40001);
    }

    private void Take(int sequence, long now)
    {
        byte[] packet = BitConverter.GetBytes((ushort)sequence);
        if (buffer.Accept((ushort)sequence, packet, now)) used.Add((ushort)sequence);
        while (buffer.TryTake(now, out byte[] waiting)) used.Add(BitConverter.ToUInt16(waiting));
    }
}
