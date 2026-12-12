using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;

namespace KfChatDotNetBot.Services;

/// <summary>
/// Argon2id (RFC 9106, version 0x13) with no secret and no associated data, which is all the Tartarus proof of work
/// asks for. Written for hashing a great many short inputs with the same costs one after another: an instance holds
/// onto its memory between hashes rather than allocating it anew for each, which is where a general purpose
/// implementation spends most of its time when the memory cost is as small as a proof of work makes it.
/// Not thread safe, use one instance per thread. Lanes are filled one after the other, the result is the same
/// </summary>
public sealed class Argon2id
{
    private const int BlockWords = 128;
    private const int BlockBytes = 1024;
    private const int SyncPoints = 4;
    private const uint Version = 0x13;
    private const uint TypeId = 2;

    private readonly int _lanes;
    private readonly int _passes;
    private readonly int _memoryCost;
    private readonly int _blocks;
    private readonly int _laneLength;
    private readonly int _segmentLength;
    private readonly ulong[] _memory;
    private readonly ulong[] _scratch = new ulong[BlockWords];
    private readonly ulong[] _input = new ulong[BlockWords];
    private readonly ulong[] _addresses = new ulong[BlockWords];
    private readonly ulong[] _zero = new ulong[BlockWords];
    private readonly byte[] _blockBytes = new byte[BlockBytes];

    /// <param name="memoryCost">Memory to fill in KiB (m). At least 8 for every lane</param>
    /// <param name="iterations">Number of passes over the memory (t)</param>
    /// <param name="parallelism">Number of lanes (p)</param>
    public Argon2id(int memoryCost, int iterations, int parallelism)
    {
        if (parallelism is < 1 or > 0xFFFFFF) throw new ArgumentOutOfRangeException(nameof(parallelism));
        if (iterations < 1) throw new ArgumentOutOfRangeException(nameof(iterations));
        if (memoryCost < 8 * parallelism || memoryCost > Array.MaxLength / BlockWords)
        {
            throw new ArgumentOutOfRangeException(nameof(memoryCost));
        }

        _lanes = parallelism;
        _passes = iterations;
        _memoryCost = memoryCost;
        // Rounded down to a whole number of segments in every lane
        _blocks = SyncPoints * parallelism * (memoryCost / (SyncPoints * parallelism));
        _laneLength = _blocks / parallelism;
        _segmentLength = _laneLength / SyncPoints;
        _memory = new ulong[_blocks * BlockWords];
    }

    /// <summary>
    /// Hash a password
    /// </summary>
    /// <param name="password">What to hash</param>
    /// <param name="salt">Salt, which RFC 9106 wants to be at least 8 bytes</param>
    /// <param name="output">Where the tag goes. Its length is the tag length, which is itself part of what gets hashed</param>
    public void Hash(ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt, Span<byte> output)
    {
        if (output.Length < 4) throw new ArgumentException("Tag has to be at least 4 bytes", nameof(output));

        // H0, which everything else is derived from
        Span<byte> seed = stackalloc byte[72];
        var blake = new Blake2b(64);
        Span<byte> word = stackalloc byte[4];
        void AppendInt(ref Blake2b hash, Span<byte> buffer, uint value)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
            hash.Update(buffer);
        }

        AppendInt(ref blake, word, (uint)_lanes);
        AppendInt(ref blake, word, (uint)output.Length);
        AppendInt(ref blake, word, (uint)_memoryCost);
        AppendInt(ref blake, word, (uint)_passes);
        AppendInt(ref blake, word, Version);
        AppendInt(ref blake, word, TypeId);
        AppendInt(ref blake, word, (uint)password.Length);
        blake.Update(password);
        AppendInt(ref blake, word, (uint)salt.Length);
        blake.Update(salt);
        // No secret, no associated data
        AppendInt(ref blake, word, 0);
        AppendInt(ref blake, word, 0);
        blake.Finish(seed[..64]);

        // The first two blocks of every lane come straight from H0
        var memory = _memory.AsSpan();
        Span<byte> blockBytes = _blockBytes;
        for (var lane = 0; lane < _lanes; lane++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(seed[68..], (uint)lane);
            for (var index = 0; index < 2; index++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(seed[64..], (uint)index);
                LongHash(seed, blockBytes);
                var block = memory.Slice((lane * _laneLength + index) * BlockWords, BlockWords);
                for (var i = 0; i < BlockWords; i++)
                {
                    block[i] = BinaryPrimitives.ReadUInt64LittleEndian(blockBytes[(i * 8)..]);
                }
            }
        }

        for (var pass = 0; pass < _passes; pass++)
        {
            for (var slice = 0; slice < SyncPoints; slice++)
            {
                for (var lane = 0; lane < _lanes; lane++)
                {
                    FillSegment(pass, lane, slice);
                }
            }
        }

        // The tag is the hash of the last block of every lane XORed together
        Span<ulong> last = _scratch;
        memory.Slice((_laneLength - 1) * BlockWords, BlockWords).CopyTo(last);
        for (var lane = 1; lane < _lanes; lane++)
        {
            var block = memory.Slice((lane * _laneLength + _laneLength - 1) * BlockWords, BlockWords);
            for (var i = 0; i < BlockWords; i++) last[i] ^= block[i];
        }

        for (var i = 0; i < BlockWords; i++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(blockBytes[(i * 8)..], last[i]);
        }

        LongHash(blockBytes, output);
    }

    private void FillSegment(int pass, int lane, int slice)
    {
        var memory = _memory.AsSpan();
        // What makes it Argon2id: the first half of the first pass picks its reference blocks without looking at
        // the data (like Argon2i), everything after that goes by what's in the previous block (like Argon2d)
        var dataIndependent = pass == 0 && slice < SyncPoints / 2;
        Span<ulong> input = _input;
        Span<ulong> addresses = _addresses;
        if (dataIndependent)
        {
            input.Clear();
            input[0] = (ulong)pass;
            input[1] = (ulong)lane;
            input[2] = (ulong)slice;
            input[3] = (ulong)_blocks;
            input[4] = (ulong)_passes;
            input[5] = TypeId;
        }

        var start = 0;
        if (pass == 0 && slice == 0)
        {
            // These two were filled in from H0
            start = 2;
            if (dataIndependent) NextAddresses(input, addresses);
        }

        var current = lane * _laneLength + slice * _segmentLength + start;
        var previous = current % _laneLength == 0 ? current + _laneLength - 1 : current - 1;
        for (var index = start; index < _segmentLength; index++, current++, previous++)
        {
            // Wrapped around to the start of the lane, where the previous block is the lane's last and not the one
            // before it in memory
            if (current % _laneLength == 1) previous = current - 1;

            ulong random;
            if (dataIndependent)
            {
                if (index % BlockWords == 0) NextAddresses(input, addresses);
                random = addresses[index % BlockWords];
            }
            else
            {
                random = memory[previous * BlockWords];
            }

            // Anywhere in the very first slice only its own lane has anything to refer to yet
            var referenceLane = pass == 0 && slice == 0 ? lane : (int)((random >> 32) % (ulong)_lanes);
            var referenceIndex = ReferenceIndex(pass, slice, index, (uint)random, referenceLane == lane);
            var reference = memory.Slice((referenceLane * _laneLength + referenceIndex) * BlockWords, BlockWords);
            var previousBlock = memory.Slice(previous * BlockWords, BlockWords);
            var currentBlock = memory.Slice(current * BlockWords, BlockWords);
            // From the second pass on the new block is XORed over what was there rather than replacing it
            FillBlock(previousBlock, reference, currentBlock, pass != 0);
        }
    }

    private void NextAddresses(Span<ulong> input, Span<ulong> addresses)
    {
        input[6]++;
        ReadOnlySpan<ulong> zero = _zero;
        FillBlock(zero, input, addresses, false);
        FillBlock(zero, addresses, addresses, false);
    }

    private int ReferenceIndex(int pass, int slice, int index, uint random, bool sameLane)
    {
        // How many blocks there are to choose from: everything already written this pass, plus on later passes what's
        // left over from the one before, minus the block being written and the one right before it
        int areaSize;
        if (pass == 0)
        {
            if (slice == 0) areaSize = index - 1;
            else if (sameLane) areaSize = slice * _segmentLength + index - 1;
            else areaSize = slice * _segmentLength + (index == 0 ? -1 : 0);
        }
        else
        {
            if (sameLane) areaSize = _laneLength - _segmentLength + index - 1;
            else areaSize = _laneLength - _segmentLength + (index == 0 ? -1 : 0);
        }

        // Skews the choice towards the more recently written blocks
        ulong relative = random;
        relative = relative * relative >> 32;
        relative = (ulong)areaSize - 1 - ((ulong)areaSize * relative >> 32);

        var startPosition = 0;
        if (pass != 0) startPosition = slice == SyncPoints - 1 ? 0 : (slice + 1) * _segmentLength;
        return (int)(((ulong)startPosition + relative) % (ulong)_laneLength);
    }

    // The compression function G. next = P(previous XOR reference) XOR (previous XOR reference), and that XORed over
    // what next already held if withXor is set. next may be the same block as reference
    private void FillBlock(ReadOnlySpan<ulong> previous, ReadOnlySpan<ulong> reference, Span<ulong> next, bool withXor)
    {
        Span<ulong> r = _scratch;
        Span<ulong> z = stackalloc ulong[BlockWords];
        for (var i = 0; i < BlockWords; i++)
        {
            var value = previous[i] ^ reference[i];
            r[i] = value;
            z[i] = value;
        }

        if (withXor)
        {
            for (var i = 0; i < BlockWords; i++) r[i] ^= next[i];
        }

        // Across the rows of the 8x8 matrix of 16 byte registers, then down its columns
        for (var i = 0; i < BlockWords; i += 16)
        {
            Permute(ref z[i], ref z[i + 1], ref z[i + 2], ref z[i + 3], ref z[i + 4], ref z[i + 5], ref z[i + 6], ref z[i + 7],
                ref z[i + 8], ref z[i + 9], ref z[i + 10], ref z[i + 11], ref z[i + 12], ref z[i + 13], ref z[i + 14], ref z[i + 15]);
        }

        for (var i = 0; i < 16; i += 2)
        {
            Permute(ref z[i], ref z[i + 1], ref z[i + 16], ref z[i + 17], ref z[i + 32], ref z[i + 33], ref z[i + 48], ref z[i + 49],
                ref z[i + 64], ref z[i + 65], ref z[i + 80], ref z[i + 81], ref z[i + 96], ref z[i + 97], ref z[i + 112], ref z[i + 113]);
        }

        for (var i = 0; i < BlockWords; i++) next[i] = z[i] ^ r[i];
    }

    private static void Permute(ref ulong v0, ref ulong v1, ref ulong v2, ref ulong v3, ref ulong v4, ref ulong v5, ref ulong v6,
        ref ulong v7, ref ulong v8, ref ulong v9, ref ulong v10, ref ulong v11, ref ulong v12, ref ulong v13, ref ulong v14, ref ulong v15)
    {
        Mix(ref v0, ref v4, ref v8, ref v12);
        Mix(ref v1, ref v5, ref v9, ref v13);
        Mix(ref v2, ref v6, ref v10, ref v14);
        Mix(ref v3, ref v7, ref v11, ref v15);
        Mix(ref v0, ref v5, ref v10, ref v15);
        Mix(ref v1, ref v6, ref v11, ref v12);
        Mix(ref v2, ref v7, ref v8, ref v13);
        Mix(ref v3, ref v4, ref v9, ref v14);
    }

    // BLAKE2b's mixing function with a multiplication thrown in to make it expensive in hardware
    private static void Mix(ref ulong a, ref ulong b, ref ulong c, ref ulong d)
    {
        a = a + b + 2 * (ulong)(uint)a * (uint)b;
        d = BitOperations.RotateRight(d ^ a, 32);
        c = c + d + 2 * (ulong)(uint)c * (uint)d;
        b = BitOperations.RotateRight(b ^ c, 24);
        a = a + b + 2 * (ulong)(uint)a * (uint)b;
        d = BitOperations.RotateRight(d ^ a, 16);
        c = c + d + 2 * (ulong)(uint)c * (uint)d;
        b = BitOperations.RotateRight(b ^ c, 63);
    }

    // H', BLAKE2b stretched to any output length
    private static void LongHash(ReadOnlySpan<byte> input, Span<byte> output)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)output.Length);
        if (output.Length <= 64)
        {
            var single = new Blake2b(output.Length);
            single.Update(length);
            single.Update(input);
            single.Finish(output);
            return;
        }

        // A chain of 64 byte hashes, each contributing its first half, with the last one making up what's left
        Span<byte> current = stackalloc byte[64];
        Span<byte> next = stackalloc byte[64];
        var first = new Blake2b(64);
        first.Update(length);
        first.Update(input);
        first.Finish(current);
        current[..32].CopyTo(output);
        var written = 32;
        while (output.Length - written > 64)
        {
            var link = new Blake2b(64);
            link.Update(current);
            link.Finish(next);
            next.CopyTo(current);
            current[..32].CopyTo(output[written..]);
            written += 32;
        }

        var last = new Blake2b(output.Length - written);
        last.Update(current);
        last.Finish(output[written..]);
    }

    /// <summary>
    /// BLAKE2b (RFC 7693) without a key, for digests of 1 to 64 bytes. .NET doesn't come with one
    /// </summary>
    private struct Blake2b
    {
        private static ReadOnlySpan<ulong> Iv =>
        [
            0x6A09E667F3BCC908, 0xBB67AE8584CAA73B, 0x3C6EF372FE94F82B, 0xA54FF53A5F1D36F1,
            0x510E527FADE682D1, 0x9B05688C2B3E6C1F, 0x1F83D9ABFB41BD6B, 0x5BE0CD19137E2179
        ];

        private static ReadOnlySpan<byte> Sigma =>
        [
            0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
            14, 10, 4, 8, 9, 15, 13, 6, 1, 12, 0, 2, 11, 7, 5, 3,
            11, 8, 12, 0, 5, 2, 15, 13, 10, 14, 3, 6, 7, 1, 9, 4,
            7, 9, 3, 1, 13, 12, 11, 14, 2, 6, 5, 10, 4, 0, 15, 8,
            9, 0, 5, 7, 2, 4, 10, 15, 14, 1, 11, 12, 6, 8, 3, 13,
            2, 12, 6, 10, 0, 11, 8, 3, 4, 13, 7, 5, 15, 14, 1, 9,
            12, 5, 1, 15, 14, 13, 4, 10, 0, 7, 6, 3, 9, 2, 8, 11,
            13, 11, 7, 14, 12, 1, 3, 9, 5, 0, 15, 4, 8, 6, 2, 10,
            6, 15, 14, 9, 11, 3, 0, 8, 12, 2, 13, 7, 1, 4, 10, 5,
            10, 2, 8, 4, 7, 6, 1, 5, 15, 11, 9, 14, 3, 12, 13, 0,
            0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
            14, 10, 4, 8, 9, 15, 13, 6, 1, 12, 0, 2, 11, 7, 5, 3
        ];

        private State _state;
        private Buffer _buffer;
        private int _buffered;
        private ulong _total;
        private readonly int _digestLength;

        [System.Runtime.CompilerServices.InlineArray(8)]
        private struct State
        {
            private ulong _first;
        }

        [System.Runtime.CompilerServices.InlineArray(128)]
        private struct Buffer
        {
            private byte _first;
        }

        public Blake2b(int digestLength)
        {
            if (digestLength is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(digestLength));
            _digestLength = digestLength;
            Span<ulong> state = _state;
            Iv.CopyTo(state);
            // Parameter block: digest length, no key, fanout and depth of 1
            state[0] ^= 0x01010000UL ^ (uint)digestLength;
        }

        public void Update(ReadOnlySpan<byte> data)
        {
            Span<byte> buffer = _buffer;
            while (data.Length > 0)
            {
                // A full buffer is only compressed once it's known there's more to come, as the last block has to be
                // compressed with the final flag set
                if (_buffered == 128)
                {
                    _total += 128;
                    Compress(buffer, false);
                    _buffered = 0;
                }

                var take = Math.Min(128 - _buffered, data.Length);
                data[..take].CopyTo(buffer[_buffered..]);
                _buffered += take;
                data = data[take..];
            }
        }

        public void Finish(Span<byte> output)
        {
            Span<byte> buffer = _buffer;
            _total += (ulong)_buffered;
            buffer[_buffered..].Clear();
            Compress(buffer, true);
            Span<ulong> state = _state;
            MemoryMarshal.AsBytes(state)[.._digestLength].CopyTo(output);
        }

        private void Compress(ReadOnlySpan<byte> block, bool final)
        {
            Span<ulong> h = _state;
            Span<ulong> m = stackalloc ulong[16];
            Span<ulong> v = stackalloc ulong[16];
            for (var i = 0; i < 16; i++) m[i] = BinaryPrimitives.ReadUInt64LittleEndian(block[(i * 8)..]);
            h.CopyTo(v);
            Iv.CopyTo(v[8..]);
            // Messages longer than 2^64 bytes aren't a thing here, so the high word of the counter stays zero
            v[12] ^= _total;
            if (final) v[14] = ~v[14];

            var sigma = Sigma;
            for (var round = 0; round < 12; round++)
            {
                var s = sigma.Slice(round * 16, 16);
                G(ref v[0], ref v[4], ref v[8], ref v[12], m[s[0]], m[s[1]]);
                G(ref v[1], ref v[5], ref v[9], ref v[13], m[s[2]], m[s[3]]);
                G(ref v[2], ref v[6], ref v[10], ref v[14], m[s[4]], m[s[5]]);
                G(ref v[3], ref v[7], ref v[11], ref v[15], m[s[6]], m[s[7]]);
                G(ref v[0], ref v[5], ref v[10], ref v[15], m[s[8]], m[s[9]]);
                G(ref v[1], ref v[6], ref v[11], ref v[12], m[s[10]], m[s[11]]);
                G(ref v[2], ref v[7], ref v[8], ref v[13], m[s[12]], m[s[13]]);
                G(ref v[3], ref v[4], ref v[9], ref v[14], m[s[14]], m[s[15]]);
            }

            for (var i = 0; i < 8; i++) h[i] ^= v[i] ^ v[i + 8];
        }

        private static void G(ref ulong a, ref ulong b, ref ulong c, ref ulong d, ulong x, ulong y)
        {
            a = a + b + x;
            d = BitOperations.RotateRight(d ^ a, 32);
            c += d;
            b = BitOperations.RotateRight(b ^ c, 24);
            a = a + b + y;
            d = BitOperations.RotateRight(d ^ a, 16);
            c += d;
            b = BitOperations.RotateRight(b ^ c, 63);
        }
    }
}
