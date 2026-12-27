using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

/// <summary>
/// A small reader for the WebM this library writes, made from the specification alone and strict about it. Reads whole
/// blocks only, so it can look at a stream that is still growing.
/// </summary>
internal sealed class WebMDocument
{
    private static readonly HashSet<uint> Masters = new HashSet<uint>
    {
        0x1A45DFA3, 0x1549A966, 0x1654AE6B, 0xAE, 0xE0, 0xE1, 0x55B0
    };

    private WebMDocument()
    {
    }

    /// <summary>The elements before the first cluster, by "parent/child" path of hexadecimal IDs, in order.</summary>
    public List<(string Path, byte[] Value)> Header { get; } = new List<(string Path, byte[] Value)>();

    public List<Cluster> Clusters { get; } = new List<Cluster>();

    public IEnumerable<Block> Blocks => Clusters.SelectMany(cluster => cluster.Blocks);

    public IEnumerable<Block> Video => Blocks.Where(block => block.Track == 1);

    public IEnumerable<Block> Audio => Blocks.Where(block => block.Track == 2);

    public byte[] Value(string path) => Header.Single(element => element.Path == path).Value;

    public ulong Number(string path) => Value(path).Aggregate(0UL, (total, b) => (total << 8) | b);

    public bool Has(string path) => Header.Any(element => element.Path == path);

    public static WebMDocument Read(byte[] bytes)
    {
        WebMDocument document = new WebMDocument();
        int position = 0;
        Cluster cluster = null;
        while (TryReadStart(bytes, ref position, out uint id, out long size))
        {
            if (id == 0x18538067 || id == 0x1F43B675)
            {
                if (size != -1) throw new InvalidDataException("A live segment and its clusters have no known size.");
                if (id == 0x1F43B675) document.Clusters.Add(cluster = new Cluster());
                continue;
            }

            if (size < 0) throw new InvalidDataException($"Element {id:X} must have a size.");
            if (position + size > bytes.Length) break;
            ReadOnlySpan<byte> value = bytes.AsSpan(position, (int)size);
            position += (int)size;

            if (cluster == null) document.AddHeader(string.Empty, id, value);
            else if (id == 0xE7) cluster.Milliseconds = BinaryPrimitives.ReadInt64BigEndian(value);
            else if (id == 0xA3) cluster.Blocks.Add(new Block(cluster.Milliseconds, value));
            else throw new InvalidDataException($"Element {id:X} does not belong in a cluster.");
        }

        return document;
    }

    private void AddHeader(string parent, uint id, ReadOnlySpan<byte> value)
    {
        string path = parent + id.ToString("X");
        if (!Masters.Contains(id))
        {
            Header.Add((path, value.ToArray()));
            return;
        }

        // Tracks are told apart by a number: "AE1", "AE2".
        if (id == 0xAE) path += 1 + Header.Count(element => element.Path.EndsWith("/D7", StringComparison.Ordinal));
        byte[] inner = value.ToArray();
        int position = 0;
        while (TryReadStart(inner, ref position, out uint child, out long size))
        {
            AddHeader(path + "/", child, inner.AsSpan(position, checked((int)size)));
            position += (int)size;
        }
    }

    private static bool TryReadStart(byte[] bytes, ref int position, out uint id, out long size)
    {
        id = 0;
        size = 0;
        int at = position;
        if (at >= bytes.Length) return false;
        int idLength = LeadingZeros(bytes[at]) + 1;
        if (idLength > 4) throw new InvalidDataException("An element ID is too long.");
        if (at + idLength >= bytes.Length) return false;
        for (int i = 0; i < idLength; i++) id = (id << 8) | bytes[at++];

        int sizeLength = LeadingZeros(bytes[at]) + 1;
        if (at + sizeLength > bytes.Length) return false;
        long value = bytes[at++] & (0xFF >> sizeLength);
        for (int i = 1; i < sizeLength; i++) value = (value << 8) | bytes[at++];
        size = value == (1L << (7 * sizeLength)) - 1 ? -1 : value;
        position = at;
        return true;
    }

    private static int LeadingZeros(byte value)
    {
        int zeros = 0;
        while (zeros < 8 && (value & (0x80 >> zeros)) == 0) zeros++;
        return zeros;
    }

    public sealed class Cluster
    {
        public long Milliseconds { get; set; }

        public List<Block> Blocks { get; } = new List<Block>();
    }

    public sealed class Block
    {
        public Block(long clusterMilliseconds, ReadOnlySpan<byte> value)
        {
            Track = value[0] & 0x7F;
            Relative = BinaryPrimitives.ReadInt16BigEndian(value.Slice(1));
            Milliseconds = clusterMilliseconds + Relative;
            IsKeyFrame = (value[3] & 0x80) != 0;
            Data = value.Slice(4).ToArray();
        }

        public int Track { get; }

        public int Relative { get; }

        public long Milliseconds { get; }

        public bool IsKeyFrame { get; }

        public byte[] Data { get; }
    }
}
