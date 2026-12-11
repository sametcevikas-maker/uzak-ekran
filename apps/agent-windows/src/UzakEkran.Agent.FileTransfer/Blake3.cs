using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace UzakEkran.Agent.FileTransfer;

/// <summary>
/// Incremental BLAKE3 (default hash mode, 32-byte output), used to verify file transfers.
/// Mirrors the panel's src/lib/filetransfer/blake3.ts; both follow the BLAKE3 reference
/// implementation and are checked against the official test vectors.
/// </summary>
/// <remarks>
/// Fully managed, so the agent needs no native library. Not thread-safe; one instance per
/// stream. Usage: <c>Update</c> any number of times, then <see cref="GetHashAndReset"/>.
/// </remarks>
public sealed class Blake3
{
    /// <summary>Bytes in a BLAKE3 hash.</summary>
    public const int HashBytes = 32;

    private const int BlockLen = 64;
    private const int ChunkLen = 1024;
    private const uint ChunkStart = 1;
    private const uint ChunkEnd = 2;
    private const uint Parent = 4;
    private const uint Root = 8;

    private static readonly uint[] IV =
    [
        0x6A09E667, 0xBB67AE85, 0x3C6EF372, 0xA54FF53A,
        0x510E527F, 0x9B05688C, 0x1F83D9AB, 0x5BE0CD19,
    ];

    // Chaining values of completed subtrees; 54 levels cover 2^64 bytes.
    private readonly uint[] _cvStack = new uint[54 * 8];
    private int _cvStackLen;

    // Current chunk.
    private readonly uint[] _cv = new uint[8];
    private readonly byte[] _block = new byte[BlockLen];
    private int _blockLen;
    private int _blocksCompressed;
    private ulong _chunkCounter;

    /// <summary>Creates a hasher.</summary>
    public Blake3() => Reset();

    /// <summary>Hashes <paramref name="data"/> in one call.</summary>
    public static byte[] HashData(ReadOnlySpan<byte> data)
    {
        var h = new Blake3();
        h.Update(data);
        return h.GetHashAndReset();
    }

    /// <summary>Hashes the rest of <paramref name="stream"/>.</summary>
    public static byte[] HashData(Stream stream)
    {
        var h = new Blake3();
        var buffer = new byte[64 * 1024];
        int n;
        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            h.Update(buffer.AsSpan(0, n));
        }
        return h.GetHashAndReset();
    }

    /// <summary>Lowercase hex of a hash.</summary>
    public static string ToHex(ReadOnlySpan<byte> hash) => Convert.ToHexString(hash).ToLowerInvariant();

    /// <summary>Starts over, as if newly created.</summary>
    public void Reset()
    {
        _cvStackLen = 0;
        _chunkCounter = 0;
        StartChunk();
    }

    /// <summary>Adds bytes to the hash.</summary>
    public void Update(ReadOnlySpan<byte> input)
    {
        Span<uint> chunkCv = stackalloc uint[8];
        while (!input.IsEmpty)
        {
            if (ChunkLength == ChunkLen)
            {
                // The chunk is full and more input follows, so it is not the last one.
                ChunkOutput(out var o);
                o.ChainingValue(chunkCv);
                var totalChunks = _chunkCounter + 1;
                AddChunkChainingValue(chunkCv, totalChunks);
                _chunkCounter = totalChunks;
                StartChunk();
            }
            var take = Math.Min(ChunkLen - ChunkLength, input.Length);
            UpdateChunk(input[..take]);
            input = input[take..];
        }
    }

    /// <summary>Returns the 32-byte hash and resets the hasher.</summary>
    public byte[] GetHashAndReset()
    {
        ChunkOutput(out var output);
        Span<uint> cv = stackalloc uint[8];
        for (var i = _cvStackLen - 1; i >= 0; i--)
        {
            output.ChainingValue(cv);
            output = ParentOutput(_cvStack.AsSpan(i * 8, 8), cv);
        }
        var hash = new byte[HashBytes];
        output.RootBytes(hash);
        Reset();
        return hash;
    }

    private int ChunkLength => BlockLen * _blocksCompressed + _blockLen;

    private void StartChunk()
    {
        IV.CopyTo(_cv, 0);
        Array.Clear(_block);
        _blockLen = 0;
        _blocksCompressed = 0;
    }

    private uint StartFlag => _blocksCompressed == 0 ? ChunkStart : 0;

    private void UpdateChunk(ReadOnlySpan<byte> input)
    {
        Span<uint> words = stackalloc uint[16];
        Span<uint> state = stackalloc uint[16];
        while (!input.IsEmpty)
        {
            if (_blockLen == BlockLen)
            {
                // The block is full and more input follows, so it is not the chunk's last.
                ReadWords(_block, words);
                Compress(_cv, words, _chunkCounter, BlockLen, StartFlag, state);
                state[..8].CopyTo(_cv);
                _blocksCompressed++;
                Array.Clear(_block);
                _blockLen = 0;
            }
            var take = Math.Min(BlockLen - _blockLen, input.Length);
            input[..take].CopyTo(_block.AsSpan(_blockLen));
            _blockLen += take;
            input = input[take..];
        }
    }

    private void ChunkOutput(out Output output)
    {
        output = new Output();
        _cv.CopyTo(output.InputCv, 0);
        ReadWords(_block, output.Block);
        output.Counter = _chunkCounter;
        output.BlockLen = (uint)_blockLen;
        output.Flags = StartFlag | ChunkEnd;
    }

    private void AddChunkChainingValue(ReadOnlySpan<uint> chunkCv, ulong totalChunks)
    {
        // Each trailing zero bit of the chunk count is a subtree that is now complete.
        Span<uint> cv = stackalloc uint[8];
        chunkCv.CopyTo(cv);
        while ((totalChunks & 1) == 0)
        {
            _cvStackLen--;
            ParentOutput(_cvStack.AsSpan(_cvStackLen * 8, 8), cv).ChainingValue(cv);
            totalChunks >>= 1;
        }
        cv.CopyTo(_cvStack.AsSpan(_cvStackLen * 8, 8));
        _cvStackLen++;
    }

    private static Output ParentOutput(ReadOnlySpan<uint> left, ReadOnlySpan<uint> right)
    {
        var o = new Output();
        IV.CopyTo(o.InputCv, 0);
        left.CopyTo(o.Block);
        right.CopyTo(o.Block.AsSpan(8));
        o.Counter = 0;
        o.BlockLen = BlockLen;
        o.Flags = Parent;
        return o;
    }

    private static void ReadWords(ReadOnlySpan<byte> block, Span<uint> words)
    {
        for (var i = 0; i < 16; i++)
        {
            words[i] = BinaryPrimitives.ReadUInt32LittleEndian(block[(i * 4)..]);
        }
    }

    /// <summary>A node waiting to be compressed: a chunk's last block or a parent.</summary>
    private sealed class Output
    {
        public readonly uint[] InputCv = new uint[8];
        public readonly uint[] Block = new uint[16];
        public ulong Counter;
        public uint BlockLen;
        public uint Flags;

        public void ChainingValue(Span<uint> cv)
        {
            Span<uint> state = stackalloc uint[16];
            Compress(InputCv, Block, Counter, BlockLen, Flags, state);
            state[..8].CopyTo(cv);
        }

        public void RootBytes(Span<byte> output)
        {
            // 32 bytes fit in the first output block (counter 0).
            Span<uint> state = stackalloc uint[16];
            Compress(InputCv, Block, 0, BlockLen, Flags | Root, state);
            for (var i = 0; i < output.Length / 4; i++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(output[(i * 4)..], state[i]);
            }
        }
    }

    private static void Compress(ReadOnlySpan<uint> cv, ReadOnlySpan<uint> blockWords, ulong counter, uint blockLen, uint flags, Span<uint> s)
    {
        uint m0 = blockWords[0], m1 = blockWords[1], m2 = blockWords[2], m3 = blockWords[3];
        uint m4 = blockWords[4], m5 = blockWords[5], m6 = blockWords[6], m7 = blockWords[7];
        uint m8 = blockWords[8], m9 = blockWords[9], m10 = blockWords[10], m11 = blockWords[11];
        uint m12 = blockWords[12], m13 = blockWords[13], m14 = blockWords[14], m15 = blockWords[15];

        uint s0 = cv[0], s1 = cv[1], s2 = cv[2], s3 = cv[3];
        uint s4 = cv[4], s5 = cv[5], s6 = cv[6], s7 = cv[7];
        uint s8 = IV[0], s9 = IV[1], s10 = IV[2], s11 = IV[3];
        uint s12 = (uint)counter, s13 = (uint)(counter >> 32), s14 = blockLen, s15 = flags;

        for (var r = 0; r < 7; r++)
        {
            // Columns.
            G(ref s0, ref s4, ref s8, ref s12, m0, m1);
            G(ref s1, ref s5, ref s9, ref s13, m2, m3);
            G(ref s2, ref s6, ref s10, ref s14, m4, m5);
            G(ref s3, ref s7, ref s11, ref s15, m6, m7);
            // Diagonals.
            G(ref s0, ref s5, ref s10, ref s15, m8, m9);
            G(ref s1, ref s6, ref s11, ref s12, m10, m11);
            G(ref s2, ref s7, ref s8, ref s13, m12, m13);
            G(ref s3, ref s4, ref s9, ref s14, m14, m15);

            // Message permutation: 2, 6, 3, 10, 7, 0, 4, 13, 1, 11, 12, 5, 9, 14, 15, 8.
            uint t0 = m2, t1 = m6, t2 = m3, t3 = m10, t4 = m7, t5 = m0, t6 = m4, t7 = m13;
            uint t8 = m1, t9 = m11, t10 = m12, t11 = m5, t12 = m9, t13 = m14, t14 = m15, t15 = m8;
            m0 = t0; m1 = t1; m2 = t2; m3 = t3; m4 = t4; m5 = t5; m6 = t6; m7 = t7;
            m8 = t8; m9 = t9; m10 = t10; m11 = t11; m12 = t12; m13 = t13; m14 = t14; m15 = t15;
        }

        s[0] = s0 ^ s8; s[1] = s1 ^ s9; s[2] = s2 ^ s10; s[3] = s3 ^ s11;
        s[4] = s4 ^ s12; s[5] = s5 ^ s13; s[6] = s6 ^ s14; s[7] = s7 ^ s15;
        s[8] = s8 ^ cv[0]; s[9] = s9 ^ cv[1]; s[10] = s10 ^ cv[2]; s[11] = s11 ^ cv[3];
        s[12] = s12 ^ cv[4]; s[13] = s13 ^ cv[5]; s[14] = s14 ^ cv[6]; s[15] = s15 ^ cv[7];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void G(ref uint a, ref uint b, ref uint c, ref uint d, uint mx, uint my)
    {
        unchecked
        {
            a = a + b + mx;
            d = uint.RotateRight(d ^ a, 16);
            c = c + d;
            b = uint.RotateRight(b ^ c, 12);
            a = a + b + my;
            d = uint.RotateRight(d ^ a, 8);
            c = c + d;
            b = uint.RotateRight(b ^ c, 7);
        }
    }
}
