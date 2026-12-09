using System.Buffers.Binary;
using System.Text;

namespace PCOptimizer.Core.Recovery;

/// <summary>
/// Confere se um ficheiro recuperado está inteiro, pela estrutura do formato (não abre o ficheiro no programa certo).
/// "Ok" quer dizer que a estrutura está completa; "Damaged" que está cortado ou com partes trocadas.
/// </summary>
public static class FileIntegrityCheck
{
    const long MaxWhole = 128L << 20; // JPEG e PNG leem-se inteiros; acima disto não se verifica

    public static FileIntegrity Check(string path)
    {
        try
        {
            using var s = File.OpenRead(path);
            return Check(s, Path.GetExtension(path));
        }
        catch { return FileIntegrity.Damaged; }
    }

    public static FileIntegrity Check(Stream s, string ext)
    {
        try
        {
            return ext.ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" => Jpeg(s),
                ".png" => Png(s),
                ".pdf" => Pdf(s),
                ".zip" or ".docx" or ".xlsx" or ".pptx" or ".odt" or ".ods" or ".odp" or ".epub" => Zip(s),
                ".mp4" or ".mov" or ".m4v" or ".3gp" or ".m4a" or ".heic" => Mp4(s),
                ".gif" => Gif(s),
                ".bmp" => Bmp(s),
                ".7z" => SevenZip(s),
                _ => FileIntegrity.NotChecked,
            };
        }
        catch { return FileIntegrity.Damaged; }
    }

    static FileIntegrity Of(bool ok) => ok ? FileIntegrity.Ok : FileIntegrity.Damaged;

    static byte[]? ReadAll(Stream s)
    {
        if (s.Length > MaxWhole) return null;
        var data = new byte[s.Length];
        s.Position = 0;
        s.ReadExactly(data);
        return data;
    }

    static byte[] ReadAt(Stream s, long offset, int count)
    {
        var b = new byte[count];
        s.Position = offset;
        s.ReadExactly(b);
        return b;
    }

    static FileIntegrity Jpeg(Stream s)
    {
        var d = ReadAll(s);
        if (d is null) return FileIntegrity.NotChecked;
        return Of(d.Length > 4 && d[0] == 0xFF && d[1] == 0xD8 && Carver.JpegLength(d) > 0);
    }

    static FileIntegrity Png(Stream s)
    {
        var d = ReadAll(s);
        if (d is null) return FileIntegrity.NotChecked;
        if (d.Length < 33 || !d.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return FileIntegrity.Damaged;
        var p = 8;
        while (p + 12 <= d.Length)
        {
            var len = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(p));
            if (len > int.MaxValue || p + 12L + len > d.Length) return FileIntegrity.Damaged;
            // cada pedaço do PNG traz um CRC: se o conteúdo foi trocado por outro ficheiro, não bate certo
            var crc = Crc32(d.AsSpan(p + 4, 4 + (int)len));
            if (crc != BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(p + 8 + (int)len))) return FileIntegrity.Damaged;
            if (d.AsSpan(p + 4, 4).SequenceEqual("IEND"u8)) return FileIntegrity.Ok;
            p += 12 + (int)len;
        }
        return FileIntegrity.Damaged;
    }

    static FileIntegrity Pdf(Stream s)
    {
        if (s.Length < 20) return FileIntegrity.Damaged;
        var head = ReadAt(s, 0, 5);
        var tail = ReadAt(s, Math.Max(0, s.Length - 1024), (int)Math.Min(1024, s.Length));
        return Of(head.AsSpan().SequenceEqual("%PDF-"u8) && tail.AsSpan().LastIndexOf("%%EOF"u8) >= 0);
    }

    static FileIntegrity Zip(Stream s)
    {
        if (s.Length < 22) return FileIntegrity.Damaged;
        var take = (int)Math.Min(s.Length, 65557);
        var tail = ReadAt(s, s.Length - take, take);
        var i = tail.AsSpan().LastIndexOf((ReadOnlySpan<byte>)[0x50, 0x4B, 0x05, 0x06]);
        if (i < 0 || i + 22 > tail.Length) return FileIntegrity.Damaged;
        var size = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i + 12));
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i + 16));
        if (offset == 0xFFFFFFFF) return FileIntegrity.Ok; // zip64: não se verifica mais
        if (offset + (long)size > s.Length) return FileIntegrity.Damaged;
        return Of(ReadAt(s, offset, 4).AsSpan().SequenceEqual((ReadOnlySpan<byte>)[0x50, 0x4B, 0x01, 0x02]) || size == 0);
    }

    static FileIntegrity Mp4(Stream s)
    {
        long p = 0;
        var any = false;
        while (p + 8 <= s.Length)
        {
            var h = ReadAt(s, p, (int)Math.Min(16, s.Length - p));
            long size = BinaryPrimitives.ReadUInt32BigEndian(h);
            if (size == 1 && h.Length >= 16) size = BinaryPrimitives.ReadInt64BigEndian(h.AsSpan(8));
            if (size == 0) size = s.Length - p; // até ao fim
            if (size < 8 || p + size > s.Length) return FileIntegrity.Damaged;
            p += size;
            any = true;
        }
        return Of(any && p == s.Length);
    }

    static FileIntegrity Gif(Stream s)
    {
        if (s.Length < 14) return FileIntegrity.Damaged;
        var head = ReadAt(s, 0, 4);
        var tail = ReadAt(s, Math.Max(0, s.Length - 16), (int)Math.Min(16, s.Length));
        var last = tail.Length - 1;
        while (last > 0 && tail[last] == 0) last--;
        return Of(head.AsSpan().SequenceEqual("GIF8"u8) && tail[last] == 0x3B);
    }

    static FileIntegrity Bmp(Stream s)
    {
        if (s.Length < 54) return FileIntegrity.Damaged;
        var h = ReadAt(s, 0, 6);
        return Of(h[0] == 'B' && h[1] == 'M' && BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(2)) <= s.Length);
    }

    static FileIntegrity SevenZip(Stream s)
    {
        if (s.Length < 32) return FileIntegrity.Damaged;
        var h = ReadAt(s, 0, 32);
        if (!h.AsSpan(0, 6).SequenceEqual((ReadOnlySpan<byte>)[0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C])) return FileIntegrity.Damaged;
        var end = 32 + BinaryPrimitives.ReadInt64LittleEndian(h.AsSpan(12)) + BinaryPrimitives.ReadInt64LittleEndian(h.AsSpan(20));
        return Of(end <= s.Length);
    }

    static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        var c = 0xFFFFFFFF;
        foreach (var b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFF;
    }

    /// <summary>Texto simples para mostrar na pré-visualização (as primeiras linhas), ou null se o ficheiro não for texto.</summary>
    public static string? TextPreview(ReadOnlySpan<byte> data, string ext)
    {
        if (ext.ToLowerInvariant() is not (".txt" or ".csv" or ".md" or ".log" or ".json" or ".xml" or ".html" or ".htm" or ".cs" or ".py" or ".js" or ".ts" or ".ini" or ".cfg" or ".yml" or ".yaml" or ".sql"))
            return null;
        var head = data[..Math.Min(data.Length, 4096)];
        if (head.IndexOf((byte)0) >= 0) return null; // tem zeros: não é texto
        return Encoding.UTF8.GetString(head);
    }
}
