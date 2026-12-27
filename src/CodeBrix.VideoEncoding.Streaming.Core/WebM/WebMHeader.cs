using System;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;
using CodeBrix.VideoProcessing.Core.Media;

namespace CodeBrix.VideoEncoding.Streaming.Core.WebM;

/// <summary>Builds what every WebM viewer gets first: the EBML header, the open Segment, Info and Tracks.</summary>
internal static class WebMHeader
{
    public const int VideoTrack = 1;
    public const int AudioTrack = 2;

    private const string Application = "CodeBrix.VideoEncoding.Streaming.Core";
    private const ulong NanosecondsPerMillisecond = 1_000_000;

    public static byte[] Build(LiveStreamOptions options)
    {
        EbmlBuffer header = new EbmlBuffer();
        header.Master(WebMIds.Ebml, ebml =>
        {
            ebml.Unsigned(WebMIds.EbmlVersion, 1);
            ebml.Unsigned(WebMIds.EbmlReadVersion, 1);
            ebml.Unsigned(WebMIds.EbmlMaxIdLength, 4);
            ebml.Unsigned(WebMIds.EbmlMaxSizeLength, 8);
            ebml.Text(WebMIds.DocType, "webm");

            // Version 4 has CodecDelay and SeekPreRoll; a reader needs version 2 for SimpleBlock.
            ebml.Unsigned(WebMIds.DocTypeVersion, 4);
            ebml.Unsigned(WebMIds.DocTypeReadVersion, 2);
        });

        header.OpenMaster(WebMIds.Segment);
        header.Master(WebMIds.Info, info =>
        {
            info.Unsigned(WebMIds.TimestampScale, NanosecondsPerMillisecond);
            info.Text(WebMIds.Title, options.Name);
            info.Text(WebMIds.MuxingApp, Application);
            info.Text(WebMIds.WritingApp, Application);
        });
        header.Master(WebMIds.Tracks, tracks =>
        {
            tracks.Master(WebMIds.TrackEntry, track => WriteVideoTrack(track, options));
            if (options.HasAudio) tracks.Master(WebMIds.TrackEntry, track => WriteAudioTrack(track, options.OpusHeader.Span.ToArray()));
        });
        return header.ToArray();
    }

    private static void WriteVideoTrack(EbmlBuffer track, LiveStreamOptions options)
    {
        track.Unsigned(WebMIds.TrackNumber, VideoTrack);
        track.Unsigned(WebMIds.TrackUid, VideoTrack);
        track.Unsigned(WebMIds.TrackType, 1);
        track.Unsigned(WebMIds.FlagLacing, 0);
        track.Text(WebMIds.Language, "und");
        track.Text(WebMIds.CodecId, options.IsVp8 ? "V_VP8" : "V_VP9");
        if (options.FrameRate.IsSpecified)
        {
            ulong duration = (ulong)Math.Round(1e9 / options.FrameRate.FramesPerSecond);
            if (duration > 0) track.Unsigned(WebMIds.DefaultDuration, duration);
        }

        track.Master(WebMIds.Video, video =>
        {
            video.Unsigned(WebMIds.PixelWidth, (ulong)options.Width);
            video.Unsigned(WebMIds.PixelHeight, (ulong)options.Height);
            WriteColour(video, options);
        });
    }

    private static void WriteAudioTrack(EbmlBuffer track, byte[] opusHeader)
    {
        OpusHeaderInfo.TryRead(opusHeader, out OpusHeaderInfo opus);
        track.Unsigned(WebMIds.TrackNumber, AudioTrack);
        track.Unsigned(WebMIds.TrackUid, AudioTrack);
        track.Unsigned(WebMIds.TrackType, 2);
        track.Unsigned(WebMIds.FlagLacing, 0);
        track.Text(WebMIds.Language, "und");
        track.Text(WebMIds.CodecId, "A_OPUS");
        track.Binary(WebMIds.CodecPrivate, opusHeader);
        track.Unsigned(WebMIds.CodecDelay, (ulong)opus.PreSkip * 1_000_000_000 / OpusPacketLength.Rate);
        track.Unsigned(WebMIds.SeekPreRoll, 80 * NanosecondsPerMillisecond);
        track.Master(WebMIds.Audio, audio =>
        {
            audio.Float(WebMIds.SamplingFrequency, OpusPacketLength.Rate);
            audio.Unsigned(WebMIds.Channels, (ulong)opus.Channels);
        });
    }

    private static void WriteColour(EbmlBuffer video, LiveStreamOptions options)
    {
        // The numbers are the code points of ITU-T H.273; 0 here means "write nothing".
        uint matrix = options.ColorMatrix switch
        {
            VideoColorMatrix.Bt601 => 6,
            VideoColorMatrix.Bt709 => 1,
            VideoColorMatrix.Bt2020NonConstant => 9,
            VideoColorMatrix.Bt2020Constant => 10,
            _ => 0
        };
        uint range = options.ColorRange switch
        {
            VideoColorRange.Limited => 1,
            VideoColorRange.Full => 2,
            _ => 0
        };
        uint transfer = options.ColorTransfer switch
        {
            VideoColorTransfer.Bt709 => 1,
            VideoColorTransfer.Srgb => 13,
            VideoColorTransfer.Linear => 8,
            VideoColorTransfer.Pq => 16,
            VideoColorTransfer.Hlg => 18,
            _ => 0
        };
        uint primaries = options.ColorPrimaries switch
        {
            VideoColorPrimaries.Bt709 => 1,
            VideoColorPrimaries.Bt601Pal => 5,
            VideoColorPrimaries.Bt601Ntsc => 6,
            VideoColorPrimaries.Bt2020 => 9,
            VideoColorPrimaries.DciP3 => 11,
            VideoColorPrimaries.DisplayP3 => 12,
            _ => 0
        };

        // For the RGB matrix the code point itself is 0, so it needs its own test.
        bool rgb = options.ColorMatrix == VideoColorMatrix.Rgb;
        if (!rgb && matrix + range + transfer + primaries == 0) return;

        video.Master(WebMIds.Colour, colour =>
        {
            if (rgb || matrix != 0) colour.Unsigned(WebMIds.MatrixCoefficients, matrix);
            if (range != 0) colour.Unsigned(WebMIds.Range, range);
            if (transfer != 0) colour.Unsigned(WebMIds.TransferCharacteristics, transfer);
            if (primaries != 0) colour.Unsigned(WebMIds.Primaries, primaries);
        });
    }
}
