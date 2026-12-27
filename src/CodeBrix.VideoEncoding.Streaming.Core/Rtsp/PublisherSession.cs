using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;
using CodeBrix.VideoEncoding.Streaming.Core.Rtp;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtsp;

/// <summary>What the server knows about a client that sends a stream in: its tracks, and where their packets go.</summary>
internal sealed class PublisherSession
{
    private readonly object sync = new object();
    private readonly SessionDescriptionReader description;
    private readonly string name = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
    private readonly long started = Stopwatch.GetTimestamp();
    private readonly ReceiveClock clock = new ReceiveClock(RtpTrack.VideoClockRate, OpusPacketLength.Rate);
    private readonly List<PublisherTrack> tracks = new List<PublisherTrack>();

    public PublisherSession(SessionDescriptionReader description, LiveStreamRelay relay, string path)
    {
        this.description = description;
        Relay = relay;
        Path = path;
    }

    public LiveStreamRelay Relay { get; }

    public string Path { get; }

    public IReadOnlyList<PublisherTrack> Tracks => tracks;

    public bool HasVideo => tracks.Exists(static track => track.Receiver.IsVideo);

    public long PacketsLost
    {
        get
        {
            long sum = 0;
            foreach (PublisherTrack track in tracks) sum += track.Receiver.PacketsLost;
            return sum;
        }
    }

    /// <summary>
    /// Finds the announced track an address means. Programs put the track's name behind the whole address, behind a query
    /// too, so the end of the address decides.
    /// </summary>
    /// <returns>The track, or null when it is unknown, of no use here, or set up already.</returns>
    public MediaTrackInfo Find(string target)
    {
        string address = target.TrimEnd('/');
        foreach (MediaTrackInfo track in new[] { description.Video, description.Audio })
        {
            if (track == null || tracks.Exists(other => other.Receiver.IsVideo == track.IsVideo)) continue;
            string control = track.Control.Trim('/');
            bool isIt = control.Length == 0 || control == "*"
                ? tracks.Count == 0
                : address.Equals(control, StringComparison.Ordinal) || address.EndsWith("/" + control, StringComparison.Ordinal);
            if (isIt) return track;
        }

        return null;
    }

    public PublisherTrack Add(MediaTrackInfo info, bool isUdp)
    {
        PublisherTrack track = new PublisherTrack(new RtpTrackReceiver(info.IsVideo, info.PayloadType, clock, isUdp, Relay.Write));
        tracks.Add(track);
        return track;
    }

    /// <summary>Takes a packet of one of the tracks.</summary>
    /// <exception cref="NotSupportedException">The pictures have changed their size.</exception>
    public void Take(PublisherTrack track, bool isControl, ReadOnlySpan<byte> packet)
    {
        TimeSpan now = Stopwatch.GetElapsedTime(started);
        lock (sync)
        {
            if (isControl) track.Receiver.OnControl(packet, now);
            else track.Receiver.OnMedia(packet, now);
        }
    }

    /// <summary>Writes what the sender of a track wants to know. Returns the length, 0 when there is nothing yet.</summary>
    public int WriteReport(PublisherTrack track, Span<byte> target)
    {
        lock (sync) return track.Receiver.WriteReport(target, name, Stopwatch.GetElapsedTime(started));
    }
}
