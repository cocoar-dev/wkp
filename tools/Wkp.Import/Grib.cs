using System.Buffers.Binary;

namespace Wkp.Import;

/// <summary>One field of a weather model in GRIB edition 2, on the global grid of ECMWF with its packing (CCSDS 121.0-B).</summary>
internal static class Grib
{
    public const int Rows = 721;
    public const int Columns = 1440;

    /// <summary>The steps of latitude and longitude, from the north to the south and from 180° West to the east.</summary>
    public const double Step = 0.25;

    public static float[] Read(ReadOnlySpan<byte> message)
    {
        if (message.Length < 20 || !message.StartsWith("GRIB"u8) || message[7] != 2)
        {
            throw new InvalidDataException("This is no field in GRIB edition 2.");
        }

        var (reference, scale, bits, block, interval) = (0f, 0d, -1, 0, 0);
        for (var rest = message[16..]; !rest.StartsWith("7777"u8);)
        {
            var length = rest.Length > 5 ? BinaryPrimitives.ReadInt32BigEndian(rest) : 0;
            if (length < 5 || length > rest.Length - 4)
            {
                throw new InvalidDataException("The field ends too early.");
            }

            var section = rest[..length];
            rest = rest[length..];
            switch (section[4])
            {
                case 3:
                    CheckGrid(section);
                    break;
                case 5:
                    Expect(U16(section, 9), 42, "packing");
                    reference = BinaryPrimitives.ReadSingleBigEndian(section[11..]);
                    scale = Math.Pow(2, S16(section, 15)) * Math.Pow(10, -S16(section, 17));
                    reference = (float)(reference * Math.Pow(10, -S16(section, 17)));
                    bits = section[19];
                    // Unsigned values, most significant byte first, as differences to the one before. Three bytes or four make no difference in the stream.
                    Expect(section[21] & ~2, 12, "packing flags");
                    (block, interval) = (section[22], U16(section, 23));
                    break;
                case 6:
                    Expect(section[5], 255, "bitmap");
                    break;
                case 7 when bits >= 0:
                    var values = new float[Rows * Columns];
                    if (bits == 0)
                    {
                        Array.Fill(values, reference);
                        return values;
                    }

                    Ccsds.Decode(section[5..], values, bits, block, interval, reference, scale);
                    return values;
            }
        }

        throw new InvalidDataException("The field has no data.");
    }

    private static void CheckGrid(ReadOnlySpan<byte> section)
    {
        Expect(U16(section, 12), 0, "grid");
        Expect(BinaryPrimitives.ReadInt32BigEndian(section[30..]), Columns, "number of columns");
        Expect(BinaryPrimitives.ReadInt32BigEndian(section[34..]), Rows, "number of rows");
        Expect(BinaryPrimitives.ReadInt32BigEndian(section[46..]), 90_000_000, "first latitude");
        Expect(BinaryPrimitives.ReadInt32BigEndian(section[50..]), 180_000_000, "first longitude");
        Expect(section[71], 0, "scanning mode");
    }

    private static int U16(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadUInt16BigEndian(bytes[at..]);

    /// <summary>The first bit is the sign, and the others the amount.</summary>
    private static int S16(ReadOnlySpan<byte> bytes, int at) => U16(bytes, at) is var raw && raw >= 0x8000 ? 0x8000 - raw : raw;

    private static void Expect(int value, int expected, string what)
    {
        if (value != expected)
        {
            throw new InvalidDataException($"The {what} of the field is {value} instead of {expected}.");
        }
    }
}

/// <summary>The lossless compression of CCSDS 121.0-B: blocks of samples, each with the coding that is the shortest for it.</summary>
internal static class Ccsds
{
    /// <param name="bits">Of one sample, up to 24.</param>
    /// <param name="block">How many samples a block has.</param>
    /// <param name="interval">After so many blocks a sample comes as it is, and not as a difference.</param>
    public static void Decode(ReadOnlySpan<byte> packed, float[] values, int bits, int block, int interval, float reference, double scale)
    {
        if (bits is < 1 or > 24 || block is not (8 or 16 or 32 or 64) || interval < 1)
        {
            throw new InvalidDataException("The packing of the field is unknown.");
        }

        var input = new Bits(packed);
        var idBits = bits <= 8 ? 3 : bits <= 16 ? 4 : 5;
        var raw = (1 << idBits) - 1;
        var max = (1 << bits) - 1;
        Span<int> differences = stackalloc int[block];
        var last = 0;
        var zeroBlocks = 0;
        for (int at = 0, number = 0; at < values.Length; at += block, number = (number + 1) % interval)
        {
            // The first sample of an interval stands for itself.
            var first = number == 0 ? 1 : 0;
            differences.Clear();
            if (zeroBlocks > 0)
            {
                zeroBlocks--;
            }
            else if (input.Read(idBits) is var id && id == raw)
            {
                for (var i = 0; i < block; i++)
                {
                    differences[i] = input.Read(bits);
                }

                last = first == 1 ? differences[0] : last;
            }
            else
            {
                var pairs = id == 0 && input.Read(1) == 1;
                last = first == 1 ? input.Read(bits) : last;
                if (id > 0)
                {
                    for (var i = first; i < block; i++)
                    {
                        differences[i] = input.Zeros() << (id - 1);
                    }

                    for (var i = first; i < block && id > 1; i++)
                    {
                        differences[i] |= input.Read(id - 1);
                    }
                }
                else if (pairs)
                {
                    // One number stands for two samples.
                    for (var i = 0; i < block; i += 2)
                    {
                        var pair = input.Zeros();
                        var sum = 0;
                        while ((sum + 1) * (sum + 2) / 2 <= pair)
                        {
                            sum++;
                        }

                        differences[i + 1] = pair - sum * (sum + 1) / 2;
                        differences[i] = sum - differences[i + 1];
                    }
                }
                else
                {
                    // Several blocks without any difference. The fifth code means: until the end of the interval or of 64 blocks.
                    var count = input.Zeros() + 1;
                    zeroBlocks = (count == 5 ? Math.Min(interval - number, 64 - number % 64) : count > 5 ? count - 1 : count) - 1;
                }
            }

            for (var i = 0; i < block && at + i < values.Length; i++)
            {
                if (i >= first)
                {
                    last = Next(last, differences[i], max);
                }

                values[at + i] = (float)(reference + last * scale);
            }
        }
    }

    /// <summary>Small differences alternate between above and below. Beyond the nearer limit there is only one direction left.</summary>
    private static int Next(int last, int difference, int max)
    {
        var room = Math.Min(last, max - last);
        var next = difference <= 2 * room
            ? (difference & 1) == 0 ? last + difference / 2 : last - (difference + 1) / 2
            : room == last ? difference : max - difference;
        return next >= 0 && next <= max ? next : throw new InvalidDataException("The field is damaged.");
    }

    private ref struct Bits(ReadOnlySpan<byte> bytes)
    {
        private readonly ReadOnlySpan<byte> _bytes = bytes;
        private ulong _buffer;
        private int _count;
        private int _next;

        public int Read(int count)
        {
            Fill(count);
            _count -= count;
            return (int)(_buffer >> _count & (1UL << count) - 1);
        }

        /// <summary>How many zeros there are before the next one.</summary>
        public int Zeros()
        {
            for (var zeros = 0; ; zeros += _count, _count = 0)
            {
                Fill(1);
                if ((_buffer & (1UL << _count) - 1) is var rest and > 0)
                {
                    var here = _count - 1 - System.Numerics.BitOperations.Log2(rest);
                    _count -= here + 1;
                    return zeros + here;
                }
            }
        }

        private void Fill(int count)
        {
            while (_count <= 48 && _next < _bytes.Length)
            {
                _buffer = _buffer << 8 | _bytes[_next++];
                _count += 8;
            }

            if (_count < count)
            {
                throw new InvalidDataException("The field ends too early.");
            }
        }
    }
}
