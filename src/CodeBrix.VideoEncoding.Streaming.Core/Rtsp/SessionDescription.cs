using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;
using CodeBrix.VideoEncoding.Streaming.Core.Rtp;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtsp;

/// <summary>Writes the SDP (RFC 8866) that tells a player what a stream contains.</summary>
internal static class SessionDescription
{
    /// <summary>What precedes the track number in the address of a track.</summary>
    public const string TrackPrefix = "trackID=";

    public static string Build(LiveStreamOptions options, IPAddress serverAddress)
    {
        bool isIPv6 = serverAddress.AddressFamily == AddressFamily.InterNetworkV6;
        string family = isIPv6 ? "IP6" : "IP4";

        // The number after the percent sign of a link-local address means something on this computer only.
        string address = isIPv6 ? new IPAddress(serverAddress.GetAddressBytes()).ToString() : serverAddress.ToString();

        StringBuilder text = new StringBuilder();
        text.Append("v=0\r\n");
        text.Append(CultureInfo.InvariantCulture, $"o=- 1 1 IN {family} {address}\r\n");
        text.Append("s=").Append(OneLine(options.Name)).Append("\r\n");
        text.Append(CultureInfo.InvariantCulture, $"c=IN {family} {(isIPv6 ? "::" : "0.0.0.0")}\r\n");
        text.Append("t=0 0\r\n");
        text.Append("a=control:*\r\n");
        text.Append("a=range:npt=now-\r\n");

        text.Append(CultureInfo.InvariantCulture, $"m=video 0 RTP/AVP {RtpTrack.VideoPayloadType}\r\n");
        text.Append(CultureInfo.InvariantCulture, $"a=rtpmap:{RtpTrack.VideoPayloadType} VP8/{RtpTrack.VideoClockRate}\r\n");
        if (options.FrameRate.IsSpecified)
            text.Append(CultureInfo.InvariantCulture, $"a=framerate:{options.FrameRate.FramesPerSecond:0.###}\r\n");
        text.Append(CultureInfo.InvariantCulture, $"a=control:{TrackPrefix}0\r\n");

        if (options.HasAudio && OpusHeaderInfo.TryRead(options.OpusHeader.Span, out OpusHeaderInfo opus))
        {
            // RFC 7587: always "opus/48000/2"; whether the sound really is stereo is said separately.
            text.Append(CultureInfo.InvariantCulture, $"m=audio 0 RTP/AVP {RtpTrack.AudioPayloadType}\r\n");
            text.Append(CultureInfo.InvariantCulture, $"a=rtpmap:{RtpTrack.AudioPayloadType} opus/{OpusPacketLength.Rate}/2\r\n");
            text.Append(CultureInfo.InvariantCulture, $"a=fmtp:{RtpTrack.AudioPayloadType} sprop-stereo={(opus.Channels == 2 ? 1 : 0)}\r\n");
            text.Append(CultureInfo.InvariantCulture, $"a=control:{TrackPrefix}1\r\n");
        }

        return text.ToString();
    }

    private static string OneLine(string name)
    {
        StringBuilder line = new StringBuilder(name.Length);
        foreach (char c in name) line.Append(char.IsControl(c) ? ' ' : c);
        return line.ToString();
    }
}
