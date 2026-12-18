using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace Serve100.Protocol;

/// <summary>
/// Native 110CN game-socket transport cryptography:
/// - N1 (class 0, opcode 1) per-byte transform: S2C ror8(b ^ 0xB5, 6), C2S/client rol8(b, 6) ^ 0xB5.
/// - 14 ECB block-cipher slots selected by (opcode % 14), initialized sequentially from the
///   334-byte codec material delivered in N1 field 3.
/// Verified bit-for-bit against 110CN DNF.exe native instructions (slots 0..13).
/// </summary>
public sealed class Client110PacketCrypto : IDisposable
{
    public const int SlotCount = 14;
    public const int CodecMaterialLength = 334;

    private static readonly int[] SlotKeySizes = [16, 16, 60, 32, 16, 10, 16, 56, 16, 16, 8, 16, 16, 40];
    private static readonly int[] SlotBlockSizes = [16, 8, 16, 16, 16, 8, 8, 8, 8, 16, 4, 8, 16, 8];

    private readonly IBlockSlot[] _slots;
    private bool _disposed;

    public Client110PacketCrypto(ReadOnlySpan<byte> codecMaterial)
    {
        if (codecMaterial.Length != CodecMaterialLength)
            throw new ProtocolException($"110CN codec material must be {CodecMaterialLength} bytes");

        _slots = new IBlockSlot[SlotCount];
        int offset = 0;
        for (int i = 0; i < SlotCount; i++)
        {
            var key = codecMaterial.Slice(offset, SlotKeySizes[i]);
            offset += SlotKeySizes[i];
            _slots[i] = i switch
            {
                0 => new BigEndianXteaSlot(key),
                1 => new Cast5Slot(key),
                2 => new CustomByteKeyRc6Slot(key),
                3 => new Twofish256Slot(key),
                4 => new Aes128EcbSlot(key),
                5 => new SkipjackSlot(key),
                6 => new KasumiSlot(key),
                7 => new HalfInitBlowfishSlot(key),
                8 => new LittleEndianXteaSlot(key),
                9 => new TweakedAnubisSlot(key),
                10 => new Xor32Slot(key),
                11 => new KhazadSlot(key),
                12 => new NoekeonSlot(key),
                13 => new Multi2Slot(key),
                _ => throw new InvalidOperationException()
            };
        }
    }

    public static int SlotIndex(ushort opcode) => opcode % SlotCount;
    public static int KeySize(int slot) => SlotKeySizes[slot];
    public static int BlockSizeForSlot(int slot) => SlotBlockSizes[slot];
    public static int BlockSize(ushort opcode) => SlotBlockSizes[opcode % SlotCount];

    public static int PaddedLength(ushort opcode, int plaintextLength)
    {
        if (plaintextLength <= 0) return 0;
        int bs = BlockSize(opcode);
        int rem = plaintextLength % bs;
        return rem == 0 ? plaintextLength : plaintextLength + (bs - rem);
    }

    public static byte[] EncryptN1(ReadOnlySpan<byte> plaintext)
    {
        byte[] output = new byte[plaintext.Length];
        for (int i = 0; i < plaintext.Length; i++)
        {
            byte v = (byte)(plaintext[i] ^ 0xB5);
            output[i] = (byte)((v >> 6) | (v << 2));
        }
        return output;
    }

    public static byte[] DecryptN1(ReadOnlySpan<byte> ciphertext)
    {
        byte[] output = new byte[ciphertext.Length];
        for (int i = 0; i < ciphertext.Length; i++)
        {
            byte b = ciphertext[i];
            output[i] = (byte)(((b << 6) | (b >> 2)) ^ 0xB5);
        }
        return output;
    }

    public byte[] Encrypt(ushort opcode, ReadOnlySpan<byte> plaintext)
        => EncryptSlot(opcode % SlotCount, plaintext);

    public byte[] Decrypt(ushort opcode, ReadOnlySpan<byte> ciphertext)
        => DecryptSlot(opcode % SlotCount, ciphertext);

    public byte[] EncryptSlot(int slot, ReadOnlySpan<byte> plaintext)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)slot >= SlotCount) throw new ArgumentOutOfRangeException(nameof(slot));
        if (plaintext.IsEmpty) return [];
        int bs = SlotBlockSizes[slot];
        int paddedLen = (plaintext.Length + bs - 1) / bs * bs;
        byte[] input = new byte[paddedLen];
        plaintext.CopyTo(input);
        byte[] output = new byte[paddedLen];
        _slots[slot].EncryptEcb(input, output);
        return output;
    }

    public byte[] DecryptSlot(int slot, ReadOnlySpan<byte> ciphertext)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)slot >= SlotCount) throw new ArgumentOutOfRangeException(nameof(slot));
        if (ciphertext.IsEmpty) return [];
        int bs = SlotBlockSizes[slot];
        if (ciphertext.Length % bs != 0)
            throw new ProtocolException($"Ciphertext length {ciphertext.Length} is not aligned to slot {slot} block size {bs}");
        byte[] output = new byte[ciphertext.Length];
        _slots[slot].DecryptEcb(ciphertext, output);
        return output;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var slot in _slots)
            (slot as IDisposable)?.Dispose();
    }

    private interface IBlockSlot
    {
        void EncryptEcb(ReadOnlySpan<byte> input, Span<byte> output);
        void DecryptEcb(ReadOnlySpan<byte> input, Span<byte> output);
    }

    // Slot 0: Big-Endian XTEA-32 (wrapper BlockSize=16, inner block=8)
    private sealed class BigEndianXteaSlot : IBlockSlot
    {
        private readonly uint[] _k = new uint[4];
        public BigEndianXteaSlot(ReadOnlySpan<byte> key)
        {
            for (int i = 0; i < 4; i++)
                _k[i] = BinaryPrimitives.ReadUInt32BigEndian(key.Slice(i * 4, 4));
        }

        public void EncryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int off = 0; off < input.Length; off += 8)
            {
                uint v0 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off, 4));
                uint v1 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off + 4, 4));
                uint sum = 0;
                for (int r = 0; r < 32; r++)
                {
                    v0 += (((v1 << 4) ^ (v1 >> 5)) + v1) ^ (sum + _k[sum & 3]);
                    sum += 0x9E3779B9u;
                    v1 += (((v0 << 4) ^ (v0 >> 5)) + v0) ^ (sum + _k[(sum >> 11) & 3]);
                }
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off, 4), v0);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off + 4, 4), v1);
            }
        }

        public void DecryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int off = 0; off < input.Length; off += 8)
            {
                uint v0 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off, 4));
                uint v1 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off + 4, 4));
                uint sum = 0xC6EF3720u;
                for (int r = 0; r < 32; r++)
                {
                    v1 -= (((v0 << 4) ^ (v0 >> 5)) + v0) ^ (sum + _k[(sum >> 11) & 3]);
                    sum -= 0x9E3779B9u;
                    v0 -= (((v1 << 4) ^ (v1 >> 5)) + v1) ^ (sum + _k[sum & 3]);
                }
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off, 4), v0);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off + 4, 4), v1);
            }
        }
    }

    // Slot 1: RFC 2144 CAST5 (CAST-128, 16 rounds, Big-Endian)
    private sealed class Cast5Slot : IBlockSlot
    {
        private readonly uint[] _km = new uint[16];
        private readonly int[] _kr = new int[16];

        public Cast5Slot(ReadOnlySpan<byte> key)
        {
            var s = Client110CipherTables.Cast5S;
            uint S5(uint x) => s[4 * 256 + (x & 0xFF)];
            uint S6(uint x) => s[5 * 256 + (x & 0xFF)];
            uint S7(uint x) => s[6 * 256 + (x & 0xFF)];
            uint S8(uint x) => s[7 * 256 + (x & 0xFF)];

            byte[] x = new byte[16];
            key.CopyTo(x);
            byte[] z = new byte[16];
            uint[] k = new uint[32];

            uint X(int i) => BinaryPrimitives.ReadUInt32BigEndian(x.AsSpan(i * 4, 4));
            void SetZ(int i, uint v) => BinaryPrimitives.WriteUInt32BigEndian(z.AsSpan(i * 4, 4), v);
            uint Z(int i) => BinaryPrimitives.ReadUInt32BigEndian(z.AsSpan(i * 4, 4));
            void SetX(int i, uint v) => BinaryPrimitives.WriteUInt32BigEndian(x.AsSpan(i * 4, 4), v);

            for (int half = 0; half < 2; half++)
            {
                int o = half * 16;
                SetZ(0, X(0) ^ S5(x[13]) ^ S6(x[15]) ^ S7(x[12]) ^ S8(x[14]) ^ S7(x[8]));
                SetZ(1, X(2) ^ S5(z[0]) ^ S6(z[2]) ^ S7(z[1]) ^ S8(z[3]) ^ S8(x[10]));
                SetZ(2, X(3) ^ S5(z[7]) ^ S6(z[6]) ^ S7(z[5]) ^ S8(z[4]) ^ S5(x[9]));
                SetZ(3, X(1) ^ S5(z[10]) ^ S6(z[9]) ^ S7(z[11]) ^ S8(z[8]) ^ S6(x[11]));
                k[o + 0] = S5(z[8]) ^ S6(z[9]) ^ S7(z[7]) ^ S8(z[6]) ^ S5(z[2]);
                k[o + 1] = S5(z[10]) ^ S6(z[11]) ^ S7(z[5]) ^ S8(z[4]) ^ S6(z[6]);
                k[o + 2] = S5(z[12]) ^ S6(z[13]) ^ S7(z[3]) ^ S8(z[2]) ^ S7(z[9]);
                k[o + 3] = S5(z[14]) ^ S6(z[15]) ^ S7(z[1]) ^ S8(z[0]) ^ S8(z[12]);

                SetX(0, Z(2) ^ S5(z[5]) ^ S6(z[7]) ^ S7(z[4]) ^ S8(z[6]) ^ S7(z[0]));
                SetX(1, Z(0) ^ S5(x[0]) ^ S6(x[2]) ^ S7(x[1]) ^ S8(x[3]) ^ S8(z[2]));
                SetX(2, Z(1) ^ S5(x[7]) ^ S6(x[6]) ^ S7(x[5]) ^ S8(x[4]) ^ S5(z[1]));
                SetX(3, Z(3) ^ S5(x[10]) ^ S6(x[9]) ^ S7(x[11]) ^ S8(x[8]) ^ S6(z[3]));
                k[o + 4] = S5(x[3]) ^ S6(x[2]) ^ S7(x[12]) ^ S8(x[13]) ^ S5(x[8]);
                k[o + 5] = S5(x[1]) ^ S6(x[0]) ^ S7(x[14]) ^ S8(x[15]) ^ S6(x[13]);
                k[o + 6] = S5(x[7]) ^ S6(x[6]) ^ S7(x[8]) ^ S8(x[9]) ^ S7(x[3]);
                k[o + 7] = S5(x[5]) ^ S6(x[4]) ^ S7(x[10]) ^ S8(x[11]) ^ S8(x[7]);

                SetZ(0, X(0) ^ S5(x[13]) ^ S6(x[15]) ^ S7(x[12]) ^ S8(x[14]) ^ S7(x[8]));
                SetZ(1, X(2) ^ S5(z[0]) ^ S6(z[2]) ^ S7(z[1]) ^ S8(z[3]) ^ S8(x[10]));
                SetZ(2, X(3) ^ S5(z[7]) ^ S6(z[6]) ^ S7(z[5]) ^ S8(z[4]) ^ S5(x[9]));
                SetZ(3, X(1) ^ S5(z[10]) ^ S6(z[9]) ^ S7(z[11]) ^ S8(z[8]) ^ S6(x[11]));
                k[o + 8] = S5(z[3]) ^ S6(z[2]) ^ S7(z[12]) ^ S8(z[13]) ^ S5(z[9]);
                k[o + 9] = S5(z[1]) ^ S6(z[0]) ^ S7(z[14]) ^ S8(z[15]) ^ S6(z[12]);
                k[o + 10] = S5(z[7]) ^ S6(z[6]) ^ S7(z[8]) ^ S8(z[9]) ^ S7(z[2]);
                k[o + 11] = S5(z[5]) ^ S6(z[4]) ^ S7(z[10]) ^ S8(z[11]) ^ S8(z[6]);

                SetX(0, Z(2) ^ S5(z[5]) ^ S6(z[7]) ^ S7(z[4]) ^ S8(z[6]) ^ S7(z[0]));
                SetX(1, Z(0) ^ S5(x[0]) ^ S6(x[2]) ^ S7(x[1]) ^ S8(x[3]) ^ S8(z[2]));
                SetX(2, Z(1) ^ S5(x[7]) ^ S6(x[6]) ^ S7(x[5]) ^ S8(x[4]) ^ S5(z[1]));
                SetX(3, Z(3) ^ S5(x[10]) ^ S6(x[9]) ^ S7(x[11]) ^ S8(x[8]) ^ S6(z[3]));
                k[o + 12] = S5(x[8]) ^ S6(x[9]) ^ S7(x[7]) ^ S8(x[6]) ^ S5(x[3]);
                k[o + 13] = S5(x[10]) ^ S6(x[11]) ^ S7(x[5]) ^ S8(x[4]) ^ S6(x[7]);
                k[o + 14] = S5(x[12]) ^ S6(x[13]) ^ S7(x[3]) ^ S8(x[2]) ^ S7(x[8]);
                k[o + 15] = S5(x[14]) ^ S6(x[15]) ^ S7(x[1]) ^ S8(x[0]) ^ S8(x[13]);
            }

            for (int i = 0; i < 16; i++)
            {
                _km[i] = k[i];
                _kr[i] = (int)(k[16 + i] & 31);
            }
        }

        private static uint F1(uint d, uint km, int kr)
        {
            var s = Client110CipherTables.Cast5S;
            uint I = BitOperations.RotateLeft(km + d, kr);
            return ((s[I >> 24] ^ s[256 + ((I >> 16) & 0xFF)]) - s[512 + ((I >> 8) & 0xFF)]) + s[768 + (I & 0xFF)];
        }
        private static uint F2(uint d, uint km, int kr)
        {
            var s = Client110CipherTables.Cast5S;
            uint I = BitOperations.RotateLeft(km ^ d, kr);
            return ((s[I >> 24] - s[256 + ((I >> 16) & 0xFF)]) + s[512 + ((I >> 8) & 0xFF)]) ^ s[768 + (I & 0xFF)];
        }
        private static uint F3(uint d, uint km, int kr)
        {
            var s = Client110CipherTables.Cast5S;
            uint I = BitOperations.RotateLeft(km - d, kr);
            return ((s[I >> 24] + s[256 + ((I >> 16) & 0xFF)]) ^ s[512 + ((I >> 8) & 0xFF)]) - s[768 + (I & 0xFF)];
        }

        public void EncryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int off = 0; off < input.Length; off += 8)
            {
                uint l = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off, 4));
                uint r = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off + 4, 4));
                for (int i = 0; i < 16; i++)
                {
                    uint f = (i % 3) switch { 0 => F1(r, _km[i], _kr[i]), 1 => F2(r, _km[i], _kr[i]), _ => F3(r, _km[i], _kr[i]) };
                    uint t = l ^ f;
                    l = r;
                    r = t;
                }
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off, 4), r);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off + 4, 4), l);
            }
        }

        public void DecryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int off = 0; off < input.Length; off += 8)
            {
                uint l = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off, 4));
                uint r = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off + 4, 4));
                for (int i = 15; i >= 0; i--)
                {
                    uint f = (i % 3) switch { 0 => F1(r, _km[i], _kr[i]), 1 => F2(r, _km[i], _kr[i]), _ => F3(r, _km[i], _kr[i]) };
                    uint t = l ^ f;
                    l = r;
                    r = t;
                }
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off, 4), r);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off + 4, 4), l);
            }
        }
    }

    // Slot 2: 110CN custom 1-byte subkey RC6-20 (uses first 32 bytes of 60-byte slot key, S is byte[44])
    private sealed class CustomByteKeyRc6Slot : IBlockSlot
    {
        private readonly byte[] _s = new byte[44];

        public CustomByteKeyRc6Slot(ReadOnlySpan<byte> key)
        {
            Span<uint> l = stackalloc uint[8];
            for (int i = 0; i < 8; i++)
                l[i] = BinaryPrimitives.ReadUInt32LittleEndian(key.Slice(i * 4, 4));

            _s[0] = 0x63;
            for (int i = 1; i < 44; i++)
                _s[i] = unchecked((byte)(_s[i - 1] - 0x47));

            uint a = 0, b = 0;
            int idxI = 0, idxJ = 0;
            for (int step = 0; step < 3 * 44; step++)
            {
                uint t = BitOperations.RotateLeft(_s[idxI] + a + b, 3);
                _s[idxI] = (byte)t;
                a = _s[idxI];
                b = l[idxJ] = BitOperations.RotateLeft(l[idxJ] + a + b, (int)((a + b) & 31));
                idxI = (idxI + 1) % 44;
                idxJ = (idxJ + 1) & 7;
            }
        }

        public void EncryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int off = 0; off < input.Length; off += 16)
            {
                uint a = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(off, 4));
                uint b = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(off + 4, 4)) + _s[0];
                uint c = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(off + 8, 4));
                uint d = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(off + 12, 4)) + _s[1];
                for (int r = 1; r <= 20; r++)
                {
                    uint t = BitOperations.RotateLeft(b * (2 * b + 1), 5);
                    uint u = BitOperations.RotateLeft(d * (2 * d + 1), 5);
                    a = BitOperations.RotateLeft(a ^ t, (int)(u & 31)) + _s[2 * r];
                    c = BitOperations.RotateLeft(c ^ u, (int)(t & 31)) + _s[2 * r + 1];
                    (a, b, c, d) = (b, c, d, a);
                }
                a += _s[42];
                c += _s[43];
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(off, 4), a);
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(off + 4, 4), b);
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(off + 8, 4), c);
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(off + 12, 4), d);
            }
        }

        public void DecryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int off = 0; off < input.Length; off += 16)
            {
                uint a = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(off, 4)) - _s[42];
                uint b = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(off + 4, 4));
                uint c = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(off + 8, 4)) - _s[43];
                uint d = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(off + 12, 4));
                for (int r = 20; r >= 1; r--)
                {
                    (a, b, c, d) = (d, a, b, c);
                    uint u = BitOperations.RotateLeft(d * (2 * d + 1), 5);
                    uint t = BitOperations.RotateLeft(b * (2 * b + 1), 5);
                    c = BitOperations.RotateRight(c - _s[2 * r + 1], (int)(t & 31)) ^ u;
                    a = BitOperations.RotateRight(a - _s[2 * r], (int)(u & 31)) ^ t;
                }
                d -= _s[1];
                b -= _s[0];
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(off, 4), a);
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(off + 4, 4), b);
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(off + 8, 4), c);
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(off + 12, 4), d);
            }
        }
    }

    // Slot 3: Standard Twofish-256 (16 rounds, Little-Endian)
    private sealed class Twofish256Slot : IBlockSlot
    {
        private static readonly byte[] Q0 = BuildQ(
            [0x8, 0x1, 0x7, 0xD, 0x6, 0xF, 0x3, 0x2, 0x0, 0xB, 0x5, 0x9, 0xE, 0xC, 0xA, 0x4],
            [0xE, 0xC, 0xB, 0x8, 0x1, 0x2, 0x3, 0x5, 0xF, 0x4, 0xA, 0x6, 0x7, 0x0, 0x9, 0xD],
            [0xB, 0xA, 0x5, 0xE, 0x6, 0xD, 0x9, 0x0, 0xC, 0x8, 0xF, 0x3, 0x2, 0x4, 0x7, 0x1],
            [0xD, 0x7, 0xF, 0x4, 0x1, 0x2, 0x6, 0xE, 0x9, 0xB, 0x3, 0x0, 0x8, 0x5, 0xC, 0xA]);

        private static readonly byte[] Q1 = BuildQ(
            [0x2, 0x8, 0xB, 0xD, 0xF, 0x7, 0x6, 0xE, 0x3, 0x1, 0x9, 0x4, 0x0, 0xA, 0xC, 0x5],
            [0x1, 0xE, 0x2, 0xB, 0x4, 0xC, 0x3, 0x7, 0x6, 0xD, 0xA, 0x5, 0xF, 0x9, 0x0, 0x8],
            [0x4, 0xC, 0x7, 0x5, 0x1, 0x6, 0x9, 0xA, 0x0, 0xE, 0xD, 0x8, 0x2, 0xB, 0x3, 0xF],
            [0xB, 0x9, 0x5, 0x1, 0xC, 0x3, 0xD, 0xE, 0x6, 0x4, 0x7, 0xF, 0x2, 0x0, 0x8, 0xA]);

        private static readonly byte[,] RsMatrix =
        {
            { 0x01, 0xA4, 0x55, 0x87, 0x5A, 0x58, 0xDB, 0x9E },
            { 0xA4, 0x56, 0x82, 0xF3, 0x1E, 0xC6, 0x68, 0xE5 },
            { 0x02, 0xA1, 0xFC, 0xC1, 0x47, 0xAE, 0x3D, 0x19 },
            { 0xA4, 0x55, 0x87, 0x5A, 0x58, 0xDB, 0x9E, 0x03 }
        };

        private static readonly uint[,] Mds = BuildMds();

        private readonly uint[] _k = new uint[40];
        private readonly uint[] _s0 = new uint[256];
        private readonly uint[] _s1 = new uint[256];
        private readonly uint[] _s2 = new uint[256];
        private readonly uint[] _s3 = new uint[256];

        public Twofish256Slot(ReadOnlySpan<byte> key)
        {
            uint[] me = new uint[4];
            uint[] mo = new uint[4];
            uint[] sKey = new uint[4];

            for (int i = 0; i < 4; i++)
            {
                me[i] = BinaryPrimitives.ReadUInt32LittleEndian(key.Slice(i * 8, 4));
                mo[i] = BinaryPrimitives.ReadUInt32LittleEndian(key.Slice(i * 8 + 4, 4));
                sKey[3 - i] = RsEncode(key.Slice(i * 8, 8));
            }

            const uint rho = 0x01010101u;
            for (int i = 0; i < 20; i++)
            {
                uint a = H((uint)(2 * i) * rho, me);
                uint b = BitOperations.RotateLeft(H((uint)(2 * i + 1) * rho, mo), 8);
                _k[2 * i] = a + b;
                _k[2 * i + 1] = BitOperations.RotateLeft(a + 2 * b, 9);
            }

            byte[] sb = new byte[16];
            for (int i = 0; i < 4; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(i * 4, 4), sKey[i]);

            for (int x = 0; x < 256; x++)
            {
                byte y0 = (byte)(Q0[(byte)(Q0[(byte)(Q1[(byte)(Q1[x] ^ sb[12])] ^ sb[8])] ^ sb[4])] ^ sb[0]);
                byte y1 = (byte)(Q0[(byte)(Q1[(byte)(Q1[(byte)(Q0[x] ^ sb[13])] ^ sb[9])] ^ sb[5])] ^ sb[1]);
                byte y2 = (byte)(Q1[(byte)(Q0[(byte)(Q0[(byte)(Q0[x] ^ sb[14])] ^ sb[10])] ^ sb[6])] ^ sb[2]);
                byte y3 = (byte)(Q1[(byte)(Q1[(byte)(Q0[(byte)(Q1[x] ^ sb[15])] ^ sb[11])] ^ sb[7])] ^ sb[3]);
                _s0[x] = Mds[0, Q1[y0]];
                _s1[x] = Mds[1, Q0[y1]];
                _s2[x] = Mds[2, Q1[y2]];
                _s3[x] = Mds[3, Q0[y3]];
            }
        }

        private static byte[] BuildQ(byte[] t0, byte[] t1, byte[] t2, byte[] t3)
        {
            var q = new byte[256];
            for (int x = 0; x < 256; x++)
            {
                int a0 = x >> 4, b0 = x & 0xF;
                int a1 = a0 ^ b0;
                int b1 = a0 ^ ((b0 >> 1) | ((b0 << 3) & 0xF)) ^ ((8 * a0) & 0xF);
                int a2 = t0[a1], b2 = t1[b1];
                int a3 = a2 ^ b2;
                int b3 = a2 ^ ((b2 >> 1) | ((b2 << 3) & 0xF)) ^ ((8 * a2) & 0xF);
                int a4 = t2[a3], b4 = t3[b3];
                q[x] = (byte)((b4 << 4) | a4);
            }
            return q;
        }

        private static byte GfMul(byte a, byte b, int poly)
        {
            int res = 0, aa = a, bb = b;
            for (int i = 0; i < 8; i++)
            {
                if ((bb & 1) != 0) res ^= aa;
                bool hi = (aa & 0x80) != 0;
                aa <<= 1;
                if (hi) aa ^= poly;
                bb >>= 1;
            }
            return (byte)res;
        }

        private static uint RsEncode(ReadOnlySpan<byte> m)
        {
            Span<byte> r = stackalloc byte[4];
            for (int row = 0; row < 4; row++)
            {
                byte acc = 0;
                for (int col = 0; col < 8; col++)
                    acc ^= GfMul(RsMatrix[row, col], m[col], 0x14D);
                r[row] = acc;
            }
            return BinaryPrimitives.ReadUInt32LittleEndian(r);
        }

        private static uint[,] BuildMds()
        {
            byte[,] mat =
            {
                { 0x01, 0xEF, 0x5B, 0x5B },
                { 0x5B, 0xEF, 0xEF, 0x01 },
                { 0xEF, 0x5B, 0x01, 0xEF },
                { 0xEF, 0x01, 0xEF, 0x5B }
            };
            var mds = new uint[4, 256];
            for (int col = 0; col < 4; col++)
            {
                for (int x = 0; x < 256; x++)
                {
                    byte b0 = GfMul(mat[0, col], (byte)x, 0x169);
                    byte b1 = GfMul(mat[1, col], (byte)x, 0x169);
                    byte b2 = GfMul(mat[2, col], (byte)x, 0x169);
                    byte b3 = GfMul(mat[3, col], (byte)x, 0x169);
                    mds[col, x] = (uint)(b0 | (b1 << 8) | (b2 << 16) | (b3 << 24));
                }
            }
            return mds;
        }

        private static uint H(uint x, uint[] l)
        {
            byte y0 = (byte)x, y1 = (byte)(x >> 8), y2 = (byte)(x >> 16), y3 = (byte)(x >> 24);
            y0 = (byte)(Q1[y0] ^ (byte)l[3]);
            y1 = (byte)(Q0[y1] ^ (byte)(l[3] >> 8));
            y2 = (byte)(Q0[y2] ^ (byte)(l[3] >> 16));
            y3 = (byte)(Q1[y3] ^ (byte)(l[3] >> 24));
            y0 = (byte)(Q1[y0] ^ (byte)l[2]);
            y1 = (byte)(Q1[y1] ^ (byte)(l[2] >> 8));
            y2 = (byte)(Q0[y2] ^ (byte)(l[2] >> 16));
            y3 = (byte)(Q0[y3] ^ (byte)(l[2] >> 24));
            y0 = Q1[(byte)(Q0[(byte)(Q0[y0] ^ (byte)l[1])] ^ (byte)l[0])];
            y1 = Q0[(byte)(Q0[(byte)(Q1[y1] ^ (byte)(l[1] >> 8))] ^ (byte)(l[0] >> 8))];
            y2 = Q1[(byte)(Q1[(byte)(Q0[y2] ^ (byte)(l[1] >> 16))] ^ (byte)(l[0] >> 16))];
            y3 = Q0[(byte)(Q1[(byte)(Q1[y3] ^ (byte)(l[1] >> 24))] ^ (byte)(l[0] >> 24))];
            return Mds[0, y0] ^ Mds[1, y1] ^ Mds[2, y2] ^ Mds[3, y3];
        }

        private uint G(uint x) => _s0[x & 0xFF] ^ _s1[(x >> 8) & 0xFF] ^ _s2[(x >> 16) & 0xFF] ^ _s3[x >> 24];

        public void EncryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int off = 0; off < input.Length; off += 16)
            {
                uint r0 = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(off, 4)) ^ _k[0];
                uint r1 = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(off + 4, 4)) ^ _k[1];
                uint r2 = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(off + 8, 4)) ^ _k[2];
                uint r3 = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(off + 12, 4)) ^ _k[3];
                for (int r = 0; r < 16; r++)
                {
                    uint t0 = G(r0);
                    uint t1 = G(BitOperations.RotateLeft(r1, 8));
                    uint f0 = t0 + t1 + _k[2 * r + 8];
                    uint f1 = t0 + 2 * t1 + _k[2 * r + 9];
                    uint nr2 = BitOperations.RotateRight(r2 ^ f0, 1);
                    uint nr3 = BitOperations.RotateLeft(r3, 1) ^ f1;
                    r2 = r0; r3 = r1; r0 = nr2; r1 = nr3;
                }
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(off, 4), r2 ^ _k[4]);
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(off + 4, 4), r3 ^ _k[5]);
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(off + 8, 4), r0 ^ _k[6]);
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(off + 12, 4), r1 ^ _k[7]);
            }
        }

        public void DecryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int off = 0; off < input.Length; off += 16)
            {
                uint r2 = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(off, 4)) ^ _k[4];
                uint r3 = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(off + 4, 4)) ^ _k[5];
                uint r0 = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(off + 8, 4)) ^ _k[6];
                uint r1 = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(off + 12, 4)) ^ _k[7];
                for (int r = 15; r >= 0; r--)
                {
                    uint pr0 = r2, pr1 = r3;
                    uint t0 = G(pr0);
                    uint t1 = G(BitOperations.RotateLeft(pr1, 8));
                    uint f0 = t0 + t1 + _k[2 * r + 8];
                    uint f1 = t0 + 2 * t1 + _k[2 * r + 9];
                    r2 = BitOperations.RotateLeft(r0, 1) ^ f0;
                    r3 = BitOperations.RotateRight(r1 ^ f1, 1);
                    r0 = pr0; r1 = pr1;
                }
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(off, 4), r0 ^ _k[0]);
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(off + 4, 4), r1 ^ _k[1]);
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(off + 8, 4), r2 ^ _k[2]);
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(off + 12, 4), r3 ^ _k[3]);
            }
        }
    }

    // Slot 4: Standard AES-128-ECB
    private sealed class Aes128EcbSlot : IBlockSlot, IDisposable
    {
        private readonly Aes _aes;
        public Aes128EcbSlot(ReadOnlySpan<byte> key)
        {
            _aes = Aes.Create();
            _aes.Key = key.ToArray();
        }
        public void EncryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
            => _aes.EncryptEcb(input, output, PaddingMode.None);
        public void DecryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
            => _aes.DecryptEcb(input, output, PaddingMode.None);
        public void Dispose() => _aes.Dispose();
    }

    // Slot 5: NIST Skipjack (32 rounds, Big-Endian)
    private sealed class SkipjackSlot : IBlockSlot
    {
        private readonly byte[] _k;
        public SkipjackSlot(ReadOnlySpan<byte> key) => _k = key.ToArray();

        private ushort G(ushort w, int step)
        {
            var f = Client110CipherTables.SkipjackF;
            byte g1 = (byte)(w >> 8), g2 = (byte)w;
            int idx = (4 * step) % 10;
            byte g3 = (byte)(f[g2 ^ _k[idx]] ^ g1);
            byte g4 = (byte)(f[g3 ^ _k[(idx + 1) % 10]] ^ g2);
            byte g5 = (byte)(f[g4 ^ _k[(idx + 2) % 10]] ^ g3);
            byte g6 = (byte)(f[g5 ^ _k[(idx + 3) % 10]] ^ g4);
            return (ushort)((g5 << 8) | g6);
        }

        private ushort GInv(ushort w, int step)
        {
            var f = Client110CipherTables.SkipjackF;
            byte g5 = (byte)(w >> 8), g6 = (byte)w;
            int idx = (4 * step) % 10;
            byte g4 = (byte)(f[g5 ^ _k[(idx + 3) % 10]] ^ g6);
            byte g3 = (byte)(f[g4 ^ _k[(idx + 2) % 10]] ^ g5);
            byte g2 = (byte)(f[g3 ^ _k[(idx + 1) % 10]] ^ g4);
            byte g1 = (byte)(f[g2 ^ _k[idx]] ^ g3);
            return (ushort)((g1 << 8) | g2);
        }

        public void EncryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int off = 0; off < input.Length; off += 8)
            {
                ushort w1 = BinaryPrimitives.ReadUInt16BigEndian(input.Slice(off, 2));
                ushort w2 = BinaryPrimitives.ReadUInt16BigEndian(input.Slice(off + 2, 2));
                ushort w3 = BinaryPrimitives.ReadUInt16BigEndian(input.Slice(off + 4, 2));
                ushort w4 = BinaryPrimitives.ReadUInt16BigEndian(input.Slice(off + 6, 2));
                for (int r = 0; r < 32; r++)
                {
                    ushort counter = (ushort)(r + 1);
                    if (r < 8 || (r >= 16 && r < 24))
                    {
                        ushort gw = G(w1, r);
                        ushort nw1 = (ushort)(gw ^ w4 ^ counter);
                        w4 = w3; w3 = w2; w2 = gw; w1 = nw1;
                    }
                    else
                    {
                        ushort gw = G(w1, r);
                        ushort nw2 = gw;
                        ushort nw3 = (ushort)(w1 ^ w2 ^ counter);
                        w1 = w4; w4 = w3; w3 = nw3; w2 = nw2;
                    }
                }
                BinaryPrimitives.WriteUInt16BigEndian(output.Slice(off, 2), w1);
                BinaryPrimitives.WriteUInt16BigEndian(output.Slice(off + 2, 2), w2);
                BinaryPrimitives.WriteUInt16BigEndian(output.Slice(off + 4, 2), w3);
                BinaryPrimitives.WriteUInt16BigEndian(output.Slice(off + 6, 2), w4);
            }
        }

        public void DecryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int off = 0; off < input.Length; off += 8)
            {
                ushort w1 = BinaryPrimitives.ReadUInt16BigEndian(input.Slice(off, 2));
                ushort w2 = BinaryPrimitives.ReadUInt16BigEndian(input.Slice(off + 2, 2));
                ushort w3 = BinaryPrimitives.ReadUInt16BigEndian(input.Slice(off + 4, 2));
                ushort w4 = BinaryPrimitives.ReadUInt16BigEndian(input.Slice(off + 6, 2));
                for (int r = 31; r >= 0; r--)
                {
                    ushort counter = (ushort)(r + 1);
                    if (r < 8 || (r >= 16 && r < 24))
                    {
                        ushort oldW1 = GInv(w2, r);
                        ushort oldW4 = (ushort)(w1 ^ w2 ^ counter);
                        w1 = oldW1; w2 = w3; w3 = w4; w4 = oldW4;
                    }
                    else
                    {
                        ushort oldW1 = GInv(w2, r);
                        ushort oldW2 = (ushort)(oldW1 ^ w3 ^ counter);
                        ushort oldW3 = w4;
                        ushort oldW4 = w1;
                        w1 = oldW1; w2 = oldW2; w3 = oldW3; w4 = oldW4;
                    }
                }
                BinaryPrimitives.WriteUInt16BigEndian(output.Slice(off, 2), w1);
                BinaryPrimitives.WriteUInt16BigEndian(output.Slice(off + 2, 2), w2);
                BinaryPrimitives.WriteUInt16BigEndian(output.Slice(off + 4, 2), w3);
                BinaryPrimitives.WriteUInt16BigEndian(output.Slice(off + 6, 2), w4);
            }
        }
    }

    // Slot 6: 3GPP TS 35.202 KASUMI (8 rounds, Big-Endian)
    private sealed class KasumiSlot : IBlockSlot
    {
        private static readonly ushort[] C = [0x0123, 0x4567, 0x89AB, 0xCDEF, 0xFEDC, 0xBA98, 0x7654, 0x3210];
        private readonly ushort[] _kl1 = new ushort[8], _kl2 = new ushort[8];
        private readonly ushort[] _ko1 = new ushort[8], _ko2 = new ushort[8], _ko3 = new ushort[8];
        private readonly ushort[] _ki1 = new ushort[8], _ki2 = new ushort[8], _ki3 = new ushort[8];

        private static ushort Rol16(ushort v, int n) => (ushort)((v << n) | (v >> (16 - n)));

        public KasumiSlot(ReadOnlySpan<byte> key)
        {
            Span<ushort> k = stackalloc ushort[8];
            Span<ushort> kp = stackalloc ushort[8];
            for (int i = 0; i < 8; i++)
            {
                k[i] = BinaryPrimitives.ReadUInt16BigEndian(key.Slice(i * 2, 2));
                kp[i] = (ushort)(k[i] ^ C[i]);
            }
            for (int i = 0; i < 8; i++)
            {
                _kl1[i] = Rol16(k[i], 1);
                _kl2[i] = kp[(i + 2) & 7];
                _ko1[i] = Rol16(k[(i + 1) & 7], 5);
                _ko2[i] = Rol16(k[(i + 5) & 7], 8);
                _ko3[i] = Rol16(k[(i + 6) & 7], 13);
                _ki1[i] = kp[(i + 4) & 7];
                _ki2[i] = kp[(i + 3) & 7];
                _ki3[i] = kp[(i + 7) & 7];
            }
        }

        private static ushort Fi(ushort input, ushort ki)
        {
            var s7 = Client110CipherTables.KasumiS7;
            var s9 = Client110CipherTables.KasumiS9;
            ushort l = (ushort)(input >> 7);
            ushort r = (ushort)(input & 0x7F);
            l = (ushort)(s9[l] ^ r);
            r = (ushort)(s7[r] ^ (l & 0x7F));
            l ^= (ushort)(ki & 0x1FF);
            r ^= (ushort)(ki >> 9);
            l = (ushort)(s9[l] ^ r);
            r = (ushort)(s7[r] ^ (l & 0x7F));
            return (ushort)((r << 9) | l);
        }

        private uint Fl(uint x, int i)
        {
            ushort l = (ushort)(x >> 16), r = (ushort)x;
            r ^= Rol16((ushort)(l & _kl1[i]), 1);
            l ^= Rol16((ushort)(r | _kl2[i]), 1);
            return ((uint)l << 16) | r;
        }

        private uint Fo(uint x, int i)
        {
            ushort l = (ushort)(x >> 16), r = (ushort)x;
            l = (ushort)(Fi((ushort)(l ^ _ko1[i]), _ki1[i]) ^ r);
            r = (ushort)(Fi((ushort)(r ^ _ko2[i]), _ki2[i]) ^ l);
            l = (ushort)(Fi((ushort)(l ^ _ko3[i]), _ki3[i]) ^ r);
            return ((uint)r << 16) | l;
        }

        private uint F(uint x, int i) => (i & 1) == 0 ? Fo(Fl(x, i), i) : Fl(Fo(x, i), i);

        public void EncryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int off = 0; off < input.Length; off += 8)
            {
                uint l = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off, 4));
                uint r = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off + 4, 4));
                for (int i = 0; i < 8; i++)
                {
                    uint t = r ^ F(l, i);
                    r = l;
                    l = t;
                }
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off, 4), l);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off + 4, 4), r);
            }
        }

        public void DecryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int off = 0; off < input.Length; off += 8)
            {
                uint l = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off, 4));
                uint r = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off + 4, 4));
                for (int i = 7; i >= 0; i--)
                {
                    uint t = l ^ F(r, i);
                    l = r;
                    r = t;
                }
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off, 4), l);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off + 4, 4), r);
            }
        }
    }

    // Slot 7: 110CN half-initialized Blowfish-ECB (Big-Endian)
    // Native DNF.exe @ 0x595b570..0x595b5e6 updates only P[0..9] (i < 9; i += 2)
    // and S[box][0..127] (j < 128; j += 2), leaving P[10..17] and S[box][128..255] untouched.
    private sealed class HalfInitBlowfishSlot : IBlockSlot
    {
        private readonly uint[] _p = (uint[])Client110CipherTables.BlowfishP.Clone();
        private readonly uint[] _s = (uint[])Client110CipherTables.BlowfishS.Clone();

        public HalfInitBlowfishSlot(ReadOnlySpan<byte> key)
        {
            int kPos = 0;
            for (int i = 0; i < 18; i++)
            {
                uint w = 0;
                for (int b = 0; b < 4; b++)
                {
                    w = (w << 8) | key[kPos];
                    kPos++;
                    if (kPos == key.Length) kPos = 0;
                }
                _p[i] ^= w;
            }

            uint dl = 0, dr = 0;
            for (int i = 0; i < 9; i += 2)
            {
                EncryptPair(ref dl, ref dr);
                _p[i] = dl;
                _p[i + 1] = dr;
            }
            for (int box = 0; box < 4; box++)
            {
                int baseIdx = box * 256;
                for (int j = 0; j < 128; j += 2)
                {
                    EncryptPair(ref dl, ref dr);
                    _s[baseIdx + j] = dl;
                    _s[baseIdx + j + 1] = dr;
                }
            }
        }

        private uint F(uint x)
            => ((_s[x >> 24] + _s[256 + ((x >> 16) & 0xFF)]) ^ _s[512 + ((x >> 8) & 0xFF)]) + _s[768 + (x & 0xFF)];

        private void EncryptPair(ref uint xl, ref uint xr)
        {
            uint l = xl, r = xr;
            for (int i = 0; i < 16; i += 2)
            {
                l ^= _p[i];
                r ^= F(l);
                r ^= _p[i + 1];
                l ^= F(r);
            }
            l ^= _p[16];
            r ^= _p[17];
            xl = r;
            xr = l;
        }

        private void DecryptPair(ref uint xl, ref uint xr)
        {
            uint l = xl, r = xr;
            for (int i = 16; i > 0; i -= 2)
            {
                l ^= _p[i + 1];
                r ^= F(l);
                r ^= _p[i];
                l ^= F(r);
            }
            l ^= _p[1];
            r ^= _p[0];
            xl = r;
            xr = l;
        }

        public void EncryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int off = 0; off < input.Length; off += 8)
            {
                uint l = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off, 4));
                uint r = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off + 4, 4));
                EncryptPair(ref l, ref r);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off, 4), l);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off + 4, 4), r);
            }
        }

        public void DecryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int off = 0; off < input.Length; off += 8)
            {
                uint l = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off, 4));
                uint r = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off + 4, 4));
                DecryptPair(ref l, ref r);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off, 4), l);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off + 4, 4), r);
            }
        }
    }

    // Slot 8: LibTomCrypt XTEA-32 (Little-Endian)
    private sealed class LittleEndianXteaSlot : IBlockSlot
    {
        private readonly uint[] _k = new uint[4];
        public LittleEndianXteaSlot(ReadOnlySpan<byte> key)
        {
            for (int i = 0; i < 4; i++)
                _k[i] = BinaryPrimitives.ReadUInt32LittleEndian(key.Slice(i * 4, 4));
        }

        public void EncryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int off = 0; off < input.Length; off += 8)
            {
                uint y = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(off, 4));
                uint z = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(off + 4, 4));
                uint sum = 0;
                for (int r = 0; r < 32; r++)
                {
                    y += (((z << 4) ^ (z >> 5)) + z) ^ (sum + _k[sum & 3]);
                    sum += 0x9E3779B9u;
                    z += (((y << 4) ^ (y >> 5)) + y) ^ (sum + _k[(sum >> 11) & 3]);
                }
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(off, 4), y);
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(off + 4, 4), z);
            }
        }

        public void DecryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int off = 0; off < input.Length; off += 8)
            {
                uint y = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(off, 4));
                uint z = BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(off + 4, 4));
                uint sum = 0xC6EF3720u;
                for (int r = 0; r < 32; r++)
                {
                    z -= (((y << 4) ^ (y >> 5)) + y) ^ (sum + _k[(sum >> 11) & 3]);
                    sum -= 0x9E3779B9u;
                    y -= (((z << 4) ^ (z >> 5)) + z) ^ (sum + _k[sum & 3]);
                }
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(off, 4), y);
                BinaryPrimitives.WriteUInt32LittleEndian(output.Slice(off + 4, 4), z);
            }
        }
    }

    // Slot 9: LibTomCrypt Tweaked Anubis (128-bit key, 12 rounds, Big-Endian)
    private sealed class TweakedAnubisSlot : IBlockSlot
    {
        private const int Rounds = 12;
        private static readonly uint[] T0, T1, T2, T3, T4, T5;
        private static readonly uint[] Rc;

        static TweakedAnubisSlot()
        {
            var s = Client110CipherTables.AnubisS;
            T0 = new uint[256]; T1 = new uint[256]; T2 = new uint[256]; T3 = new uint[256];
            T4 = new uint[256]; T5 = new uint[256];
            for (int x = 0; x < 256; x++)
            {
                byte sx = s[x];
                byte sx2 = GfMul(sx, 2);
                byte sx4 = GfMul(sx, 4);
                byte sx6 = (byte)(sx2 ^ sx4);
                byte sx8 = GfMul(sx4, 2);
                T0[x] = ((uint)sx << 24) | ((uint)sx2 << 16) | ((uint)sx4 << 8) | sx6;
                T1[x] = ((uint)sx2 << 24) | ((uint)sx << 16) | ((uint)sx6 << 8) | sx4;
                T2[x] = ((uint)sx4 << 24) | ((uint)sx6 << 16) | ((uint)sx << 8) | sx2;
                T3[x] = ((uint)sx6 << 24) | ((uint)sx4 << 16) | ((uint)sx2 << 8) | sx;
                T4[x] = ((uint)sx << 24) | ((uint)sx << 16) | ((uint)sx << 8) | sx;
                // Key extraction omega row: [1, 2, 6, 8] in GF(2^8)/0x11d (N=4)
                T5[x] = ((uint)sx << 24) | ((uint)sx2 << 16) | ((uint)sx6 << 8) | sx8;
            }
            Rc = new uint[Rounds + 1];
            for (int r = 1; r <= Rounds; r++)
            {
                int i = 4 * (r - 1);
                Rc[r] = ((uint)s[i] << 24) | ((uint)s[i + 1] << 16) | ((uint)s[i + 2] << 8) | s[i + 3];
            }
        }

        private static byte GfMul(byte a, byte b)
        {
            int res = 0, aa = a, bb = b;
            for (int i = 0; i < 8; i++)
            {
                if ((bb & 1) != 0) res ^= aa;
                bool hi = (aa & 0x80) != 0;
                aa <<= 1;
                if (hi) aa ^= 0x11D;
                bb >>= 1;
            }
            return (byte)res;
        }

        private readonly uint[,] _ek = new uint[Rounds + 1, 4];
        private readonly uint[,] _dk = new uint[Rounds + 1, 4];

        public TweakedAnubisSlot(ReadOnlySpan<byte> key)
        {
            Span<uint> kappa = stackalloc uint[4];
            Span<uint> inter = stackalloc uint[4];
            for (int i = 0; i < 4; i++)
                kappa[i] = BinaryPrimitives.ReadUInt32BigEndian(key.Slice(i * 4, 4));

            for (int r = 0; r <= Rounds; r++)
            {
                // Key extraction (omega + gamma)
                for (int i = 0; i < 4; i++)
                {
                    uint v = kappa[3];
                    uint k0 = T4[(v >> (24 - 8 * i)) & 0xFF];
                    for (int m = 2; m >= 0; m--)
                    {
                        uint vm = kappa[m];
                        uint c = T4[(vm >> (24 - 8 * i)) & 0xFF];
                        // Multiply each byte of k0 by [1, 2, 6, 8] -> omega[m][j] = v_j^m where v = (1, 2, 6, 8)
                        k0 = MulColumns(k0) ^ c;
                    }
                    _ek[r, i] = k0;
                }
                if (r < Rounds)
                {
                    // Key evolution: theta(pi(gamma(kappa))) ^ rc[r+1]
                    for (int i = 0; i < 4; i++)
                        inter[i] = T0[(kappa[i] >> 24) & 0xFF]
                                 ^ T1[(kappa[(i + 3) & 3] >> 16) & 0xFF]
                                 ^ T2[(kappa[(i + 2) & 3] >> 8) & 0xFF]
                                 ^ T3[kappa[(i + 1) & 3] & 0xFF];
                    kappa[0] = inter[0] ^ Rc[r + 1];
                    kappa[1] = inter[1];
                    kappa[2] = inter[2];
                    kappa[3] = inter[3];
                }
            }

            // Decryption round keys: reverse order, apply theta to intermediate rounds
            for (int i = 0; i < 4; i++)
            {
                _dk[0, i] = _ek[Rounds, i];
                _dk[Rounds, i] = _ek[0, i];
            }
            for (int r = 1; r < Rounds; r++)
            {
                for (int i = 0; i < 4; i++)
                {
                    uint v = _ek[Rounds - r, i];
                    // Theta without S-box (use S[v] since S is involution: T[S[b]] applies MDS to b)
                    var s = Client110CipherTables.AnubisS;
                    _dk[r, i] = T0[s[(v >> 24) & 0xFF]]
                              ^ T1[s[(v >> 16) & 0xFF]]
                              ^ T2[s[(v >> 8) & 0xFF]]
                              ^ T3[s[v & 0xFF]];
                }
            }
        }

        private static uint MulColumns(uint w)
        {
            byte b0 = (byte)(w >> 24);
            byte b1 = GfMul((byte)(w >> 16), 2);
            byte b2 = GfMul((byte)(w >> 8), 6);
            byte b3 = GfMul((byte)w, 8);
            return ((uint)b0 << 24) | ((uint)b1 << 16) | ((uint)b2 << 8) | b3;
        }

        private static void Crypt(ReadOnlySpan<byte> input, Span<byte> output, uint[,] rk)
        {
            var s = Client110CipherTables.AnubisS;
            for (int off = 0; off < input.Length; off += 16)
            {
                uint s0 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off, 4)) ^ rk[0, 0];
                uint s1 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off + 4, 4)) ^ rk[0, 1];
                uint s2 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off + 8, 4)) ^ rk[0, 2];
                uint s3 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off + 12, 4)) ^ rk[0, 3];

                for (int r = 1; r < Rounds; r++)
                {
                    uint t0 = T0[s0 >> 24] ^ T1[(s1 >> 24) & 0xFF] ^ T2[(s2 >> 24) & 0xFF] ^ T3[(s3 >> 24) & 0xFF] ^ rk[r, 0];
                    uint t1 = T0[(s0 >> 16) & 0xFF] ^ T1[(s1 >> 16) & 0xFF] ^ T2[(s2 >> 16) & 0xFF] ^ T3[(s3 >> 16) & 0xFF] ^ rk[r, 1];
                    uint t2 = T0[(s0 >> 8) & 0xFF] ^ T1[(s1 >> 8) & 0xFF] ^ T2[(s2 >> 8) & 0xFF] ^ T3[(s3 >> 8) & 0xFF] ^ rk[r, 2];
                    uint t3 = T0[s0 & 0xFF] ^ T1[s1 & 0xFF] ^ T2[s2 & 0xFF] ^ T3[s3 & 0xFF] ^ rk[r, 3];
                    s0 = t0; s1 = t1; s2 = t2; s3 = t3;
                }

                uint o0 = (((uint)s[s0 >> 24] << 24) | ((uint)s[s1 >> 24] << 16) | ((uint)s[s2 >> 24] << 8) | s[s3 >> 24]) ^ rk[Rounds, 0];
                uint o1 = (((uint)s[(s0 >> 16) & 0xFF] << 24) | ((uint)s[(s1 >> 16) & 0xFF] << 16) | ((uint)s[(s2 >> 16) & 0xFF] << 8) | s[(s3 >> 16) & 0xFF]) ^ rk[Rounds, 1];
                uint o2 = (((uint)s[(s0 >> 8) & 0xFF] << 24) | ((uint)s[(s1 >> 8) & 0xFF] << 16) | ((uint)s[(s2 >> 8) & 0xFF] << 8) | s[(s3 >> 8) & 0xFF]) ^ rk[Rounds, 2];
                uint o3 = (((uint)s[s0 & 0xFF] << 24) | ((uint)s[s1 & 0xFF] << 16) | ((uint)s[s2 & 0xFF] << 8) | s[s3 & 0xFF]) ^ rk[Rounds, 3];

                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off, 4), o0);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off + 4, 4), o1);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off + 8, 4), o2);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off + 12, 4), o3);
            }
        }

        public void EncryptEcb(ReadOnlySpan<byte> input, Span<byte> output) => Crypt(input, output, _ek);
        public void DecryptEcb(ReadOnlySpan<byte> input, Span<byte> output) => Crypt(input, output, _dk);
    }

    // Slot 10: XOR-32 using key[4..7]
    private sealed class Xor32Slot : IBlockSlot
    {
        private readonly byte[] _mask = new byte[4];
        public Xor32Slot(ReadOnlySpan<byte> key) => key.Slice(4, 4).CopyTo(_mask);

        public void EncryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int i = 0; i < input.Length; i++)
                output[i] = (byte)(input[i] ^ _mask[i & 3]);
        }

        public void DecryptEcb(ReadOnlySpan<byte> input, Span<byte> output) => EncryptEcb(input, output);
    }

    // Slot 11: Standard Khazad (8 rounds, Big-Endian)
    private sealed class KhazadSlot : IBlockSlot
    {
        private const int Rounds = 8;
        private static readonly ulong[,] T = BuildT();
        private static readonly ulong[] C = BuildC();

        private static byte GfMul(byte a, byte b)
        {
            int res = 0, aa = a, bb = b;
            for (int i = 0; i < 8; i++)
            {
                if ((bb & 1) != 0) res ^= aa;
                bool hi = (aa & 0x80) != 0;
                aa <<= 1;
                if (hi) aa ^= 0x11D;
                bb >>= 1;
            }
            return (byte)res;
        }

        private static ulong[,] BuildT()
        {
            byte[] h = [0x01, 0x03, 0x04, 0x05, 0x06, 0x08, 0x0B, 0x07];
            var s = Client110CipherTables.KhazadS;
            var t = new ulong[8, 256];
            for (int row = 0; row < 8; row++)
            {
                for (int x = 0; x < 256; x++)
                {
                    byte sx = s[x];
                    ulong acc = 0;
                    for (int col = 0; col < 8; col++)
                        acc = (acc << 8) | GfMul(sx, h[row ^ col]);
                    t[row, x] = acc;
                }
            }
            return t;
        }

        private static ulong[] BuildC()
        {
            var s = Client110CipherTables.KhazadS;
            var c = new ulong[Rounds + 1];
            for (int r = 0; r <= Rounds; r++)
            {
                ulong v = 0;
                for (int i = 0; i < 8; i++)
                    v = (v << 8) | s[8 * r + i];
                c[r] = v;
            }
            return c;
        }

        private readonly ulong[] _ek = new ulong[Rounds + 1];
        private readonly ulong[] _dk = new ulong[Rounds + 1];

        public KhazadSlot(ReadOnlySpan<byte> key)
        {
            ulong k2 = BinaryPrimitives.ReadUInt64BigEndian(key.Slice(0, 8));
            ulong k1 = BinaryPrimitives.ReadUInt64BigEndian(key.Slice(8, 8));
            for (int r = 0; r <= Rounds; r++)
            {
                ulong kr = RoundOp(k1) ^ C[r] ^ k2;
                _ek[r] = kr;
                k2 = k1;
                k1 = kr;
            }
            _dk[0] = _ek[Rounds];
            _dk[Rounds] = _ek[0];
            var s = Client110CipherTables.KhazadS;
            for (int r = 1; r < Rounds; r++)
            {
                ulong v = _ek[Rounds - r];
                _dk[r] = T[0, s[(v >> 56) & 0xFF]]
                       ^ T[1, s[(v >> 48) & 0xFF]]
                       ^ T[2, s[(v >> 40) & 0xFF]]
                       ^ T[3, s[(v >> 32) & 0xFF]]
                       ^ T[4, s[(v >> 24) & 0xFF]]
                       ^ T[5, s[(v >> 16) & 0xFF]]
                       ^ T[6, s[(v >> 8) & 0xFF]]
                       ^ T[7, s[v & 0xFF]];
            }
        }

        private static ulong RoundOp(ulong x)
            => T[0, (x >> 56) & 0xFF] ^ T[1, (x >> 48) & 0xFF] ^ T[2, (x >> 40) & 0xFF] ^ T[3, (x >> 32) & 0xFF]
             ^ T[4, (x >> 24) & 0xFF] ^ T[5, (x >> 16) & 0xFF] ^ T[6, (x >> 8) & 0xFF] ^ T[7, x & 0xFF];

        private static void Crypt(ReadOnlySpan<byte> input, Span<byte> output, ulong[] rk)
        {
            var s = Client110CipherTables.KhazadS;
            for (int off = 0; off < input.Length; off += 8)
            {
                ulong state = BinaryPrimitives.ReadUInt64BigEndian(input.Slice(off, 8)) ^ rk[0];
                for (int r = 1; r < Rounds; r++)
                    state = RoundOp(state) ^ rk[r];
                ulong finalState = ((ulong)s[(state >> 56) & 0xFF] << 56)
                                 | ((ulong)s[(state >> 48) & 0xFF] << 48)
                                 | ((ulong)s[(state >> 40) & 0xFF] << 40)
                                 | ((ulong)s[(state >> 32) & 0xFF] << 32)
                                 | ((ulong)s[(state >> 24) & 0xFF] << 24)
                                 | ((ulong)s[(state >> 16) & 0xFF] << 16)
                                 | ((ulong)s[(state >> 8) & 0xFF] << 8)
                                 | s[state & 0xFF];
                BinaryPrimitives.WriteUInt64BigEndian(output.Slice(off, 8), finalState ^ rk[Rounds]);
            }
        }

        public void EncryptEcb(ReadOnlySpan<byte> input, Span<byte> output) => Crypt(input, output, _ek);
        public void DecryptEcb(ReadOnlySpan<byte> input, Span<byte> output) => Crypt(input, output, _dk);
    }

    // Slot 12: LibTomCrypt Noekeon (Direct-Key, 16 rounds, Big-Endian)
    private sealed class NoekeonSlot : IBlockSlot
    {
        private static readonly uint[] Rc =
        [
            0x80, 0x1B, 0x36, 0x6C, 0xD8, 0xAB, 0x4D, 0x9A,
            0x2F, 0x5E, 0xBC, 0x63, 0xC6, 0x97, 0x35, 0x6A, 0xD4
        ];

        private readonly uint[] _k = new uint[4];
        private readonly uint[] _dk = new uint[4];

        public NoekeonSlot(ReadOnlySpan<byte> key)
        {
            for (int i = 0; i < 4; i++)
                _k[i] = _dk[i] = BinaryPrimitives.ReadUInt32BigEndian(key.Slice(i * 4, 4));
            Theta(0, 0, 0, 0, ref _dk[0], ref _dk[1], ref _dk[2], ref _dk[3]);
        }

        private static void Theta(uint k0, uint k1, uint k2, uint k3, ref uint a0, ref uint a1, ref uint a2, ref uint a3)
        {
            uint t = a0 ^ a2;
            t ^= BitOperations.RotateRight(t, 8) ^ BitOperations.RotateLeft(t, 8);
            a1 ^= t; a3 ^= t;
            a0 ^= k0; a1 ^= k1; a2 ^= k2; a3 ^= k3;
            t = a1 ^ a3;
            t ^= BitOperations.RotateRight(t, 8) ^ BitOperations.RotateLeft(t, 8);
            a0 ^= t; a2 ^= t;
        }

        private static void Gamma(ref uint a0, ref uint a1, ref uint a2, ref uint a3)
        {
            a1 ^= ~a3 & ~a2;
            a0 ^= a2 & a1;
            (a3, a0) = (a0, a3);
            a2 ^= a0 ^ a1 ^ a3;
            a1 ^= ~a3 & ~a2;
            a0 ^= a2 & a1;
        }

        private static void Pi1(ref uint a0, ref uint a2, ref uint a3)
        {
            a0 = BitOperations.RotateLeft(a0, 1);
            a2 = BitOperations.RotateLeft(a2, 5);
            a3 = BitOperations.RotateLeft(a3, 2);
        }

        private static void Pi2(ref uint a0, ref uint a2, ref uint a3)
        {
            a0 = BitOperations.RotateRight(a0, 1);
            a2 = BitOperations.RotateRight(a2, 5);
            a3 = BitOperations.RotateRight(a3, 2);
        }

        public void EncryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int off = 0; off < input.Length; off += 16)
            {
                uint a0 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off, 4));
                uint a1 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off + 4, 4));
                uint a2 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off + 8, 4));
                uint a3 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off + 12, 4));
                for (int r = 0; r < 16; r++)
                {
                    a0 ^= Rc[r];
                    Theta(_k[0], _k[1], _k[2], _k[3], ref a0, ref a1, ref a2, ref a3);
                    Pi1(ref a0, ref a2, ref a3);
                    Gamma(ref a0, ref a1, ref a2, ref a3);
                    Pi2(ref a0, ref a2, ref a3);
                }
                a0 ^= Rc[16];
                Theta(_k[0], _k[1], _k[2], _k[3], ref a0, ref a1, ref a2, ref a3);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off, 4), a0);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off + 4, 4), a1);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off + 8, 4), a2);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off + 12, 4), a3);
            }
        }

        public void DecryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int off = 0; off < input.Length; off += 16)
            {
                uint a0 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off, 4));
                uint a1 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off + 4, 4));
                uint a2 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off + 8, 4));
                uint a3 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off + 12, 4));
                for (int r = 16; r > 0; r--)
                {
                    Theta(_dk[0], _dk[1], _dk[2], _dk[3], ref a0, ref a1, ref a2, ref a3);
                    a0 ^= Rc[r];
                    Pi1(ref a0, ref a2, ref a3);
                    Gamma(ref a0, ref a1, ref a2, ref a3);
                    Pi2(ref a0, ref a2, ref a3);
                }
                Theta(_dk[0], _dk[1], _dk[2], _dk[3], ref a0, ref a1, ref a2, ref a3);
                a0 ^= Rc[0];
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off, 4), a0);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off + 4, 4), a1);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off + 8, 4), a2);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off + 12, 4), a3);
            }
        }
    }

    // Slot 13: LibTomCrypt MULTI2 (128 rounds, 32B system key + 8B data key, Big-Endian)
    private sealed class Multi2Slot : IBlockSlot
    {
        private const int Rounds = 128;
        private readonly uint[] _uk = new uint[8];

        public Multi2Slot(ReadOnlySpan<byte> key)
        {
            Span<uint> sk = stackalloc uint[8];
            for (int i = 0; i < 8; i++)
                sk[i] = BinaryPrimitives.ReadUInt32BigEndian(key.Slice(i * 4, 4));
            uint p0 = BinaryPrimitives.ReadUInt32BigEndian(key.Slice(32, 4));
            uint p1 = BinaryPrimitives.ReadUInt32BigEndian(key.Slice(36, 4));

            Pi1(ref p0, ref p1);
            Pi2(ref p0, ref p1, sk[0]); _uk[0] = p0;
            Pi3(ref p0, ref p1, sk[1], sk[2]); _uk[1] = p1;
            Pi4(ref p0, ref p1, sk[3]); _uk[2] = p0;
            Pi1(ref p0, ref p1); _uk[3] = p1;
            Pi2(ref p0, ref p1, sk[4]); _uk[4] = p0;
            Pi3(ref p0, ref p1, sk[5], sk[6]); _uk[5] = p1;
            Pi4(ref p0, ref p1, sk[7]); _uk[6] = p0;
            Pi1(ref p0, ref p1); _uk[7] = p1;
        }

        private static void Pi1(ref uint p0, ref uint p1) => p1 ^= p0;

        private static void Pi2(ref uint p0, ref uint p1, uint k)
        {
            uint t = p1 + k;
            t = BitOperations.RotateLeft(t, 1) + t - 1;
            t = BitOperations.RotateLeft(t, 4) ^ t;
            p0 ^= t;
        }

        private static void Pi3(ref uint p0, ref uint p1, uint k0, uint k1)
        {
            uint t = p0 + k0;
            t = BitOperations.RotateLeft(t, 2) + t + 1;
            t = BitOperations.RotateLeft(t, 8) ^ t;
            t += k1;
            t = BitOperations.RotateLeft(t, 1) - t;
            t = BitOperations.RotateLeft(t, 16) ^ (t | p0);
            p1 ^= t;
        }

        private static void Pi4(ref uint p0, ref uint p1, uint k)
        {
            uint t = p1 + k;
            t = BitOperations.RotateLeft(t, 2) + t + 1;
            p0 ^= t;
        }

        public void EncryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int off = 0; off < input.Length; off += 8)
            {
                uint p0 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off, 4));
                uint p1 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off + 4, 4));
                int t = 0;
                for (int r = 0; r < Rounds;)
                {
                    Pi1(ref p0, ref p1); if (++r == Rounds) break;
                    Pi2(ref p0, ref p1, _uk[t]); if (++r == Rounds) break;
                    Pi3(ref p0, ref p1, _uk[t + 1], _uk[t + 2]); if (++r == Rounds) break;
                    Pi4(ref p0, ref p1, _uk[t + 3]); ++r;
                    t ^= 4;
                }
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off, 4), p0);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off + 4, 4), p1);
            }
        }

        public void DecryptEcb(ReadOnlySpan<byte> input, Span<byte> output)
        {
            for (int off = 0; off < input.Length; off += 8)
            {
                uint p0 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off, 4));
                uint p1 = BinaryPrimitives.ReadUInt32BigEndian(input.Slice(off + 4, 4));
                int t = 4 * (((Rounds - 1) >> 2) & 1);
                int r = Rounds;
                while (r > 0)
                {
                    switch (r & 3)
                    {
                        case 0: Pi4(ref p0, ref p1, _uk[t + 3]); r--; break;
                        case 3: Pi3(ref p0, ref p1, _uk[t + 1], _uk[t + 2]); r--; break;
                        case 2: Pi2(ref p0, ref p1, _uk[t]); r--; break;
                        case 1: Pi1(ref p0, ref p1); r--; t ^= 4; break;
                    }
                }
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off, 4), p0);
                BinaryPrimitives.WriteUInt32BigEndian(output.Slice(off + 4, 4), p1);
            }
        }
    }
}
