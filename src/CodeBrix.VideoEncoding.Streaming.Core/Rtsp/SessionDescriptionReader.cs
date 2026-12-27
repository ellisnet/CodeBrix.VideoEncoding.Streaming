using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using CodeBrix.VideoEncoding.Streaming.Core.Rtp;
using CodeBrix.VideoProcessing.Core.Media;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtsp;

/// <summary>
/// Reads the SDP (RFC 8866) in which somebody else describes a stream, and picks the first VP8 video and the first Opus
/// sound out of it.
/// </summary>
internal sealed class SessionDescriptionReader
{
    private const int OpusRate = 48000;

    private readonly List<string> otherFormats = new List<string>();

    private SessionDescriptionReader()
    {
    }

    /// <summary>The video track, or null.</summary>
    public MediaTrackInfo Video { get; private set; }

    /// <summary>The sound track, or null.</summary>
    public MediaTrackInfo Audio { get; private set; }

    /// <summary>The address of the whole session, "*" or empty when it is the one that was asked for.</summary>
    public string Control { get; private set; } = string.Empty;

    public LiveMediaDescription Description { get; private set; }

    /// <summary>The formats that are in the stream but cannot be received, for a message.</summary>
    public string OtherFormats => otherFormats.Count == 0 ? "nothing" : string.Join(", ", otherFormats);

    public static SessionDescriptionReader Read(ReadOnlySpan<byte> bytes)
    {
        SessionDescriptionReader reader = new SessionDescriptionReader();
        string name = string.Empty;
        FrameRate frameRate = default;
        int channels = 0;
        Media current = null;
        List<Media> all = new List<Media>();
        foreach (string raw in Encoding.UTF8.GetString(bytes).Split('\n'))
        {
            string line = raw.TrimEnd('\r', ' ');
            if (line.Length < 2 || line[1] != '=') continue;
            string value = line.Substring(2);
            switch (line[0])
            {
                case 's' when current == null:
                    name = value.Trim();
                    break;
                case 'm':
                    current = new Media(value);
                    all.Add(current);
                    break;
                case 'a' when current != null:
                    current.AddAttribute(value);
                    break;
                case 'a' when value.StartsWith("control:", StringComparison.OrdinalIgnoreCase):
                    reader.Control = value.Substring(8).Trim();
                    break;
            }
        }

        foreach (Media media in all)
        {
            if (reader.Video == null && media.TryFind("video", "VP8", RtpTrack.VideoClockRate, out int video))
            {
                reader.Video = new MediaTrackInfo(true, video, media.Control);
                frameRate = media.FrameRate;
            }
            else if (reader.Audio == null && media.TryFind("audio", "opus", OpusRate, out int audio))
            {
                reader.Audio = new MediaTrackInfo(false, audio, media.Control);
                channels = media.IsStereo(audio) ? 2 : 1;
            }
            else
            {
                reader.otherFormats.Add(media.FormatName);
            }
        }

        reader.Description = new LiveMediaDescription(name == "-" ? string.Empty : name, reader.Video != null, frameRate, channels);
        return reader;
    }

    private sealed class Media
    {
        private readonly string kind;
        private readonly string[] types;
        private readonly Dictionary<string, string> formats = new Dictionary<string, string>();
        private readonly Dictionary<string, string> parameters = new Dictionary<string, string>();

        public Media(string line)
        {
            // "video 0 RTP/AVP 96 97"
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            kind = parts.Length > 0 ? parts[0] : string.Empty;
            types = parts.Length > 3 ? parts[3..] : [];
        }

        public string Control { get; private set; } = string.Empty;

        public FrameRate FrameRate { get; private set; }

        public string FormatName
        {
            get
            {
                foreach (string type in types)
                {
                    if (formats.TryGetValue(type, out string format)) return format.Split('/')[0];
                }

                return kind;
            }
        }

        public void AddAttribute(string text)
        {
            int colon = text.IndexOf(':');
            if (colon < 0) return;
            string value = text.Substring(colon + 1).Trim();
            switch (text.Substring(0, colon).ToLowerInvariant())
            {
                case "control":
                    Control = value;
                    break;
                case "rtpmap":
                    AddTo(formats, value);
                    break;
                case "fmtp":
                    AddTo(parameters, value);
                    break;
                case "framerate" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double rate) && rate is > 0 and < 1000:
                    FrameRate = Math.Abs(rate - Math.Round(rate)) < 0.001 ? new FrameRate((int)Math.Round(rate), 1) : new FrameRate((int)Math.Round(rate * 1000), 1000);
                    break;
            }
        }

        public bool TryFind(string wantedKind, string encoding, int rate, out int payloadType)
        {
            payloadType = 0;
            if (kind != wantedKind) return false;
            foreach (string type in types)
            {
                if (!formats.TryGetValue(type, out string format)) continue;
                string[] parts = format.Split('/');
                if (parts.Length < 2 || !parts[0].Equals(encoding, StringComparison.OrdinalIgnoreCase)) continue;
                if (parts[1] != rate.ToString(CultureInfo.InvariantCulture)) continue;
                if (int.TryParse(type, NumberStyles.None, CultureInfo.InvariantCulture, out payloadType) && payloadType < 128) return true;
            }

            return false;
        }

        // RFC 7587: without the parameter the sender is likely to send mono, but it may send either.
        public bool IsStereo(int payloadType)
        {
            if (!parameters.TryGetValue(payloadType.ToString(CultureInfo.InvariantCulture), out string text)) return false;
            foreach (string item in text.Split(';'))
            {
                if (item.Trim().Equals("sprop-stereo=1", StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        private static void AddTo(Dictionary<string, string> target, string value)
        {
            int space = value.IndexOf(' ');
            if (space > 0) target.TryAdd(value.Substring(0, space), value.Substring(space + 1).Trim());
        }
    }
}
