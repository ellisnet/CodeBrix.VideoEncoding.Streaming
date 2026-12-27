using System;
using System.Text;
using CodeBrix.VideoEncoding.Streaming.Core.Servers;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class CredentialsTests
{
    private readonly Credentials credentials = new Credentials("Aladdin", "open sesame", "cave");

    [Theory]
    [InlineData("Basic QWxhZGRpbjpvcGVuIHNlc2FtZQ==", true)]
    [InlineData("basic  QWxhZGRpbjpvcGVuIHNlc2FtZQ== ", true)]
    [InlineData("Basic QWxhZGRpbjpvcGVuIHNlc2FtZT8=", false)]
    [InlineData("Basic QWxhZGRpbg==", false)]
    [InlineData("Basic !!!", false)]
    [InlineData("Bearer QWxhZGRpbjpvcGVuIHNlc2FtZQ==", false)]
    [InlineData("", false)]
    public void IsBasicValid_accepts_only_the_right_pair(string authorization, bool isValid)
        => credentials.IsBasicValid(authorization).Should().Be(isValid);

    [Fact]
    public void IsBasicValid_reads_utf8_and_colons_in_the_password()
    {
        //Arrange
        Credentials umlauts = new Credentials("Jürgen", "a:b", "x");
        string authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("Jürgen:a:b"));

        //Act
        bool isValid = umlauts.IsBasicValid(authorization);

        //Assert
        isValid.Should().BeTrue();
    }

    [Fact]
    public void IsDigestValid_follows_the_published_calculation()
    {
        //Arrange - worked out by hand with md5sum:
        //  HA1 = md5("Aladdin:cave:open sesame"), HA2 = md5("DESCRIBE:rtsp://h/webcam"), md5(HA1:abc:HA2)
        string response = "19194a97c38b30c8a78f33a71daef22d";
        string answer = "Digest username=\"Aladdin\", realm=\"cave\", nonce=\"abc\", uri=\"rtsp://h/webcam\", response=\"" + response + "\"";

        //Assert
        credentials.IsDigestValid(answer, "DESCRIBE", "abc").Should().BeTrue();
        credentials.IsDigestValid(answer.ToUpperInvariant().Replace("ALADDIN", "Aladdin"), "DESCRIBE", "abc").Should().BeFalse();
        credentials.IsDigestValid(answer, "PLAY", "abc").Should().BeFalse();
        credentials.IsDigestValid(answer, "DESCRIBE", "other").Should().BeFalse();
        credentials.IsDigestValid(answer.Replace("Aladdin", "Aladdim"), "DESCRIBE", "abc").Should().BeFalse();
        credentials.IsDigestValid(answer.Replace("abc", "abd"), "DESCRIBE", "abc").Should().BeFalse();
    }

    [Theory]
    [InlineData("Digest")]
    [InlineData("Digest ")]
    [InlineData("Digest username=\"Aladdin")]
    [InlineData("Digest username=\"Aladdin\\")]
    [InlineData("Digest ,,,===")]
    [InlineData("Basic QWxhZGRpbjpvcGVuIHNlc2FtZQ==")]
    public void IsDigestValid_refuses_malformed_answers(string authorization)
        => credentials.IsDigestValid(authorization, "DESCRIBE", "abc").Should().BeFalse();
}
