using System.Buffers.Binary;
using System.Text;
using PCOptimizer.Core.Util;

namespace PCOptimizer.Core.Recovery;

/// <summary>
/// FAT32 (pens USB, cartões SD de câmaras). Ao apagar, o nome fica na pasta com a primeira letra trocada por 0xE5, mas a
/// cadeia de clusters é limpa: assume-se que o ficheiro estava seguido no disco, que é o caso normal em cartões e pens.
/// Só lê; nunca escreve.
/// </summary>
public static class FatScanner
{
    public static ScanResult Scan(IVolume v, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var b = new byte[512];
        v.ReadAt(0, b);
        int bps = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(0x0B));
        int spc = b[0x0D];
        int reserved = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(0x0E));
        int fats = b[0x10];
        long total = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(0x20));
        long perFat = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(0x24));
        long root = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(0x2C));
        if (bps is < 512 or > 4096 || spc == 0 || fats == 0 || perFat == 0 || root < 2 || total == 0)
            throw new InvalidDataException(Loc.T("O setor de arranque deste disco não parece válido."));

        var dataStart = reserved + fats * perFat;
        var clusters = (total - dataStart) / spc;
        var info = new VolumeInfo(bps, bps * spc, 0, 0, clusters, "FAT32", dataStart * bps);

        // tabela FAT: entrada 0 = cluster livre
        var fat = new byte[Math.Min(perFat * bps, (clusters + 2) * 4)];
        v.ReadLarge(reserved * (long)bps, fat);
        uint Next(long cluster) => cluster * 4 + 4 <= fat.Length ? BinaryPrimitives.ReadUInt32LittleEndian(fat.AsSpan((int)(cluster * 4))) & 0x0FFFFFFF : 0x0FFFFFFF;
        var bits = new byte[clusters / 8 + 1];
        for (long c = 0; c < clusters; c++)
            if (Next(c + 2) != 0) bits[c >> 3] |= (byte)(1 << (int)(c & 7));
        var map = new ClusterMap(bits, clusters);

        var files = new List<DeletedFile>();
        var pending = new Stack<(long Cluster, string Path, bool Live)>();
        pending.Push((root, "", true));
        var visited = new HashSet<long>();
        var clusterBuf = new byte[info.ClusterSize];
        while (pending.Count > 0 && files.Count < 2_000_000)
        {
            ct.ThrowIfCancellationRequested();
            var (start, path, live) = pending.Pop();
            if (!visited.Add(start)) continue;

            // uma pasta viva segue a cadeia FAT; uma apagada só tem o primeiro cluster
            var chain = new List<long>();
            for (var c = start; c >= 2 && c < clusters + 2 && chain.Count < 100_000; c = live ? Next(c) : 0)
            {
                chain.Add(c);
                if (!live || Next(c) >= 0x0FFFFFF8) break;
            }
            var lfn = new List<byte[]>();
            var ended = false;
            int seen = 0, gone = 0;
            byte first0 = 0;
            foreach (var c in chain)
            {
                v.ReadAt(info.ByteOffset(c - 2), clusterBuf);
                if (c == chain[0]) first0 = clusterBuf[0];
                for (var o = 0; o + 32 <= clusterBuf.Length && !ended; o += 32)
                {
                    var e = clusterBuf.AsSpan(o, 32);
                    if (e[0] == 0x00) { ended = true; break; }
                    seen++;
                    if (e[0] == 0xE5) gone++;
                    var attr = e[11];
                    if (attr == 0x0F) { lfn.Add(e.ToArray()); continue; }
                    // numa pasta apagada o Windows deixa as entradas como estavam (sem a marca E5): tudo o que lá está foi apagado com ela
                    var marked = e[0] == 0xE5;
                    var deleted = marked || !live;
                    var name = LongName(lfn, e, marked) ?? ShortName(e, marked);
                    lfn.Clear();
                    if ((attr & 0x08) != 0 || name is "." or "..") continue; // etiqueta do volume, pontos

                    long first = ((long)BinaryPrimitives.ReadUInt16LittleEndian(e[20..]) << 16) | BinaryPrimitives.ReadUInt16LittleEndian(e[26..]);
                    long size = BinaryPrimitives.ReadUInt32LittleEndian(e[28..]);
                    if ((attr & 0x10) != 0)
                    {
                        if (first >= 2) pending.Push((first, path + "\\" + name, live && !deleted));
                        continue;
                    }
                    if (!deleted || first < 2 || size == 0) continue;
                    var modified = DosTime(BinaryPrimitives.ReadUInt16LittleEndian(e[24..]), BinaryPrimitives.ReadUInt16LittleEndian(e[22..]));
                    files.Add(new DeletedFile
                    {
                        Name = name, Folder = path == "" ? "\\" : path, Size = size, Modified = modified, Deleted = modified,
                        Runs = { new Run(first - 2, (size + info.ClusterSize - 1) / info.ClusterSize) },
                    });
                }
                if (ended) break;
            }
            RecoveryTrace.Log?.Invoke($"FAT pasta '{path}' cluster {start} viva={live}: {seen} entradas, {gone} apagadas, 1.º byte {first0:X2}");
            progress?.Report(Loc.T($"{files.Count} ficheiros apagados encontrados…"));
        }

        NtfsScanner.Classify(v, info, map, files);
        return new ScanResult(info, files, map, 0);
    }

    /// <summary>Junta as entradas de nome longo (que vêm antes da entrada curta, da última parte para a primeira) se o checksum bater certo.</summary>
    static string? LongName(List<byte[]> lfn, ReadOnlySpan<byte> shortEntry, bool deleted)
    {
        if (lfn.Count == 0) return null;
        // num apagado a primeira letra do nome curto perdeu-se (0xE5): o checksum só bate com a letra certa, por isso experimentam-se todas
        var match = false;
        for (var first = deleted ? 0x20 : shortEntry[0]; first <= (deleted ? 0xFF : shortEntry[0]) && !match; first++)
        {
            byte sum = 0;
            for (var i = 0; i < 11; i++) sum = (byte)(((sum & 1) << 7) + (sum >> 1) + (i == 0 ? first : shortEntry[i]));
            match = lfn.All(l => l[13] == sum);
        }
        if (!match) return null;
        var sb = new StringBuilder();
        for (var i = lfn.Count - 1; i >= 0; i--)
        {
            var l = lfn[i];
            foreach (var (at, n) in new[] { (1, 5), (14, 6), (28, 2) })
                for (var k = 0; k < n; k++)
                {
                    var ch = (char)BinaryPrimitives.ReadUInt16LittleEndian(l.AsSpan(at + 2 * k));
                    if (ch is '\0' or '￿') goto nextPart;
                    sb.Append(ch);
                }
            nextPart:;
        }
        return sb.Length == 0 ? null : sb.ToString();
    }

    /// <summary>Nome 8.3. Num apagado a primeira letra perdeu-se (0xE5): fica "_".</summary>
    static string ShortName(ReadOnlySpan<byte> e, bool deleted)
    {
        var name = Encoding.Latin1.GetString(e[..8]).TrimEnd();
        var ext = Encoding.Latin1.GetString(e.Slice(8, 3)).TrimEnd();
        // o Windows guarda "foto.jpg" como FOTO.JPG com marcas de minúsculas no byte 12 (sem entradas de nome longo)
        if ((e[12] & 0x08) != 0) name = name.ToLowerInvariant();
        if ((e[12] & 0x10) != 0) ext = ext.ToLowerInvariant();
        if (deleted && name.Length > 0) name = "_" + name[1..];
        return ext.Length == 0 ? name : name + "." + ext;
    }

    public static DateTime DosTime(ushort date, ushort time)
    {
        try { return new DateTime(1980 + (date >> 9), Math.Clamp((date >> 5) & 15, 1, 12), Math.Clamp(date & 31, 1, 31), (time >> 11) % 24, ((time >> 5) & 63) % 60, (time & 31) * 2 % 60); }
        catch { return DateTime.MinValue; }
    }
}
