using System.Buffers.Binary;

namespace Wkp.Import.Tests;

public sealed class GribTests
{
    /// <summary>Each way to write a block, in every size that the standard has a code for.</summary>
    [Fact]
    public void Reads_every_coding()
    {
        var used = new HashSet<string>();
        foreach (var (bits, block, interval) in new[] { (6, 8, 3), (12, 32, 128), (16, 16, 7), (24, 64, 5) })
        {
            var random = new Random(bits);
            var max = (1 << bits) - 1;
            var samples = new int[block * 2000 + 3];
            for (int at = 0, last = max / 2; at < samples.Length; at++)
            {
                // A long calm at the start. Then calm parts, single and small steps, jumps, and both limits.
                last = (at < block * 200 ? 0 : at / (block * 7) % 6) switch
                {
                    0 => last,
                    1 => Math.Clamp(last + (random.Next(12) == 0 ? 1 : 0), 0, max),
                    2 => Math.Clamp(last + random.Next(-1, 2), 0, max),
                    3 => Math.Clamp(last + random.Next(-20, 21), 0, max),
                    4 => random.Next(max + 1),
                    _ => random.Next(2) * max,
                };
                samples[at] = last;
            }

            var packed = Packer.Pack(samples, bits, block, interval, used);
            var values = new float[samples.Length];
            Ccsds.Decode(packed, values, bits, block, interval, 0, 1);
            Assert.Equal(samples.Select(s => (float)s), values);
            Assert.Throws<InvalidDataException>(() => Ccsds.Decode(packed.AsSpan(0, packed.Length / 2), values, bits, block, interval, 0, 1));
        }

        Assert.Superset(new HashSet<string> { "raw", "split 0", "split 1", "split 5", "pairs", "zeros", "many zeros", "zeros to the end" }, used);
    }

    [Fact]
    public void Reads_a_field()
    {
        var samples = Enumerable.Range(0, Grib.Rows * Grib.Columns).Select(i => i / Grib.Columns).ToArray();
        var values = Grib.Read(Packer.Field(250.5f, samples, 10));
        // Two to the power of -1, and ten to the power of -1.
        Assert.Equal([25.05f, 25.05f, 25.1f, 61.05f], new[] { values[0], values[1439], values[1440], values[^1] }.Select(v => MathF.Round(v, 3)));
        Assert.All(Grib.Read(Packer.Constant(7)), v => Assert.Equal(7, v));
    }

    [Theory]
    [InlineData(0)] // The start.
    [InlineData(7)] // The edition.
    [InlineData(16 + 13)] // The kind of the grid.
    [InlineData(16 + 53)] // The first longitude.
    [InlineData(16 + 72 + 10)] // The packing.
    [InlineData(16 + 72 + 25 + 5)] // The bitmap.
    [InlineData(16 + 1)] // The length of a section.
    public void Refuses_what_it_does_not_know(int at)
    {
        var message = Packer.Constant(7);
        message[at] ^= 0x41;
        Assert.Throws<InvalidDataException>(() => Grib.Read(message));
    }
}

/// <summary>Writes what <see cref="Grib"/> reads.</summary>
internal static class Packer
{
    public static byte[] Constant(float value) => Message(value, 0, 0, 0, []);

    /// <summary>The samples count halves, and all of it is divided by ten.</summary>
    public static byte[] Field(float reference, int[] samples, int bits) => Message(reference, 0x8001, 1, bits, Pack(samples, bits, 32, 128, []));

    private static byte[] Message(float reference, int binary, int @decimal, int bits, byte[] data)
    {
        var grid = Section(3, 72);
        Put(grid, 30, Grib.Columns);
        Put(grid, 34, Grib.Rows);
        Put(grid, 46, 90_000_000);
        Put(grid, 50, 180_000_000);
        var packing = Section(5, 25);
        packing[10] = 42;
        BinaryPrimitives.WriteSingleBigEndian(packing.AsSpan(11), reference);
        BinaryPrimitives.WriteUInt16BigEndian(packing.AsSpan(15), (ushort)binary);
        BinaryPrimitives.WriteUInt16BigEndian(packing.AsSpan(17), (ushort)@decimal);
        (packing[19], packing[21], packing[22], packing[24]) = ((byte)bits, 14, 32, 128);
        var bitmap = Section(6, 6);
        bitmap[5] = 255;
        return [.. "GRIB"u8, 0, 0, 0, 2, .. new byte[8], .. grid, .. packing, .. bitmap, .. Section(7, 5 + data.Length)[..5], .. data, .. "7777"u8];
    }

    private static byte[] Section(byte number, int length)
    {
        var section = new byte[length];
        Put(section, 0, length);
        section[4] = number;
        return section;
    }

    private static void Put(byte[] section, int at, int value) => BinaryPrimitives.WriteInt32BigEndian(section.AsSpan(at), value);

    public static byte[] Pack(int[] samples, int bits, int block, int interval, HashSet<string> used)
    {
        var output = new List<bool>();
        var idBits = bits <= 8 ? 3 : bits <= 16 ? 4 : 5;
        var raw = (1 << idBits) - 1;
        var max = (1 << bits) - 1;
        var blocks = samples.Chunk(block).Select(b => b.Length == block ? b : [.. b, .. Enumerable.Repeat(b[^1], block - b.Length)]).ToArray();
        var last = 0;
        var differences = blocks.Select((samplesOfBlock, number) => samplesOfBlock.Select((sample, i) =>
        {
            var before = i == 0 && number % interval == 0 ? sample : last;
            last = sample;
            var room = Math.Min(before, max - before);
            return Math.Abs(sample - before) > room ? room + Math.Abs(sample - before) : sample >= before ? 2 * (sample - before) : 2 * (before - sample) - 1;
        }).ToArray()).ToArray();
        for (var number = 0; number < blocks.Length; number++)
        {
            var first = number % interval == 0 ? 1 : 0;
            var all = differences[number];
            void Start(int id, string name)
            {
                used.Add(name);
                Write(id, idBits);
            }

            void Head()
            {
                if (first == 1)
                {
                    Write(blocks[number][0], bits);
                }
            }

            if (all.All(d => d == 0))
            {
                // As many as there are until the end of the interval or of 64 blocks.
                var limit = Math.Min(interval - number % interval, 64 - number % interval % 64);
                var count = differences.Skip(number).Take(limit).TakeWhile(b => b.All(d => d == 0)).Count();
                var toTheEnd = count == limit && count >= 5;
                Start(0, toTheEnd ? "zeros to the end" : count < 5 ? "zeros" : "many zeros");
                Write(0, 1);
                Head();
                Zeros(toTheEnd ? 4 : count < 5 ? count - 1 : count);
                number += count - 1;
                continue;
            }

            long Pairs() => all.Chunk(2).Sum(p => ((long)p[0] + p[1]) * (p[0] + p[1] + 1) / 2 + p[1] + 1);
            var split = Enumerable.Range(0, raw - 1).MinBy(k => all.Skip(first).Sum(d => (long)(d >> k) + 1 + k));
            var size = all.Skip(first).Sum(d => (long)(d >> split) + 1 + split);
            if (Pairs() < size)
            {
                Start(0, "pairs");
                Write(1, 1);
                Head();
                foreach (var pair in all.Chunk(2))
                {
                    Zeros((pair[0] + pair[1]) * (pair[0] + pair[1] + 1) / 2 + pair[1]);
                }
            }
            else if (size < block * bits)
            {
                Start(split + 1, $"split {split}");
                Head();
                foreach (var d in all.Skip(first))
                {
                    Zeros(d >> split);
                }

                foreach (var d in all.Skip(first))
                {
                    Write(d & (1 << split) - 1, split);
                }
            }
            else
            {
                Start(raw, "raw");
                foreach (var d in first == 1 ? [blocks[number][0], .. all.Skip(1)] : all)
                {
                    Write(d, bits);
                }
            }
        }

        return [.. output.Chunk(8).Select(b => (byte)b.Select((bit, i) => bit ? 128 >> i : 0).Sum())];

        void Write(int value, int count)
        {
            for (var i = count - 1; i >= 0; i--)
            {
                output.Add((value >> i & 1) == 1);
            }
        }

        void Zeros(int count)
        {
            output.AddRange(Enumerable.Repeat(false, count));
            output.Add(true);
        }
    }
}
