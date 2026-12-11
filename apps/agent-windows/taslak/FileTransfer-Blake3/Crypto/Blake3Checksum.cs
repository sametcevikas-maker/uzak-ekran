using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using UzakEkran.Agent.FileTransfer.Abstractions;

namespace UzakEkran.Agent.FileTransfer.Crypto;

/// <summary>
/// BLAKE3 checksum calculator - pure C# implementation
/// Based on the official BLAKE3 specification
/// </summary>
public sealed class Blake3Checksum : IChecksumCalculator
{
    public string AlgorithmName => "BLAKE3";

    // BLAKE3 constants
    private const int BLOCK_SIZE = 64;
    private const int CHUNK_SIZE = 1024;
    private const int KEY_SIZE = 32;
    private const int OUT_SIZE = 32;

    // IV
    private static readonly uint[] IV =
    [
        0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a,
        0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19
    ];

    // Permutations
    private static readonly byte[,] PERMUTATIONS = new byte[7, 16]
    {
        { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 },
        { 2, 6, 3, 10, 7, 0, 4, 13, 1, 11, 12, 5, 9, 14, 15, 8 },
        { 3, 4, 10, 12, 13, 2, 7, 14, 6, 5, 9, 0, 11, 15, 8, 1 },
        { 10, 7, 12, 9, 14, 3, 13, 15, 4, 0, 11, 2, 5, 8, 1, 6 },
        { 12, 13, 9, 11, 15, 10, 14, 8, 7, 2, 5, 3, 0, 1, 6, 4 },
        { 9, 14, 11, 5, 8, 12, 15, 1, 13, 3, 0, 10, 2, 6, 4, 7 },
        { 11, 15, 5, 0, 1, 9, 8, 6, 14, 2, 3, 10, 12, 4, 7, 13 }
    };

    public async Task<string> CalculateAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        var context = CreateContext();
        var buffer = ArrayPool<byte>.Shared.Rent(8192);

        try
        {
            int bytesRead;
            while ((bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken)) > 0)
            {
                context.Update(buffer.AsSpan(0, bytesRead));
            }
            return context.Finalize();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public string Calculate(ReadOnlySpan<byte> data)
    {
        var context = CreateContext();
        context.Update(data);
        return context.Finalize();
    }

    public IChecksumContext CreateContext() => new Blake3Context();

    private sealed class Blake3Context : IChecksumContext
    {
        private readonly uint[] _chainingValue = new uint[8];
        private readonly byte[] _buffer = new byte[BLOCK_SIZE];
        private readonly uint[] _cvStack = new uint[8 * 54]; // Max depth for 1GB files
        private readonly uint[] _chunkCounter = new uint[2];
        private int _bufferLength = 0;
        private int _cvStackLen = 0;
        private bool _finalized = false;

        public Blake3Context()
        {
            Array.Copy(IV, _chainingValue, 8);
        }

        public void Update(ReadOnlySpan<byte> input)
        {
            if (_finalized)
                throw new InvalidOperationException("Cannot update after finalization");

            var inputOffset = 0;
            var inputLength = input.Length;

            while (inputLength > 0)
            {
                var space = BLOCK_SIZE - _bufferLength;
                var take = Math.Min(space, inputLength);

                input.Slice(inputOffset, take).CopyTo(_buffer.AsSpan(_bufferLength));
                _bufferLength += take;
                inputOffset += take;
                inputLength -= take;

                if (_bufferLength == BLOCK_SIZE)
                {
                    CompressBlock(_buffer, _chunkCounter, 0);
                    _bufferLength = 0;
                }
            }
        }

        public string Finalize()
        {
            if (_finalized)
                throw new InvalidOperationException("Already finalized");

            // Pad final block
            if (_bufferLength > 0)
            {
                Array.Clear(_buffer, _bufferLength, BLOCK_SIZE - _bufferLength);
                CompressBlock(_buffer, _chunkCounter, BLAKE3_CHUNK_END);
                _bufferLength = 0;
            }

            // Output is the root hash
            var output = new byte[OUT_SIZE];
            var rootCv = new uint[8];
            Array.Copy(_chainingValue, rootCv, 8);

            // Generate output using root CV
            Blake3Compress(rootCv, new byte[BLOCK_SIZE], _chunkCounter, BLAKE3_ROOT);

            for (int i = 0; i < 8; i++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(i * 4), rootCv[i]);
            }

            _finalized = true;
            return Convert.ToHexString(output).ToLowerInvariant();
        }

        public void Dispose()
        {
            // Clear sensitive data
            Array.Clear(_chainingValue);
            Array.Clear(_buffer);
            Array.Clear(_cvStack);
            Array.Clear(_chunkCounter);
        }

        // BLAKE3 compression function
        private void CompressBlock(byte[] block, uint[] chunkCounter, uint flags)
        {
            var cv = new uint[8];
            Array.Copy(_chainingValue, cv, 8);

            var msg = new uint[16];
            for (int i = 0; i < 16; i++)
            {
                msg[i] = BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(i * 4));
            }

            var chunkCounterLow = chunkCounter[0];
            var chunkCounterHigh = chunkCounter[1];

            Blake3Compress(cv, block, chunkCounter, flags);

            Array.Copy(cv, _chainingValue, 8);

            // Increment chunk counter
            if (chunkCounterLow == uint.MaxValue)
            {
                chunkCounter[0] = 0;
                chunkCounter[1]++;
            }
            else
            {
                chunkCounter[0]++;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Blake3Compress(uint[] cv, byte[] block, uint[] chunkCounter, uint flags)
        {
            var msg = new uint[16];
            for (int i = 0; i < 16; i++)
            {
                msg[i] = BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(i * 4));
            }

            var state = new uint[16];
            Array.Copy(cv, state, 8);
            Array.Copy(IV, 0, state, 8, 8);

            // Mix in chunk counter and flags
            state[12] ^= chunkCounter[0];
            state[13] ^= chunkCounter[1];
            state[14] ^= flags;

            // 7 rounds
            for (int round = 0; round < 7; round++)
            {
                var perm = PERMUTATIONS[round, 0];
                G(state, 0, 4, 8, 12, msg[perm]);
                G(state, 1, 5, 9, 13, msg[PERMUTATIONS[round, 1]]);
                G(state, 2, 6, 10, 14, msg[PERMUTATIONS[round, 2]]);
                G(state, 3, 7, 11, 15, msg[PERMUTATIONS[round, 3]]);

                G(state, 0, 5, 10, 15, msg[PERMUTATIONS[round, 4]]);
                G(state, 1, 6, 11, 12, msg[PERMUTATIONS[round, 5]]);
                G(state, 2, 7, 8, 13, msg[PERMUTATIONS[round, 6]]);
                G(state, 3, 4, 9, 14, msg[PERMUTATIONS[round, 7]]);

                G(state, 0, 6, 11, 13, msg[PERMUTATIONS[round, 8]]);
                G(state, 1, 7, 8, 14, msg[PERMUTATIONS[round, 9]]);
                G(state, 2, 4, 9, 15, msg[PERMUTATIONS[round, 10]]);
                G(state, 3, 5, 10, 12, msg[PERMUTATIONS[round, 11]]);

                G(state, 0, 7, 9, 12, msg[PERMUTATIONS[round, 12]]);
                G(state, 1, 4, 10, 13, msg[PERMUTATIONS[round, 13]]);
                G(state, 2, 5, 11, 14, msg[PERMUTATIONS[round, 14]]);
                G(state, 3, 6, 8, 15, msg[PERMUTATIONS[round, 15]]);
            }

            // Finalize
            for (int i = 0; i < 8; i++)
            {
                cv[i] ^= state[i] ^ state[i + 8];
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void G(uint[] state, int a, int b, int c, int d, uint mx)
        {
            state[a] = state[a] + state[b] + mx;
            state[d] = RotateRight(state[d] ^ state[a], 16);
            state[c] = state[c] + state[d];
            state[b] = RotateRight(state[b] ^ state[c], 12);
            state[a] = state[a] + state[b] + mx;
            state[d] = RotateRight(state[d] ^ state[a], 8);
            state[c] = state[c] + state[d];
            state[b] = RotateRight(state[b] ^ state[c], 7);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint RotateRight(uint x, int n) => (x >> n) | (x << (32 - n));

        private const uint BLAKE3_CHUNK_END = 0x2;
        private const uint BLAKE3_ROOT = 0x1;
    }
}