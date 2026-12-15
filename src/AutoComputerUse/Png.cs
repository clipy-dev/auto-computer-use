using System.Buffers.Binary;
using System.IO.Compression;

namespace AutoComputerUse;

/// <summary>Minimal, dependency-free PNG encoder (RGB 8-bit, adaptive Sub/Up filtering).</summary>
public static class Png
{
    static readonly uint[] Crc = BuildCrc();

    public static byte[] Encode(Bitmap32 bmp)
    {
        int w = bmp.W, h = bmp.H, stride = w * 3;
        var raw = new byte[(stride + 1) * h];
        var cur = new byte[stride];
        var prev = new byte[stride];
        var sub = new byte[stride];
        var up = new byte[stride];

        for (int y = 0; y < h; y++)
        {
            int s = y * w * 4;
            for (int x = 0, o = 0; x < w; x++, s += 4)
            {
                cur[o++] = bmp.Px[s + 2]; // R
                cur[o++] = bmp.Px[s + 1]; // G
                cur[o++] = bmp.Px[s];     // B
            }
            long sumSub = 0, sumUp = 0;
            for (int i = 0; i < stride; i++)
            {
                byte a = i >= 3 ? cur[i - 3] : (byte)0;
                sub[i] = (byte)(cur[i] - a);
                up[i] = (byte)(cur[i] - prev[i]);
                sumSub += (sbyte)sub[i] < 0 ? -(sbyte)sub[i] : sub[i];
                sumUp += (sbyte)up[i] < 0 ? -(sbyte)up[i] : up[i];
            }
            int ro = y * (stride + 1);
            bool useUp = y > 0 && sumUp < sumSub;
            raw[ro] = (byte)(useUp ? 2 : 1);
            Buffer.BlockCopy(useUp ? up : sub, 0, raw, ro + 1, stride);
            (prev, cur) = (cur, prev);
        }

        using var idat = new MemoryStream();
        using (var z = new ZLibStream(idat, CompressionLevel.Fastest, leaveOpen: true))
            z.Write(raw);

        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, w);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), h);
        ihdr[8] = 8; ihdr[9] = 2; // 8-bit truecolor
        Chunk(ms, "IHDR", ihdr);
        Chunk(ms, "IDAT", idat.ToArray());
        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }

    static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        var t = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(t);
        s.Write(data);
        uint c = 0xFFFFFFFF;
        foreach (var b in t) c = Crc[(c ^ b) & 0xFF] ^ (c >> 8);
        foreach (var b in data) c = Crc[(c ^ b) & 0xFF] ^ (c >> 8);
        BinaryPrimitives.WriteUInt32BigEndian(len, c ^ 0xFFFFFFFF);
        s.Write(len);
    }

    static uint[] BuildCrc()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }
}
