using System;
using System.Globalization;

namespace CodeBrix.VideoEncoding.Streaming.Core.Client;

/// <summary>Reads the numbers out of the Transport header with which a server answers SETUP.</summary>
internal static class TransportAnswer
{
    /// <summary>Finds a pair such as "server_port=8000-8001". A single number stands for itself and the next one.</summary>
    public static bool TryReadPair(string transport, string name, int largest, out int first, out int second)
    {
        first = 0;
        second = 0;
        foreach (string field in transport.Split(';'))
        {
            string text = field.Trim();
            if (!text.StartsWith(name, StringComparison.OrdinalIgnoreCase) || text.Length <= name.Length || text[name.Length] != '=') continue;

            string[] numbers = text.Substring(name.Length + 1).Split('-');
            if (!int.TryParse(numbers[0], NumberStyles.None, CultureInfo.InvariantCulture, out first)) return false;
            second = first + 1;
            if (numbers.Length > 1 && !int.TryParse(numbers[1], NumberStyles.None, CultureInfo.InvariantCulture, out second)) return false;
            return first <= largest && second <= largest;
        }

        return false;
    }
}
