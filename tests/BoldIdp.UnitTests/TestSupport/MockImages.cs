using System.IO.Compression;

namespace BoldIdp.UnitTests.TestSupport;

/// <summary>Mock image bytes for converter tests: solid-colour RGB PNG and uncompressed multi-page TIFF, built by hand so no image library is needed.</summary>
public static class MockImages
{
    public static byte[] Png(int width, int height)
    {
        var raw = new byte[(width * 3 + 1) * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var i = y * (width * 3 + 1) + 1 + x * 3;
                raw[i] = 200; raw[i + 1] = 40; raw[i + 2] = 40;
            }

        using var idat = new MemoryStream();
        using (var z = new ZLibStream(idat, CompressionLevel.Fastest, leaveOpen: true)) z.Write(raw);

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        WriteBe(ihdr, 0, width); WriteBe(ihdr, 4, height);
        ihdr[8] = 8; ihdr[9] = 2;
        Chunk(png, "IHDR", ihdr);
        Chunk(png, "IDAT", idat.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    public static byte[] Tiff(params (int Width, int Height)[] frames)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write((byte)'I'); w.Write((byte)'I'); w.Write((ushort)42); w.Write(0u);
        var patchNextIfd = 4L;

        foreach (var (width, height) in frames)
        {
            var dataOffset = (uint)ms.Position;
            var data = new byte[width * height * 3];
            Array.Fill(data, (byte)180);
            w.Write(data);
            if (ms.Position % 2 == 1) w.Write((byte)0);

            var bitsOffset = (uint)ms.Position;
            w.Write((ushort)8); w.Write((ushort)8); w.Write((ushort)8);

            var ifdOffset = (uint)ms.Position;
            var end = ms.Position;
            ms.Position = patchNextIfd; w.Write(ifdOffset); ms.Position = end;

            (ushort Tag, ushort Type, uint Value)[] entries =
            [
                (256, 4, (uint)width), (257, 4, (uint)height), (258, 3, bitsOffset), (259, 3, 1), (262, 3, 2),
                (273, 4, dataOffset), (277, 3, 3), (278, 4, (uint)height), (279, 4, (uint)data.Length)
            ];
            w.Write((ushort)entries.Length);
            foreach (var (tag, type, value) in entries)
            {
                w.Write(tag); w.Write(type);
                w.Write(tag == 258 ? 3u : 1u);
                w.Write(value);
            }

            patchNextIfd = ms.Position;
            w.Write(0u);
        }

        return ms.ToArray();
    }

    private static void WriteBe(byte[] b, int at, int v) { b[at] = (byte)(v >> 24); b[at + 1] = (byte)(v >> 16); b[at + 2] = (byte)(v >> 8); b[at + 3] = (byte)v; }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4]; WriteBe(len, 0, data.Length); s.Write(len);
        var body = new byte[4 + data.Length];
        for (var i = 0; i < 4; i++) body[i] = (byte)type[i];
        data.CopyTo(body, 4);
        s.Write(body);
        var crc = new byte[4]; WriteBe(crc, 0, (int)Crc32(body)); s.Write(crc);
    }

    private static uint Crc32(byte[] bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }
}
