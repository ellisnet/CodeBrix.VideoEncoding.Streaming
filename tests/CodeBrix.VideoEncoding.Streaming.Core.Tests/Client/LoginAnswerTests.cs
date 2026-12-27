using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CodeBrix.VideoEncoding.Streaming.Core.Client;
using CodeBrix.VideoEncoding.Streaming.Core.Servers;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests.Client;

public class LoginAnswerTests
{
    private const string Url = "rtsp://relay/webcam";

    [Fact]
    public void HeaderFor_is_empty_until_the_server_asks() =>
        new LoginAnswer("me", "secret").HeaderFor("ANNOUNCE", Url).Should().BeEmpty();

    [Fact]
    public void HeaderFor_answers_basic_in_utf8()
    {
        //Arrange
        LoginAnswer login = new LoginAnswer("jürgen", "geheim");

        //Act
        bool accepted = login.TryAccept(["Basic realm=\"x\""]);

        //Assert
        accepted.Should().BeTrue();
        login.HeaderFor("ANNOUNCE", Url).Should().Be($"Authorization: Basic {Convert.ToBase64String("jürgen:geheim"u8)}\r\n");
    }

    [Fact]
    public void HeaderFor_satisfies_the_check_of_our_own_server()
    {
        //Arrange
        Credentials server = new Credentials("jürgen", "ge\"heim", "Live video");
        LoginAnswer login = new LoginAnswer("jürgen", "ge\"heim");
        LoginAnswer wrong = new LoginAnswer("jürgen", "guess");
        string nonce = Credentials.NewNonce();

        //Act
        login.TryAccept(["Basic realm=\"x\"", server.DigestChallenge(nonce)]);
        wrong.TryAccept([server.DigestChallenge(nonce)]);

        //Assert
        server.IsDigestValid(ValueOf(login.HeaderFor("SETUP", Url)), "SETUP", nonce).Should().BeTrue();
        server.IsDigestValid(ValueOf(wrong.HeaderFor("SETUP", Url)), "SETUP", nonce).Should().BeFalse();
    }

    [Fact]
    public void HeaderFor_prefers_sha256_and_counts_requests()
    {
        //Arrange
        LoginAnswer login = new LoginAnswer("me", "secret");
        login.TryAccept(
        [
            "Digest realm=\"r\", nonce=\"n\", algorithm=MD5",
            "Digest realm=\"r\", nonce=\"n\", qop=\"auth,auth-int\", algorithm=SHA-256, opaque=\"o\""
        ]);

        //Act
        login.HeaderFor("ANNOUNCE", Url);
        string header = login.HeaderFor("RECORD", Url);

        //Assert
        string own = Regex.Match(header, "cnonce=\"([0-9a-f]+)\"").Groups[1].Value;
        string expected = Hash($"{Hash("me:r:secret")}:n:00000002:{own}:auth:{Hash($"RECORD:{Url}")}");
        header.Should().Contain("nc=00000002").And.Contain($"response=\"{expected}\"").And.Contain("algorithm=SHA-256").And.Contain("opaque=\"o\"");
    }

    [Theory]
    [InlineData("Bearer")]
    [InlineData("Digest realm=\"r\", nonce=\"n\", algorithm=SHA-512-256")]
    [InlineData("Digest realm=\"r\", nonce=\"n\", qop=\"auth-int\"")]
    public void TryAccept_knows_what_it_cannot_answer(string challenge) =>
        new LoginAnswer("me", "secret").TryAccept([challenge]).Should().BeFalse();

    private static string ValueOf(string header) => header.Substring("Authorization: ".Length).TrimEnd();

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
