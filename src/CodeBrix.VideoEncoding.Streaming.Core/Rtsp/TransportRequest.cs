using System;
using System.Globalization;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtsp;

/// <summary>The way of transport a player asks for in SETUP, reduced to what the server offers.</summary>
internal sealed class TransportRequest
{
    // Media goes only to ports that ordinary programs open; the well-known services below have no use for it.
    private const int LowestClientPort = 1024;

    private TransportRequest()
    {
    }

    /// <summary>True for packets inside the RTSP connection, false for UDP.</summary>
    public bool IsTcp { get; private init; }

    /// <summary>TCP: the channel for the media, or -1 when the player leaves the choice to the server.</summary>
    public int MediaChannel { get; private init; } = -1;

    public int ControlChannel { get; private init; } = -1;

    /// <summary>UDP: the player's port for the media.</summary>
    public int MediaPort { get; private init; }

    public int ControlPort { get; private init; }

    /// <summary>
    /// Picks the first alternative in a Transport header that can be served. A <c>destination</c> in it is ignored on
    /// purpose: media only ever goes to the address the connection comes from.
    /// </summary>
    /// <returns>The choice, or null when none of the alternatives is possible.</returns>
    public static TransportRequest Choose(string header, bool allowUdp)
    {
        foreach (string alternative in header.Split(','))
        {
            TransportRequest request = Read(alternative.Split(';', StringSplitOptions.TrimEntries), allowUdp);
            if (request != null) return request;
        }

        return null;
    }

    private static TransportRequest Read(string[] parts, bool allowUdp)
    {
        bool isTcp = Is(parts[0], "RTP/AVP/TCP");
        if (!isTcp && !(allowUdp && (Is(parts[0], "RTP/AVP") || Is(parts[0], "RTP/AVP/UDP")))) return null;

        int first = -1;
        int second = -1;
        string wanted = isTcp ? "interleaved=" : "client_port=";
        foreach (string part in parts)
        {
            if (Is(part, "multicast")) return null;
            if (part.StartsWith(wanted, StringComparison.OrdinalIgnoreCase)
                && !TryReadRange(part.AsSpan(wanted.Length), out first, out second))
            {
                return null;
            }
        }

        if (isTcp)
        {
            return first > 255 || second > 255 || (first >= 0 && first == second)
                ? null
                : new TransportRequest { IsTcp = true, MediaChannel = first, ControlChannel = second };
        }

        return first < LowestClientPort || second < LowestClientPort || first > 65535 || second > 65535
            ? null
            : new TransportRequest { MediaPort = first, ControlPort = second };
    }

    private static bool Is(string text, string expected) => string.Equals(text, expected, StringComparison.OrdinalIgnoreCase);

    private static bool TryReadRange(ReadOnlySpan<char> text, out int first, out int second)
    {
        second = -1;
        int dash = text.IndexOf('-');
        if (!TryReadNumber(dash < 0 ? text : text.Slice(0, dash), out first)) return false;
        if (dash >= 0) return TryReadNumber(text.Slice(dash + 1), out second);
        second = first + 1;
        return true;
    }

    private static bool TryReadNumber(ReadOnlySpan<char> text, out int number) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number <= 65535;
}
