using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Genio.Services;

/// <summary>
/// Implementacao pura em C# do Argon2id (RFC 9106, versao 0x13, tipo 2) com Blake2b completo.
/// </summary>
public static class Argon2id
{
    private const uint Version = 0x13;
    private const uint TypeArgon2id = 2;
    private const int SyncPoints = 4;
    private const int QWordsInBlock = 128; // 1024 bytes / 8
    private const int BlockBytes = 1024;
    private const int PrehashDigestLength = 64;

    public static byte[] DeriveKey(
        ReadOnlySpan<byte> password,
        ReadOnlySpan<byte> salt,
        int memoryKiB = 32768,
        int iterations = 3,
        int parallelism = 1,
        int outputLength = 32)
    {
        return DeriveKey(password, salt, ReadOnlySpan<byte>.Empty, ReadOnlySpan<byte>.Empty,
            memoryKiB, iterations, parallelism, outputLength);
    }

    public static byte[] DeriveKey(
        ReadOnlySpan<byte> password,
        ReadOnlySpan<byte> salt,
        ReadOnlySpan<byte> secret,
        ReadOnlySpan<byte> associatedData,
        int memoryKiB = 32768,
        int iterations = 3,
        int parallelism = 1,
        int outputLength = 32)
    {
        if (parallelism < 1)
            throw new ArgumentOutOfRangeException(nameof(parallelism), "Paralelismo deve ser >= 1.");
        if (iterations < 1)
            throw new ArgumentOutOfRangeException(nameof(iterations), "Iteracoes deve ser >= 1.");
        if (outputLength < 4)
            throw new ArgumentOutOfRangeException(nameof(outputLength), "Tamanho de saida deve ser >= 4.");
        if (memoryKiB < 8 * parallelism)
            throw new ArgumentOutOfRangeException(nameof(memoryKiB), "Memoria deve ser >= 8 * parallelism KiB.");

        int laneLength = (memoryKiB / (SyncPoints * parallelism)) * SyncPoints;
        if (laneLength < 2 * SyncPoints) laneLength = 2 * SyncPoints;
        int segmentLength = laneLength / SyncPoints;
        int memoryBlocks = laneLength * parallelism;

        byte[] h0 = ComputeInitialHash(
            password, salt, secret, associatedData,
            (uint)parallelism, (uint)outputLength, (uint)memoryKiB, (uint)iterations);

        ulong[] memory = new ulong[memoryBlocks * QWordsInBlock];
        byte[] blockSeed = new byte[PrehashDigestLength + 8];
        byte[] initialBlockBytes = new byte[BlockBytes];

        ulong[] zeroBlock = new ulong[QWordsInBlock];
        ulong[] inputBlock = new ulong[QWordsInBlock];
        ulong[] addressBlock = new ulong[QWordsInBlock];
        ulong[] tmpBlock = new ulong[QWordsInBlock];
        ulong[] finalBlock = new ulong[QWordsInBlock];
        byte[] finalBlockBytes = new byte[BlockBytes];

        try
        {
            // B[i][0] = H'(1024, H0 || LE32(0) || LE32(i))
            // B[i][1] = H'(1024, H0 || LE32(1) || LE32(i))
            h0.CopyTo(blockSeed, 0);
            for (int lane = 0; lane < parallelism; lane++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(blockSeed.AsSpan(PrehashDigestLength + 4, 4), (uint)lane);

                BinaryPrimitives.WriteUInt32LittleEndian(blockSeed.AsSpan(PrehashDigestLength, 4), 0u);
                Blake2bLong(blockSeed, initialBlockBytes);
                ReadBlockLE(initialBlockBytes, memory.AsSpan(lane * laneLength * QWordsInBlock, QWordsInBlock));

                BinaryPrimitives.WriteUInt32LittleEndian(blockSeed.AsSpan(PrehashDigestLength, 4), 1u);
                Blake2bLong(blockSeed, initialBlockBytes);
                ReadBlockLE(initialBlockBytes, memory.AsSpan((lane * laneLength + 1) * QWordsInBlock, QWordsInBlock));
            }

            // Preenchimento dos segmentos.
            for (int pass = 0; pass < iterations; pass++)
            {
                for (int slice = 0; slice < SyncPoints; slice++)
                {
                    bool dataIndependent = pass == 0 && slice < SyncPoints / 2;

                    for (int lane = 0; lane < parallelism; lane++)
                    {
                        if (dataIndependent)
                        {
                            Array.Clear(inputBlock);
                            inputBlock[0] = (ulong)pass;
                            inputBlock[1] = (ulong)lane;
                            inputBlock[2] = (ulong)slice;
                            inputBlock[3] = (ulong)memoryBlocks;
                            inputBlock[4] = (ulong)iterations;
                            inputBlock[5] = TypeArgon2id;

                            if (pass == 0 && slice == 0)
                                NextAddresses(addressBlock, inputBlock, zeroBlock, tmpBlock);
                        }

                        int startIndex = (pass == 0 && slice == 0) ? 2 : 0;
                        int currOffset = lane * laneLength + slice * segmentLength + startIndex;
                        int prevOffset = (currOffset % laneLength == 0)
                            ? currOffset + laneLength - 1
                            : currOffset - 1;

                        for (int index = startIndex; index < segmentLength; index++, currOffset++)
                        {
                            if (currOffset % laneLength == 1)
                                prevOffset = currOffset - 1;

                            ulong pseudoRand;
                            if (dataIndependent)
                            {
                                if (index % QWordsInBlock == 0)
                                    NextAddresses(addressBlock, inputBlock, zeroBlock, tmpBlock);
                                pseudoRand = addressBlock[index % QWordsInBlock];
                            }
                            else
                            {
                                pseudoRand = memory[prevOffset * QWordsInBlock];
                            }

                            int refLane = (pass == 0 && slice == 0)
                                ? lane
                                : (int)((pseudoRand >> 32) % (ulong)parallelism);

                            int refIndex = IndexAlpha(
                                pass, slice, index,
                                sameLane: refLane == lane,
                                pseudoRand: (uint)(pseudoRand & 0xFFFFFFFFUL),
                                segmentLength: segmentLength,
                                laneLength: laneLength);

                            int refOffset = refLane * laneLength + refIndex;

                            FillBlock(
                                memory.AsSpan(prevOffset * QWordsInBlock, QWordsInBlock),
                                memory.AsSpan(refOffset * QWordsInBlock, QWordsInBlock),
                                memory.AsSpan(currOffset * QWordsInBlock, QWordsInBlock),
                                xorWithPrev: pass != 0,
                                tmpBlock);

                            prevOffset = currOffset;
                        }
                    }
                }
            }

            // Finalizacao: XOR do ultimo bloco de cada lane e H'(T, C).
            int lastCol = laneLength - 1;
            for (int lane = 0; lane < parallelism; lane++)
            {
                var laneLast = memory.AsSpan((lane * laneLength + lastCol) * QWordsInBlock, QWordsInBlock);
                for (int i = 0; i < QWordsInBlock; i++)
                    finalBlock[i] ^= laneLast[i];
            }

            WriteBlockLE(finalBlock, finalBlockBytes);

            byte[] tag = new byte[outputLength];
            Blake2bLong(finalBlockBytes, tag);
            return tag;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(h0);
            CryptographicOperations.ZeroMemory(blockSeed);
            CryptographicOperations.ZeroMemory(initialBlockBytes);
            CryptographicOperations.ZeroMemory(finalBlockBytes);
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(memory.AsSpan()));
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(inputBlock.AsSpan()));
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(addressBlock.AsSpan()));
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(tmpBlock.AsSpan()));
            CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(finalBlock.AsSpan()));
        }
    }

    private static byte[] ComputeInitialHash(
        ReadOnlySpan<byte> password,
        ReadOnlySpan<byte> salt,
        ReadOnlySpan<byte> secret,
        ReadOnlySpan<byte> associatedData,
        uint parallelism,
        uint tagLength,
        uint memoryKiB,
        uint iterations)
    {
        var blake = new Blake2b(PrehashDigestLength);
        Span<byte> le4 = stackalloc byte[4];

        WriteUInt32(ref blake, le4, parallelism);
        WriteUInt32(ref blake, le4, tagLength);
        WriteUInt32(ref blake, le4, memoryKiB);
        WriteUInt32(ref blake, le4, iterations);
        WriteUInt32(ref blake, le4, Version);
        WriteUInt32(ref blake, le4, TypeArgon2id);

        WriteUInt32(ref blake, le4, (uint)password.Length);
        blake.Update(password);

        WriteUInt32(ref blake, le4, (uint)salt.Length);
        blake.Update(salt);

        WriteUInt32(ref blake, le4, (uint)secret.Length);
        blake.Update(secret);

        WriteUInt32(ref blake, le4, (uint)associatedData.Length);
        blake.Update(associatedData);

        byte[] h0 = new byte[PrehashDigestLength];
        blake.Final(h0);
        return h0;
    }

    private static void WriteUInt32(ref Blake2b blake, Span<byte> buf, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(buf, value);
        blake.Update(buf);
    }

    private static void NextAddresses(ulong[] addressBlock, ulong[] inputBlock, ulong[] zeroBlock, ulong[] tmpBlock)
    {
        inputBlock[6]++;
        FillBlock(zeroBlock, inputBlock, addressBlock, xorWithPrev: false, tmpBlock);
        FillBlock(zeroBlock, addressBlock, addressBlock, xorWithPrev: false, tmpBlock);
    }

    private static int IndexAlpha(
        int pass, int slice, int index, bool sameLane,
        uint pseudoRand, int segmentLength, int laneLength)
    {
        uint referenceAreaSize;
        if (pass == 0)
        {
            if (slice == 0)
                referenceAreaSize = (uint)(index - 1);
            else if (sameLane)
                referenceAreaSize = (uint)(slice * segmentLength + index - 1);
            else
                referenceAreaSize = (uint)(slice * segmentLength + (index == 0 ? -1 : 0));
        }
        else
        {
            if (sameLane)
                referenceAreaSize = (uint)(laneLength - segmentLength + index - 1);
            else
                referenceAreaSize = (uint)(laneLength - segmentLength + (index == 0 ? -1 : 0));
        }

        ulong relativePosition = pseudoRand;
        relativePosition = (relativePosition * relativePosition) >> 32;
        relativePosition = referenceAreaSize - 1UL - ((referenceAreaSize * relativePosition) >> 32);

        uint startPosition = 0;
        if (pass != 0)
            startPosition = (uint)(slice == SyncPoints - 1 ? 0 : (slice + 1) * segmentLength);

        return (int)(((ulong)startPosition + relativePosition) % (ulong)laneLength);
    }

    private static void FillBlock(
        ReadOnlySpan<ulong> prevBlock,
        ReadOnlySpan<ulong> refBlock,
        Span<ulong> nextBlock,
        bool xorWithPrev,
        Span<ulong> z)
    {
        Span<ulong> r = stackalloc ulong[QWordsInBlock];

        for (int i = 0; i < QWordsInBlock; i++)
        {
            ulong x = prevBlock[i] ^ refBlock[i];
            r[i] = x;
            z[i] = x;
        }

        // Permutacao P nas 8 linhas (16 ulongs cada).
        for (int row = 0; row < 8; row++)
        {
            int o = row * 16;
            Permute(
                ref z[o + 0], ref z[o + 1], ref z[o + 2], ref z[o + 3],
                ref z[o + 4], ref z[o + 5], ref z[o + 6], ref z[o + 7],
                ref z[o + 8], ref z[o + 9], ref z[o + 10], ref z[o + 11],
                ref z[o + 12], ref z[o + 13], ref z[o + 14], ref z[o + 15]);
        }

        // Permutacao P nas 8 colunas (2 ulongs por celula em cada uma das 8 linhas).
        for (int col = 0; col < 8; col++)
        {
            int c = col * 2;
            Permute(
                ref z[0 * 16 + c], ref z[0 * 16 + c + 1],
                ref z[1 * 16 + c], ref z[1 * 16 + c + 1],
                ref z[2 * 16 + c], ref z[2 * 16 + c + 1],
                ref z[3 * 16 + c], ref z[3 * 16 + c + 1],
                ref z[4 * 16 + c], ref z[4 * 16 + c + 1],
                ref z[5 * 16 + c], ref z[5 * 16 + c + 1],
                ref z[6 * 16 + c], ref z[6 * 16 + c + 1],
                ref z[7 * 16 + c], ref z[7 * 16 + c + 1]);
        }

        if (xorWithPrev)
        {
            for (int i = 0; i < QWordsInBlock; i++)
                nextBlock[i] ^= r[i] ^ z[i];
        }
        else
        {
            for (int i = 0; i < QWordsInBlock; i++)
                nextBlock[i] = r[i] ^ z[i];
        }
    }

    private static void Permute(
        ref ulong v0, ref ulong v1, ref ulong v2, ref ulong v3,
        ref ulong v4, ref ulong v5, ref ulong v6, ref ulong v7,
        ref ulong v8, ref ulong v9, ref ulong v10, ref ulong v11,
        ref ulong v12, ref ulong v13, ref ulong v14, ref ulong v15)
    {
        BlaMka(ref v0, ref v4, ref v8, ref v12);
        BlaMka(ref v1, ref v5, ref v9, ref v13);
        BlaMka(ref v2, ref v6, ref v10, ref v14);
        BlaMka(ref v3, ref v7, ref v11, ref v15);

        BlaMka(ref v0, ref v5, ref v10, ref v15);
        BlaMka(ref v1, ref v6, ref v11, ref v12);
        BlaMka(ref v2, ref v7, ref v8, ref v13);
        BlaMka(ref v3, ref v4, ref v9, ref v14);
    }

    private static void BlaMka(ref ulong a, ref ulong b, ref ulong c, ref ulong d)
    {
        a = a + b + 2UL * (a & 0xFFFFFFFFUL) * (b & 0xFFFFFFFFUL);
        d = BitOperations.RotateRight(d ^ a, 32);
        c = c + d + 2UL * (c & 0xFFFFFFFFUL) * (d & 0xFFFFFFFFUL);
        b = BitOperations.RotateRight(b ^ c, 24);
        a = a + b + 2UL * (a & 0xFFFFFFFFUL) * (b & 0xFFFFFFFFUL);
        d = BitOperations.RotateRight(d ^ a, 16);
        c = c + d + 2UL * (c & 0xFFFFFFFFUL) * (d & 0xFFFFFFFFUL);
        b = BitOperations.RotateRight(b ^ c, 63);
    }

    private static void ReadBlockLE(ReadOnlySpan<byte> src, Span<ulong> dst)
    {
        for (int i = 0; i < QWordsInBlock; i++)
            dst[i] = BinaryPrimitives.ReadUInt64LittleEndian(src.Slice(i * 8, 8));
    }

    private static void WriteBlockLE(ReadOnlySpan<ulong> src, Span<byte> dst)
    {
        for (int i = 0; i < QWordsInBlock; i++)
            BinaryPrimitives.WriteUInt64LittleEndian(dst.Slice(i * 8, 8), src[i]);
    }

    /// <summary>Hash de tamanho variavel H'(T, X) definido na RFC 9106 secao 3.3.</summary>
    private static void Blake2bLong(ReadOnlySpan<byte> input, Span<byte> output)
    {
        Span<byte> outLenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(outLenBytes, (uint)output.Length);

        if (output.Length <= 64)
        {
            var b = new Blake2b(output.Length);
            b.Update(outLenBytes);
            b.Update(input);
            b.Final(output);
            return;
        }

        Span<byte> v = stackalloc byte[64];
        Span<byte> vNext = stackalloc byte[64];

        var bInit = new Blake2b(64);
        bInit.Update(outLenBytes);
        bInit.Update(input);
        bInit.Final(v);
        v[..32].CopyTo(output);

        int r = (output.Length + 31) / 32 - 2;
        int outPos = 32;

        for (int i = 2; i <= r; i++)
        {
            var bi = new Blake2b(64);
            bi.Update(v);
            bi.Final(vNext);
            vNext[..32].CopyTo(output.Slice(outPos, 32));
            vNext.CopyTo(v);
            outPos += 32;
        }

        int partial = output.Length - 32 * r;
        var bLast = new Blake2b(partial);
        bLast.Update(v);
        bLast.Final(output.Slice(outPos, partial));

        CryptographicOperations.ZeroMemory(v);
        CryptographicOperations.ZeroMemory(vNext);
    }

    /// <summary>Implementacao Blake2b (sem chave) para digests de 1 a 64 bytes.</summary>
    private struct Blake2b
    {
        private const int BlockSize = 128;

        private static ReadOnlySpan<ulong> IV => new ulong[]
        {
            0x6a09e667f3bcc908UL, 0xbb67ae8584caa73bUL,
            0x3c6ef372fe94f82bUL, 0xa54ff53a5f1d36f1UL,
            0x510e527fade682d1UL, 0x9b05688c2b3e6c1fUL,
            0x1f83d9abfb41bd6bUL, 0x5be0cd19137e2179UL
        };

        private static ReadOnlySpan<byte> Sigma => new byte[]
        {
            0,  1,  2,  3,  4,  5,  6,  7,  8,  9, 10, 11, 12, 13, 14, 15,
            14, 10,  4,  8,  9, 15, 13,  6,  1, 12,  0,  2, 11,  7,  5,  3,
            11,  8, 12,  0,  5,  2, 15, 13, 10, 14,  3,  6,  7,  1,  9,  4,
            7,  9,  3,  1, 13, 12, 11, 14,  2,  6,  5, 10,  4,  0, 15,  8,
            9,  0,  5,  7,  2,  4, 10, 15, 14,  1, 11, 12,  6,  8,  3, 13,
            2, 12,  6, 10,  0, 11,  8,  3,  4, 13,  7,  5, 15, 14,  1,  9,
            12,  5,  1, 15, 14, 13,  4, 10,  0,  7,  6,  3,  9,  2,  8, 11,
            13, 11,  7, 14, 12,  1,  3,  9,  5,  0, 15,  4,  8,  6,  2, 10,
            6, 15, 14,  9, 11,  3,  0,  8, 12,  2, 13,  7,  1,  4, 10,  5,
            10,  2,  8,  4,  7,  6,  1,  5, 15, 11,  9, 14,  3, 12, 13,  0,
            0,  1,  2,  3,  4,  5,  6,  7,  8,  9, 10, 11, 12, 13, 14, 15,
            14, 10,  4,  8,  9, 15, 13,  6,  1, 12,  0,  2, 11,  7,  5,  3
        };

        private ulong _h0, _h1, _h2, _h3, _h4, _h5, _h6, _h7;
        private ulong _t0, _t1;
        private int _bufPos;
        private readonly int _outLen;
        private readonly byte[] _buf;

        public Blake2b(int outLen)
        {
            if (outLen < 1 || outLen > 64)
                throw new ArgumentOutOfRangeException(nameof(outLen));

            _outLen = outLen;
            _buf = new byte[BlockSize];
            _bufPos = 0;
            _t0 = 0;
            _t1 = 0;

            var iv = IV;
            _h0 = iv[0] ^ (0x01010000UL ^ (ulong)outLen);
            _h1 = iv[1];
            _h2 = iv[2];
            _h3 = iv[3];
            _h4 = iv[4];
            _h5 = iv[5];
            _h6 = iv[6];
            _h7 = iv[7];
        }

        public void Update(ReadOnlySpan<byte> data)
        {
            int offset = 0;
            while (offset < data.Length)
            {
                if (_bufPos == BlockSize)
                {
                    AddCounter(BlockSize);
                    Compress(_buf, isLast: false);
                    _bufPos = 0;
                }

                int take = Math.Min(BlockSize - _bufPos, data.Length - offset);
                data.Slice(offset, take).CopyTo(_buf.AsSpan(_bufPos, take));
                _bufPos += take;
                offset += take;
            }
        }

        public void Final(Span<byte> output)
        {
            AddCounter((ulong)_bufPos);
            _buf.AsSpan(_bufPos).Clear();
            Compress(_buf, isLast: true);

            Span<byte> full = stackalloc byte[64];
            BinaryPrimitives.WriteUInt64LittleEndian(full[0..8], _h0);
            BinaryPrimitives.WriteUInt64LittleEndian(full[8..16], _h1);
            BinaryPrimitives.WriteUInt64LittleEndian(full[16..24], _h2);
            BinaryPrimitives.WriteUInt64LittleEndian(full[24..32], _h3);
            BinaryPrimitives.WriteUInt64LittleEndian(full[32..40], _h4);
            BinaryPrimitives.WriteUInt64LittleEndian(full[40..48], _h5);
            BinaryPrimitives.WriteUInt64LittleEndian(full[48..56], _h6);
            BinaryPrimitives.WriteUInt64LittleEndian(full[56..64], _h7);
            full[.._outLen].CopyTo(output);

            CryptographicOperations.ZeroMemory(_buf);
            CryptographicOperations.ZeroMemory(full);
        }

        private void AddCounter(ulong inc)
        {
            _t0 += inc;
            if (_t0 < inc) _t1++;
        }

        private void Compress(ReadOnlySpan<byte> block, bool isLast)
        {
            Span<ulong> m = stackalloc ulong[16];
            for (int i = 0; i < 16; i++)
                m[i] = BinaryPrimitives.ReadUInt64LittleEndian(block.Slice(i * 8, 8));

            var iv = IV;
            ulong v0 = _h0, v1 = _h1, v2 = _h2, v3 = _h3;
            ulong v4 = _h4, v5 = _h5, v6 = _h6, v7 = _h7;
            ulong v8 = iv[0], v9 = iv[1], v10 = iv[2], v11 = iv[3];
            ulong v12 = iv[4] ^ _t0;
            ulong v13 = iv[5] ^ _t1;
            ulong v14 = isLast ? ~iv[6] : iv[6];
            ulong v15 = iv[7];

            var sigma = Sigma;
            for (int r = 0; r < 12; r++)
            {
                int s = r * 16;
                G(ref v0, ref v4, ref v8, ref v12, m[sigma[s + 0]], m[sigma[s + 1]]);
                G(ref v1, ref v5, ref v9, ref v13, m[sigma[s + 2]], m[sigma[s + 3]]);
                G(ref v2, ref v6, ref v10, ref v14, m[sigma[s + 4]], m[sigma[s + 5]]);
                G(ref v3, ref v7, ref v11, ref v15, m[sigma[s + 6]], m[sigma[s + 7]]);
                G(ref v0, ref v5, ref v10, ref v15, m[sigma[s + 8]], m[sigma[s + 9]]);
                G(ref v1, ref v6, ref v11, ref v12, m[sigma[s + 10]], m[sigma[s + 11]]);
                G(ref v2, ref v7, ref v8, ref v13, m[sigma[s + 12]], m[sigma[s + 13]]);
                G(ref v3, ref v4, ref v9, ref v14, m[sigma[s + 14]], m[sigma[s + 15]]);
            }

            _h0 ^= v0 ^ v8;
            _h1 ^= v1 ^ v9;
            _h2 ^= v2 ^ v10;
            _h3 ^= v3 ^ v11;
            _h4 ^= v4 ^ v12;
            _h5 ^= v5 ^ v13;
            _h6 ^= v6 ^ v14;
            _h7 ^= v7 ^ v15;
        }

        private static void G(ref ulong a, ref ulong b, ref ulong c, ref ulong d, ulong x, ulong y)
        {
            a = a + b + x;
            d = BitOperations.RotateRight(d ^ a, 32);
            c = c + d;
            b = BitOperations.RotateRight(b ^ c, 24);
            a = a + b + y;
            d = BitOperations.RotateRight(d ^ a, 16);
            c = c + d;
            b = BitOperations.RotateRight(b ^ c, 63);
        }
    }
}
