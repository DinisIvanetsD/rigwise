using System.Buffers.Binary;
using System.Text;
using PCOptimizer.Core.Util;

namespace PCOptimizer.Core.Recovery;

/// <summary>
/// exFAT (cartões SD grandes, pens, discos externos). Os ficheiros apagados ficam na pasta com a marca "em uso" desligada
/// e o mapa de espaço livre diz se os clusters já foram reutilizados. Assume-se que o ficheiro estava seguido no disco.
/// Só lê; nunca escreve.
/// </summary>
public static class ExFatScanner
{
    public static ScanResult Scan(IVolume v, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var b = new byte[512];
        v.ReadAt(0, b);
        var bpsShift = b[0x6C];
        var spcShift = b[0x6D];
        long fatOffset = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(0x50));
        long heapOffset = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(0x58));
        long clusters = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(0x5C));
        long root = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(0x60));
        if (bpsShift is < 9 or > 12 || spcShift > 25 - bpsShift || clusters == 0 || root < 2)
            throw new InvalidDataException(Loc.T("O setor de arranque deste disco não parece válido."));
        var bps = 1 << bpsShift;
        var cs = bps << spcShift;
        var info = new VolumeInfo(bps, cs, 0, 0, clusters, "exFAT", heapOffset * bps);

        var fat = new byte[(clusters + 2) * 4];
        v.ReadLarge(fatOffset * bps, fat);
        long Next(long c) => c * 4 + 4 <= fat.Length ? BinaryPrimitives.ReadUInt32LittleEndian(fat.AsSpan((int)(c * 4))) : 0xFFFFFFFF;

        // pastas: com "sem cadeia FAT" ficam seguidas no disco; senão seguem a FAT
        List<long> Clusters(long first, long length, bool contiguous)
        {
            var list = new List<long>();
            if (contiguous)
            {
                var n = Math.Max(1, (length + cs - 1) / cs);
                for (var i = 0; i < n && first + i < clusters + 2 && list.Count < 100_000; i++) list.Add(first + i);
            }
            else
            {
                for (var c = first; c >= 2 && c < clusters + 2 && list.Count < 100_000; c = Next(c))
                {
                    list.Add(c);
                    if (Next(c) >= 0xFFFFFFF8) break;
                }
            }
            return list;
        }

        ClusterMap? map = null;
        var files = new List<DeletedFile>();
        // (primeiro cluster, tamanho, seguido?, caminho, pasta viva?)
        var pending = new Stack<(long First, long Length, bool Contiguous, string Path, bool Live)>();
        pending.Push((root, 0, false, "", true));
        var visited = new HashSet<long>();
        var buf = new byte[cs];
        while (pending.Count > 0 && files.Count < 2_000_000)
        {
            ct.ThrowIfCancellationRequested();
            var (first, length, contiguous, path, live) = pending.Pop();
            if (!visited.Add(first)) continue;
            var entries = new List<byte[]>();
            var ended = false;
            foreach (var c in Clusters(first, length, contiguous))
            {
                v.ReadAt(info.ByteOffset(c - 2), buf);
                for (var o = 0; o + 32 <= buf.Length; o += 32)
                {
                    if (buf[o] == 0) { ended = true; break; }
                    entries.Add(buf.AsSpan(o, 32).ToArray());
                }
                if (ended) break;
            }

            RecoveryTrace.Log?.Invoke($"exFAT pasta '{path}' cluster {first} viva={live} seguida={contiguous} tamanho={length}: {entries.Count} entradas, tipos {string.Join(' ', entries.Take(12).Select(x => x[0].ToString("X2")))}");
            for (var i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                var type = e[0];
                if (type == 0x81 && map is null && live && path == "")
                {
                    // mapa de clusters usados (bit a 1 = usado), guardado como um ficheiro
                    long bmFirst = BinaryPrimitives.ReadUInt32LittleEndian(e.AsSpan(20));
                    var bmLen = (int)Math.Min(BinaryPrimitives.ReadInt64LittleEndian(e.AsSpan(24)), clusters / 8 + 64);
                    var bits = new byte[bmLen];
                    v.ReadLarge(info.ByteOffset(bmFirst - 2), bits);
                    map = new ClusterMap(bits, clusters);
                    continue;
                }
                if ((type & 0x7F) != 0x05) continue; // 0x85 em uso, 0x05 apagado
                var deleted = (type & 0x80) == 0 || !live; // numa pasta apagada as entradas ficam como estavam: foram apagadas com ela
                int secondary = e[1];
                if (secondary < 1 || i + secondary >= entries.Count) continue;
                var stream = entries[i + 1];
                if ((stream[0] & 0x7F) != 0x40) continue;
                var nameLen = stream[3];
                var sb = new StringBuilder();
                for (var k = i + 2; k <= i + secondary && k < entries.Count && sb.Length < nameLen; k++)
                {
                    if ((entries[k][0] & 0x7F) != 0x41) break;
                    for (var j = 0; j < 15 && sb.Length < nameLen; j++)
                        sb.Append((char)BinaryPrimitives.ReadUInt16LittleEndian(entries[k].AsSpan(2 + 2 * j)));
                }
                var name = sb.ToString();
                long firstCluster = BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan(20));
                var dataLength = BinaryPrimitives.ReadInt64LittleEndian(stream.AsSpan(24));
                var noChain = (stream[1] & 2) != 0;
                var attr = BinaryPrimitives.ReadUInt16LittleEndian(e.AsSpan(4));
                var modified = ExFatTime(BinaryPrimitives.ReadUInt32LittleEndian(e.AsSpan(12)));
                i += secondary;

                if ((attr & 0x10) != 0)
                {
                    if (firstCluster >= 2) pending.Push((firstCluster, dataLength, noChain || deleted, path + "\\" + name, live && !deleted));
                    continue;
                }
                if (!deleted || firstCluster < 2 || dataLength <= 0 || name.Length == 0) continue;
                files.Add(new DeletedFile
                {
                    Name = name, Folder = path == "" ? "\\" : path, Size = dataLength, Modified = modified, Deleted = modified,
                    Runs = { new Run(firstCluster - 2, (dataLength + cs - 1) / cs) },
                });
            }
            progress?.Report(Loc.T($"{files.Count} ficheiros apagados encontrados…"));
        }
        if (map is null) throw new InvalidDataException(Loc.T("Não deu para ler o mapa de espaço livre ($Bitmap) deste disco."));

        NtfsScanner.Classify(v, info, map, files);
        return new ScanResult(info, files, map, 0);
    }

    /// <summary>Data/hora de 32 bits: ano desde 1980 (7 bits), mês, dia, hora, minuto, segundo/2.</summary>
    static DateTime ExFatTime(uint t)
    {
        try { return new DateTime(1980 + (int)(t >> 25), (int)((t >> 21) & 15), (int)((t >> 16) & 31), (int)((t >> 11) & 31), (int)((t >> 5) & 63), (int)((t & 31) * 2)); }
        catch { return DateTime.MinValue; }
    }
}
