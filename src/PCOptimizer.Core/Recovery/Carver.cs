using System.Buffers.Binary;
using System.Text;
using PCOptimizer.Core.Util;

namespace PCOptimizer.Core.Recovery;

/// <summary>
/// Procura profunda: percorre o espaço livre à procura do início de ficheiros conhecidos e mede-os pela estrutura do
/// próprio formato (caixas do MP4, segmentos do JPEG, tamanho no cabeçalho do BMP/7z/SQLite/RIFF, rodapé do PNG/PDF/ZIP).
/// Serve quando o registo do ficheiro já se perdeu, ou em discos que não são NTFS. Perde o nome e a pasta originais e só
/// apanha ficheiros que estavam seguidos no disco (sem fragmentos).
/// </summary>
public static class Carver
{
    delegate bool HeadCheck(ReadOnlySpan<byte> head);

    sealed record Sig(string Ext, byte[] Magic, int Offset, long MaxLength, HeadCheck? Check = null);

    static readonly Sig[] Sigs =
    [
        // JPEG: o 4.º byte tem de ser um marcador válido (APPn, DQT, SOFn...), senão é só um acaso de 3 bytes
        new("jpg", [0xFF, 0xD8, 0xFF], 0, 64L << 20, h => h[3] >= 0xC0 && h[3] != 0xFF && h[3] != 0xD8),
        new("png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], 0, 64L << 20, h => h.Slice(12, 4).SequenceEqual("IHDR"u8)),
        new("pdf", "%PDF-"u8.ToArray(), 0, 256L << 20),
        new("zip", [0x50, 0x4B, 0x03, 0x04], 0, 256L << 20),
        new("mp4", "ftyp"u8.ToArray(), 4, 8L << 30, h => BinaryPrimitives.ReadUInt32BigEndian(h) >= 16),
        new("riff", "RIFF"u8.ToArray(), 0, 4L << 30, h => h.Slice(8, 4).SequenceEqual("AVI "u8) || h.Slice(8, 4).SequenceEqual("WAVE"u8) || h.Slice(8, 4).SequenceEqual("WEBP"u8)),
        new("7z", [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C], 0, 4L << 30),
        new("db", "SQLite format 3\0"u8.ToArray(), 0, 4L << 30),
        new("bmp", "BM"u8.ToArray(), 0, 256L << 20, h => BinaryPrimitives.ReadUInt32LittleEndian(h[6..]) == 0 && BinaryPrimitives.ReadUInt32LittleEndian(h[14..]) is 12 or 40 or 108 or 124),
    ];

    const int ChunkClusters = 1024;
    const int HeadBytes = 32;

    /// <summary>Um mapa em que tudo está livre: para procurar em discos que não são NTFS (ou em cartões formatados).</summary>
    public static ClusterMap EverythingFree(long clusters) => new(new byte[clusters / 8 + 1], clusters);

    public static List<DeletedFile> Scan(IVolume v, VolumeInfo info, ClusterMap map, ISet<long>? knownStarts = null,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var found = new List<DeletedFile>();
        long lcn = 0;
        var lastReport = Environment.TickCount64;
        while (lcn < map.Total)
        {
            ct.ThrowIfCancellationRequested();
            if (!map.IsFree(lcn)) { lcn++; continue; }
            var rangeStart = lcn;
            while (lcn < map.Total && map.IsFree(lcn)) lcn++;
            ScanRange(v, info, rangeStart, lcn, knownStarts, found, ct,
                c => Report(progress, ref lastReport, c, map.Total, found.Count));
            Report(progress, ref lastReport, lcn, map.Total, found.Count);
        }
        return found;
    }

    static void Report(IProgress<string>? progress, ref long last, long lcn, long total, int found)
    {
        if (progress is null || Environment.TickCount64 - last < 500) return;
        last = Environment.TickCount64;
        progress.Report(Loc.T($"Procura profunda… {100.0 * lcn / total:N0}% · {found} encontrados"));
    }

    static void ScanRange(IVolume v, VolumeInfo info, long start, long end, ISet<long>? known, List<DeletedFile> found, CancellationToken ct, Action<long> report)
    {
        var cs = info.ClusterSize;

        // 1.º: onde começam ficheiros neste espaço livre (sempre no início de um cluster)
        var heads = new List<(long Lcn, Sig Sig)>();
        var buf = new byte[ChunkClusters * cs];
        for (var c = start; c < end; c += ChunkClusters)
        {
            ct.ThrowIfCancellationRequested();
            report(c);
            var n = (int)Math.Min(ChunkClusters, end - c);
            v.ReadAt(info.ByteOffset(c), buf.AsSpan(0, n * cs));
            for (var i = 0; i < n; i++)
            {
                var cluster = buf.AsSpan(i * cs, cs);
                if (cluster.Length < HeadBytes) continue;
                var head = cluster[..HeadBytes];
                foreach (var s in Sigs)
                    if (head.Slice(s.Offset).StartsWith(s.Magic) && (s.Check?.Invoke(head) ?? true)) { heads.Add((c + i, s)); break; }
            }
        }

        // 2.º: cada ficheiro vai até ao próximo início (ou ao fim do espaço livre) e mede-se pelo formato
        for (var k = 0; k < heads.Count; k++)
        {
            var (lcn, sig) = heads[k];
            if (known?.Contains(lcn) == true) continue;
            var limit = k + 1 < heads.Count ? heads[k + 1].Lcn : end;
            var room = Math.Min((limit - lcn) * cs, sig.MaxLength);
            var (length, ext) = Measure(v, info, lcn, room, sig);
            if (length <= 0 || length > room) continue;
            found.Add(new DeletedFile
            {
                Source = FileSource.DeepScan, Name = $"recuperado_{lcn}.{ext}", Folder = "", Size = length,
                Runs = { new Run(lcn, (length + cs - 1) / cs) }, State = RecoveryState.Intact, Intact = 1,
            });
        }
    }

    /// <summary>Tamanho do ficheiro que começa em <paramref name="lcn"/> (0 = não deu) e a sua extensão.</summary>
    static (long Length, string Ext) Measure(IVolume v, VolumeInfo info, long lcn, long room, Sig sig)
    {
        var at = info.ByteOffset(lcn);
        var head = new byte[64];
        v.ReadAt(at, head);
        switch (sig.Ext)
        {
            case "mp4": return (Mp4Length(v, at, room), Mp4Ext(head));
            case "riff":
                var kind = Encoding.ASCII.GetString(head, 8, 4);
                return (BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4)) + 8L, kind == "AVI " ? "avi" : kind == "WAVE" ? "wav" : "webp");
            case "7z":
                var next = BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(12)) + BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(20));
                return (next is > 0 and < long.MaxValue / 2 ? 32 + next : 0, "7z");
            case "db":
            {
                var pageSize = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(16));
                if (pageSize == 1) pageSize = 0; // 1 quer dizer 65536
                var pages = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(28));
                return (pageSize >= 512 && pages > 0 ? (long)pageSize * pages : 0, "db");
            }
            case "bmp": return (BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(2)), "bmp");
        }
        var data = new byte[room];
        v.ReadAt(at, data);
        var len = FindEnd(sig.Ext, data);
        return (len, sig.Ext == "zip" ? OfficeKind(data) : sig.Ext);
    }

    /// <summary>Onde acaba o ficheiro, pelo "rodapé" ou estrutura do formato. 0 = não encontrado.</summary>
    public static long FindEnd(string ext, ReadOnlySpan<byte> d)
    {
        switch (ext)
        {
            case "png":
            {
                var i = d.IndexOf("IEND"u8);
                return i < 0 ? 0 : i + 8; // tipo (4) + CRC (4)
            }
            case "jpg": return JpegLength(d);
            case "pdf":
            {
                var i = d.LastIndexOf("%%EOF"u8);
                return i < 0 ? 0 : i + 5;
            }
            case "zip":
            {
                var i = d.LastIndexOf((ReadOnlySpan<byte>)[0x50, 0x4B, 0x05, 0x06]);
                if (i < 0 || i + 22 > d.Length) return 0;
                return i + 22 + BinaryPrimitives.ReadUInt16LittleEndian(d[(i + 20)..]);
            }
            default: return 0;
        }
    }

    /// <summary>Percorre os segmentos do JPEG até ao marcador de fim (EOI). Assim as miniaturas dentro do EXIF não cortam o ficheiro a meio.</summary>
    public static long JpegLength(ReadOnlySpan<byte> d)
    {
        var p = 2; // depois do SOI
        while (p + 2 <= d.Length)
        {
            if (d[p] != 0xFF) return 0;
            var marker = d[p + 1];
            if (marker == 0xFF) { p++; continue; }
            if (marker == 0xD9) return p + 2;
            if (marker is 0x01 or (>= 0xD0 and <= 0xD8)) { p += 2; continue; }
            if (p + 4 > d.Length) return 0;
            var len = BinaryPrimitives.ReadUInt16BigEndian(d[(p + 2)..]);
            if (len < 2) return 0;
            p += 2 + len;
            if (marker == 0xDA)
            {
                // dados da imagem: andam até ao próximo marcador que não seja FF00 nem RSTn
                while (p + 1 < d.Length)
                {
                    if (d[p] == 0xFF && d[p + 1] != 0x00 && d[p + 1] is not (>= 0xD0 and <= 0xD7)) break;
                    p++;
                }
            }
        }
        return 0;
    }

    /// <summary>O MP4/MOV é uma sequência de "caixas" (tamanho + tipo). Soma as caixas válidas seguidas.</summary>
    static long Mp4Length(IVolume v, long at, long room)
    {
        long p = 0;
        var hdr = new byte[16];
        var sawMedia = false;
        while (p + 8 <= room)
        {
            v.ReadAt(at + p, hdr);
            long size = BinaryPrimitives.ReadUInt32BigEndian(hdr);
            var type = Encoding.ASCII.GetString(hdr, 4, 4);
            if (size == 1) size = BinaryPrimitives.ReadInt64BigEndian(hdr.AsSpan(8));
            if (size < 8 || p + size > room || !Mp4Boxes.Contains(type)) break;
            if (type is "moov" or "mdat") sawMedia = true;
            p += size;
        }
        return sawMedia ? p : 0;
    }

    static readonly HashSet<string> Mp4Boxes = ["ftyp", "moov", "mdat", "free", "skip", "wide", "uuid", "moof", "mfra", "meta", "pnot", "styp", "sidx", "pdin"];

    static string Mp4Ext(byte[] head) => Encoding.ASCII.GetString(head, 8, 4) switch
    {
        "qt  " => "mov",
        "heic" or "heix" or "mif1" => "heic",
        "3gp4" or "3gp5" or "3ge6" => "3gp",
        "M4A " => "m4a",
        _ => "mp4",
    };

    /// <summary>Os documentos do Office são ZIPs: o nome das pastas lá dentro diz qual é.</summary>
    static string OfficeKind(ReadOnlySpan<byte> d)
    {
        var head = d[..Math.Min(d.Length, 64 * 1024)];
        if (head.IndexOf("word/"u8) >= 0) return "docx";
        if (head.IndexOf("xl/"u8) >= 0) return "xlsx";
        if (head.IndexOf("ppt/"u8) >= 0) return "pptx";
        return "zip";
    }
}
