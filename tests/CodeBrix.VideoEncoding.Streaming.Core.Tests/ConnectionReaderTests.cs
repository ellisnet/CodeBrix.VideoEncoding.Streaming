using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core.Servers;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class ConnectionReaderTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ReadHeadAsync_finds_requests_and_data_in_one_byte_pieces()
    {
        //Arrange
        ConnectionReader reader = Reader("\r\nOPTIONS * RTSP/1.0\r\nCSeq: 1\r\n\r\n$abcOPTIONS * RTSP/1.0\nCSeq: 2\n\nrest");

        //Act
        RequestHead first = await reader.ReadHeadAsync(Token);
        int next = await reader.PeekAsync(Token);
        byte[] data = new byte[2];
        bool read = await reader.ReadAsync(data, Token);
        bool skipped = await reader.SkipAsync(2, Token);
        RequestHead second = await reader.ReadHeadAsync(Token);
        RequestHead unfinished = await reader.ReadHeadAsync(Token);

        //Assert
        first["CSeq"].Should().Be("1");
        next.Should().Be('$');
        (read && skipped).Should().BeTrue();
        Encoding.ASCII.GetString(data).Should().Be("$a");
        second["CSeq"].Should().Be("2");
        unfinished.Should().BeNull();
    }

    [Fact]
    public async Task ReadHeadAsync_stops_at_the_size_limit()
    {
        //Arrange
        ConnectionReader reader = Reader("GET / HTTP/1.1\r\nX: " + new string('a', ServerLimits.MaxRequestHead));

        //Act
        Func<Task> read = async () => await reader.ReadHeadAsync(Token);

        //Assert
        (await read.Should().ThrowAsync<RequestFormatException>()).Which.StatusCode.Should().Be(431);
    }

    private static ConnectionReader Reader(string text) => new ConnectionReader(new OneByteStream(Encoding.ASCII.GetBytes(text)));

    /// <summary>Gives one byte per read, the worst a network can do.</summary>
    private sealed class OneByteStream : MemoryStream
    {
        public OneByteStream(byte[] bytes)
            : base(bytes)
        {
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer.Slice(0, 1), cancellationToken);
    }
}
