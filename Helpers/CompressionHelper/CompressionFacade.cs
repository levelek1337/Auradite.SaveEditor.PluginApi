using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Auradite.PluginApi;
using BrotliSharpLib;
using ZstdSharp;

namespace CompressionHelper
{
    public enum CompressionKind
    {
        Unknown = 0,
        GZip = 1,
        Zlib = 2,
        Lz4Frame = 3,
        Lz4Block = 4,
        Zstd = 5,
        Brotli = 6
    }

    public sealed class CompressionFacade : ISaveHelper
    {
        public static readonly Guid CompressionHelperId = new Guid("D3C0A001-4E7A-4F88-9B12-4445434F4D50");
        public static readonly CompressionFacade Instance = new CompressionFacade();

        private const int DefaultMaxOutputSize = 64 * 1024 * 1024;

        public Guid HelperId => CompressionHelperId;
        public string Name => "CompressionHelper";
        public string Version => "1.0.0";

        public CompressionKind DetectFormat(byte[] data)
        {
            if (data == null || data.Length < 2)
                return CompressionKind.Unknown;

            // GZip: 1F 8B
            if (data[0] == 0x1F && data[1] == 0x8B)
                return CompressionKind.GZip;

            // Zlib: 78 01 / 78 5E / 78 9C / 78 DA
            if (data[0] == 0x78 && (data[1] == 0x01 || data[1] == 0x5E || data[1] == 0x9C || data[1] == 0xDA))
                return CompressionKind.Zlib;

            // Zstd: 28 B5 2F FD (little-endian 0xFD2FB528)
            if (data.Length >= 4 && data[0] == 0x28 && data[1] == 0xB5 && data[2] == 0x2F && data[3] == 0xFD)
                return CompressionKind.Zstd;

            // LZ4 Frame: 04 22 4D 18 (little-endian 0x184D2204)
            if (data.Length >= 4 && data[0] == 0x04 && data[1] == 0x22 && data[2] == 0x4D && data[3] == 0x18)
                return CompressionKind.Lz4Frame;

            return CompressionKind.Unknown;
        }

        public bool TryDecompressAuto(byte[] input, out byte[] output, out CompressionKind detectedKind)
        {
            output = null;
            detectedKind = DetectFormat(input);

            if (input == null || input.Length == 0)
                return false;

            if (detectedKind != CompressionKind.Unknown)
            {
                try
                {
                    output = Decompress(input, detectedKind);
                    return output != null;
                }
                catch
                {
                    output = null;
                    return false;
                }
            }

            return false;
        }

        public byte[] Decompress(byte[] data, CompressionKind kind)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));

            switch (kind)
            {
                case CompressionKind.GZip:
                    return DecompressGZip(data);
                case CompressionKind.Zlib:
                    return DecompressZlib(data);
                case CompressionKind.Lz4Frame:
                    return DecompressLz4Frame(data);
                case CompressionKind.Lz4Block:
                    return DecompressLz4Block(data);
                case CompressionKind.Zstd:
                    return DecompressZstd(data);
                case CompressionKind.Brotli:
                    return DecompressBrotli(data);
                default:
                    throw new NotSupportedException("Unsupported compression format: " + kind);
            }
        }

        public byte[] Compress(byte[] data, CompressionKind kind)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));

            switch (kind)
            {
                case CompressionKind.GZip:
                    return CompressGZip(data);
                case CompressionKind.Zlib:
                    return CompressZlib(data);
                case CompressionKind.Lz4Frame:
                    return CompressLz4Frame(data);
                case CompressionKind.Lz4Block:
                    return CompressLz4Block(data);
                case CompressionKind.Zstd:
                    return CompressZstd(data);
                case CompressionKind.Brotli:
                    return CompressBrotli(data);
                default:
                    return data;
            }
        }

        public byte[] Compress(string data, CompressionKind kind, Encoding encoding = null)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            byte[] raw = (encoding ?? Encoding.UTF8).GetBytes(data);
            return Compress(raw, kind);
        }

        public string DecompressString(byte[] data, CompressionKind kind, Encoding encoding = null)
        {
            byte[] unpacked = Decompress(data, kind);
            return (encoding ?? Encoding.UTF8).GetString(unpacked);
        }

        public string CompressToBase64(byte[] data, CompressionKind kind)
        {
            return Convert.ToBase64String(Compress(data, kind));
        }

        public string CompressToBase64(string data, CompressionKind kind, Encoding encoding = null)
        {
            return Convert.ToBase64String(Compress(data, kind, encoding));
        }

        public byte[] DecompressFromBase64(string base64, CompressionKind kind)
        {
            if (base64 == null) throw new ArgumentNullException(nameof(base64));
            byte[] compressed = Convert.FromBase64String(base64.Trim());
            return Decompress(compressed, kind);
        }

        public string DecompressFromBase64String(string base64, CompressionKind kind, Encoding encoding = null)
        {
            byte[] unpacked = DecompressFromBase64(base64, kind);
            return (encoding ?? Encoding.UTF8).GetString(unpacked);
        }

        public bool TryDecompressFromBase64Auto(string base64, out byte[] output, out CompressionKind detectedKind)
        {
            output = null;
            detectedKind = CompressionKind.Unknown;
            if (string.IsNullOrWhiteSpace(base64))
                return false;

            try
            {
                byte[] compressed = Convert.FromBase64String(base64.Trim());
                return TryDecompressAuto(compressed, out output, out detectedKind);
            }
            catch
            {
                return false;
            }
        }

        #region GZip

        public byte[] DecompressGZip(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var gz = new GZipStream(ms, CompressionMode.Decompress))
            using (var outMs = new MemoryStream())
            {
                gz.CopyTo(outMs);
                return outMs.ToArray();
            }
        }

        public byte[] CompressGZip(byte[] raw)
        {
            using (var outMs = new MemoryStream())
            {
                using (var gz = new GZipStream(outMs, CompressionLevel.Optimal, true))
                    gz.Write(raw, 0, raw.Length);
                return outMs.ToArray();
            }
        }

        #endregion

        #region Zlib

        public byte[] DecompressZlib(byte[] data)
        {
            if (data.Length <= 6)
                throw new InvalidDataException("Zlib stream too short.");

            using (var ms = new MemoryStream(data, 2, data.Length - 2))
            using (var df = new DeflateStream(ms, CompressionMode.Decompress))
            using (var outMs = new MemoryStream())
            {
                df.CopyTo(outMs);
                return outMs.ToArray();
            }
        }

        public byte[] CompressZlib(byte[] raw)
        {
            using (var outMs = new MemoryStream())
            {
                outMs.WriteByte(0x78);
                outMs.WriteByte(0x9C);
                using (var df = new DeflateStream(outMs, CompressionLevel.Optimal, true))
                    df.Write(raw, 0, raw.Length);

                uint adler = ComputeAdler32(raw);
                outMs.WriteByte((byte)((adler >> 24) & 0xFF));
                outMs.WriteByte((byte)((adler >> 16) & 0xFF));
                outMs.WriteByte((byte)((adler >> 8) & 0xFF));
                outMs.WriteByte((byte)(adler & 0xFF));
                return outMs.ToArray();
            }
        }

        private static uint ComputeAdler32(byte[] data)
        {
            const uint mod = 65521;
            uint a = 1, b = 0;
            for (int i = 0; i < data.Length; i++)
            {
                a = (a + data[i]) % mod;
                b = (b + a) % mod;
            }
            return (b << 16) | a;
        }

        #endregion

        #region Zstd (ZstdSharp)

        public byte[] DecompressZstd(byte[] data)
        {
            using (var decompressor = new Decompressor())
            {
                return decompressor.Unwrap(data).ToArray();
            }
        }

        public byte[] CompressZstd(byte[] raw, int level = 3)
        {
            using (var compressor = new Compressor(level))
            {
                return compressor.Wrap(raw).ToArray();
            }
        }

        #endregion

        #region Brotli (BrotliSharpLib)

        public byte[] DecompressBrotli(byte[] data)
        {
            return Brotli.DecompressBuffer(data, 0, data.Length);
        }

        public byte[] CompressBrotli(byte[] raw, int quality = 5)
        {
            return Brotli.CompressBuffer(raw, 0, raw.Length, quality);
        }

        #endregion

        #region LZ4 (Frame & Raw Block)

        public byte[] DecompressLz4Frame(byte[] data, int maxOutputSize = DefaultMaxOutputSize)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (data.Length < 7) throw new InvalidDataException("LZ4 frame too short.");
            if (data[0] != 0x04 || data[1] != 0x22 || data[2] != 0x4D || data[3] != 0x18)
                throw new InvalidDataException("Invalid LZ4 frame magic.");

            int pos = 4;
            byte flg = data[pos++];
            byte bd = data[pos++];
            _ = bd;

            bool hasContentSize = (flg & 0x08) != 0;
            bool hasDictId = (flg & 0x01) != 0;
            bool hasBlockChecksum = (flg & 0x10) != 0;

            if (hasContentSize)
            {
                if (pos + 8 > data.Length) throw new InvalidDataException("Truncated LZ4 frame content size.");
                pos += 8;
            }
            if (hasDictId)
            {
                if (pos + 4 > data.Length) throw new InvalidDataException("Truncated LZ4 frame dict ID.");
                pos += 4;
            }

            if (pos >= data.Length) throw new InvalidDataException("Truncated LZ4 frame header checksum.");
            pos++; // HC byte

            using (var outMs = new MemoryStream())
            {
                while (pos + 4 <= data.Length)
                {
                    uint blockSizeRaw = (uint)(data[pos] | (data[pos + 1] << 8) | (data[pos + 2] << 16) | (data[pos + 3] << 24));
                    pos += 4;

                    if (blockSizeRaw == 0)
                        break; // EndMark

                    bool isUncompressed = (blockSizeRaw & 0x80000000u) != 0;
                    int blockSize = (int)(blockSizeRaw & 0x7FFFFFFFu);
                    if (blockSize < 0 || pos + blockSize > data.Length)
                        throw new InvalidDataException("Truncated LZ4 frame block.");

                    if (isUncompressed)
                    {
                        if (outMs.Length + blockSize > maxOutputSize)
                            throw new InvalidDataException("LZ4 frame output exceeds limit.");
                        outMs.Write(data, pos, blockSize);
                    }
                    else
                    {
                        byte[] block = new byte[blockSize];
                        Buffer.BlockCopy(data, pos, block, 0, blockSize);
                        byte[] unpacked = DecompressLz4Block(block, maxOutputSize - (int)outMs.Length);
                        outMs.Write(unpacked, 0, unpacked.Length);
                    }

                    pos += blockSize;
                    if (hasBlockChecksum)
                    {
                        if (pos + 4 > data.Length) throw new InvalidDataException("Truncated LZ4 block checksum.");
                        pos += 4;
                    }
                }

                return outMs.ToArray();
            }
        }

        public byte[] CompressLz4Frame(byte[] raw)
        {
            if (raw == null) throw new ArgumentNullException(nameof(raw));
            byte[] block = CompressLz4Block(raw);

            using (var ms = new MemoryStream(block.Length + 16))
            {
                // Magic 0x184D2204
                ms.WriteByte(0x04);
                ms.WriteByte(0x22);
                ms.WriteByte(0x4D);
                ms.WriteByte(0x18);

                // FLG = 0x60 (version 01, B.Indep=1), BD = 0x70 (4MB max block)
                byte flg = 0x60;
                byte bd = 0x70;
                ms.WriteByte(flg);
                ms.WriteByte(bd);

                // Header checksum (xxHash32 >> 8) & 0xFF of [flg, bd]
                byte hc = (byte)((XxHash32(new[] { flg, bd }) >> 8) & 0xFF);
                ms.WriteByte(hc);

                // Block size (little-endian)
                uint bSize = (uint)block.Length;
                ms.WriteByte((byte)(bSize & 0xFF));
                ms.WriteByte((byte)((bSize >> 8) & 0xFF));
                ms.WriteByte((byte)((bSize >> 16) & 0xFF));
                ms.WriteByte((byte)((bSize >> 24) & 0xFF));
                ms.Write(block, 0, block.Length);

                // EndMark (0x00000000)
                ms.WriteByte(0);
                ms.WriteByte(0);
                ms.WriteByte(0);
                ms.WriteByte(0);

                return ms.ToArray();
            }
        }

        public byte[] DecompressLz4Block(byte[] src, int limit = DefaultMaxOutputSize)
        {
            if (src == null) throw new ArgumentNullException(nameof(src));
            if (src.Length == 0) return new byte[0];

            var outList = new List<byte>(Math.Min(limit, src.Length * 4));
            int i = 0;
            int n = src.Length;

            while (i < n)
            {
                byte token = src[i++];
                int litLen = token >> 4;
                if (litLen == 15)
                {
                    byte b;
                    do
                    {
                        if (i >= n)
                            throw new InvalidDataException("LZ4 block truncated reading literal length.");
                        b = src[i++];
                        litLen += b;
                    } while (b == 255);
                }

                if (i + litLen > n)
                    throw new InvalidDataException("LZ4 literals run past end of block.");
                if (outList.Count + litLen > limit)
                    throw new InvalidDataException($"LZ4 output exceeds limit ({limit} bytes).");

                for (int k = 0; k < litLen; k++)
                    outList.Add(src[i++]);

                if (i == n)
                    break;

                if (i + 2 > n)
                    throw new InvalidDataException("LZ4 block truncated reading match offset.");

                int offset = src[i] | (src[i + 1] << 8);
                i += 2;

                int matchLen = token & 0x0F;
                if (matchLen == 15)
                {
                    byte b;
                    do
                    {
                        if (i >= n)
                            throw new InvalidDataException("LZ4 block truncated reading match length.");
                        b = src[i++];
                        matchLen += b;
                    } while (b == 255);
                }
                matchLen += 4;

                if (offset == 0 || offset > outList.Count)
                    throw new InvalidDataException($"LZ4 invalid match offset {offset}.");
                if (outList.Count + matchLen > limit)
                    throw new InvalidDataException($"LZ4 output exceeds limit ({limit} bytes).");

                int start = outList.Count - offset;
                for (int k = 0; k < matchLen; k++)
                    outList.Add(outList[start + k]);
            }

            return outList.ToArray();
        }

        public byte[] CompressLz4Block(byte[] src)
        {
            if (src == null) throw new ArgumentNullException(nameof(src));
            int n = src.Length;
            if (n == 0) return new byte[0];

            var outStream = new MemoryStream(n);
            int anchor = 0;
            int p = 0;
            int lastMatch = n - 12;
            int endMatch = n - 5;
            var table = new Dictionary<int, int>();

            while (p < lastMatch)
            {
                int key = src[p] | (src[p + 1] << 8) | (src[p + 2] << 16) | (src[p + 3] << 24);
                bool found = table.TryGetValue(key, out int c);
                table[key] = p;

                if (!found || (p - c) > 65535 || (p - c) <= 0)
                {
                    p++;
                    continue;
                }

                int ml = 4;
                int cap = endMatch - p;
                while (ml < cap && src[c + ml] == src[p + ml])
                    ml++;

                int lit = p - anchor;
                byte token = (byte)((Math.Min(lit, 15) << 4) | Math.Min(ml - 4, 15));
                outStream.WriteByte(token);

                if (lit >= 15)
                    WriteLz4Length(outStream, lit - 15);
                if (lit > 0)
                    outStream.Write(src, anchor, lit);

                int offset = p - c;
                outStream.WriteByte((byte)(offset & 0xFF));
                outStream.WriteByte((byte)((offset >> 8) & 0xFF));

                if (ml - 4 >= 15)
                    WriteLz4Length(outStream, ml - 19);

                p += ml;
                anchor = p;
                if (p - 2 < lastMatch)
                {
                    int tailKey = src[p - 2] | (src[p - 1] << 8) | (src[p] << 16) | (src[p + 1] << 24);
                    table[tailKey] = p - 2;
                }
            }

            int lastLit = n - anchor;
            outStream.WriteByte((byte)(Math.Min(lastLit, 15) << 4));
            if (lastLit >= 15)
                WriteLz4Length(outStream, lastLit - 15);
            if (lastLit > 0)
                outStream.Write(src, anchor, lastLit);

            return outStream.ToArray();
        }

        private static void WriteLz4Length(MemoryStream ms, int len)
        {
            while (len >= 255)
            {
                ms.WriteByte(255);
                len -= 255;
            }
            ms.WriteByte((byte)len);
        }

        private static uint XxHash32(byte[] input)
        {
            const uint p1 = 2654435761u;
            const uint p2 = 2246822519u;
            const uint p3 = 3266489917u;
            const uint p5 = 374761393u;

            uint h32 = p5 + (uint)input.Length;
            for (int i = 0; i < input.Length; i++)
            {
                h32 += input[i] * p5;
                h32 = ((h32 << 11) | (h32 >> 21)) * p1;
            }
            h32 ^= h32 >> 15;
            h32 *= p2;
            h32 ^= h32 >> 13;
            h32 *= p3;
            h32 ^= h32 >> 16;
            return h32;
        }

        #endregion
    }
}
