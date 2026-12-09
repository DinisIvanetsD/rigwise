using System.Buffers.Binary;
using System.Text;
using PCOptimizer.Core.Util;

namespace PCOptimizer.Core.Recovery;

/// <summary>
/// Lê a MFT do NTFS e encontra os ficheiros apagados: os registos continuam lá, só com a marca "em uso" desligada.
/// Depois cruza os clusters de cada um com o $Bitmap (e com os outros apagados) para saber se já foram reutilizados.
/// Só lê; nunca escreve no volume.
/// </summary>
public static class NtfsScanner
{
    const int Stride = 512;          // tamanho do setor usado nas correções (fixups) de cada registo
    const long FirstUserRecord = 24; // 0 a 23 são ficheiros do sistema ($MFT, $Bitmap, ...)

    sealed class Rec
    {
        public bool InUse, IsDir, HasAttrList, Unsupported;
        public long Base, Parent = -1, Size = -1;
        public string? Name;
        public int NameRank = -1;
        public DateTime Modified, Changed;
        /// <summary>Os pedaços do $DATA, cada um com o cluster virtual onde começa. Ficheiros grandes ou fragmentados têm vários, por vezes noutros registos.</summary>
        public List<(long Vcn, List<Run> Runs)>? Extents;
        public byte[]? Resident;
        public byte[]? AttrList;
        public List<Run>? AttrListRuns;
        public long AttrListSize;
    }

    public static ScanResult Scan(IVolume v, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var info = ReadBoot(v);
        var mftRuns = LoadMftRuns(v, info, out var mftSize);
        var total = mftSize / info.RecordSize;

        var dirs = new Dictionary<long, (long Parent, string Name)>();
        var found = new List<(long Number, Rec Rec)>();
        var extensions = new Dictionary<long, List<Rec>>();
        var skipped = 0;
        const int chunk = 1024;
        var buf = new byte[chunk * info.RecordSize];
        ClusterMap? map = null;

        for (long first = 0; first < total; first += chunk)
        {
            ct.ThrowIfCancellationRequested();
            var n = (int)Math.Min(chunk, total - first);
            ReadRuns(v, info, mftRuns, first * info.RecordSize, buf.AsSpan(0, n * info.RecordSize));
            for (var j = 0; j < n; j++)
            {
                var number = first + j;
                var r = ParseRecord(buf.AsSpan(j * info.RecordSize, info.RecordSize));
                if (r is null) continue;
                if (r.Base != 0)
                {
                    // registo de extensão de um ficheiro apagado: guarda para juntar ao principal
                    if (!r.InUse && r.Extents != null)
                    {
                        if (!extensions.TryGetValue(r.Base, out var list)) extensions[r.Base] = list = new();
                        list.Add(r);
                    }
                    continue;
                }
                if (number == 6 && Merge(r.Extents) is { } bitmapRuns) map = new ClusterMap(ReadBitmap(v, info, bitmapRuns, r.Size), info.TotalClusters);
                if (r.IsDir && r.Name != null) dirs[number] = (r.Parent, r.Name);
                else if (!r.InUse && !r.IsDir && number >= FirstUserRecord && r.Name != null &&
                         (r.Resident != null || r.Extents != null || r.HasAttrList))
                    found.Add((number, r));
            }
            if ((first / chunk) % 64 == 0) progress?.Report(Loc.T($"A ler a tabela de ficheiros… {100.0 * first / total:N0}%"));
        }
        if (map is null) throw new InvalidDataException(Loc.T("Não deu para ler o mapa de espaço livre ($Bitmap) deste disco."));

        var files = new List<DeletedFile>(found.Count);
        foreach (var (number, r) in found)
        {
            var f = Build(info, number, r, extensions, dirs);
            if (f is null) skipped++;
            else files.Add(f);
        }
        Classify(v, info, map, files);
        progress?.Report(Loc.T($"{files.Count} ficheiros apagados encontrados."));
        return new ScanResult(info, files, map, skipped);
    }

    static DeletedFile? Build(VolumeInfo info, long number, Rec r, Dictionary<long, List<Rec>> extensions, Dictionary<long, (long Parent, string Name)> dirs)
    {
        if (r.Unsupported) return null;
        var size = r.Size;
        List<Run> runs = new();
        if (r.Resident == null)
        {
            var extents = new List<(long Vcn, List<Run> Runs)>(r.Extents ?? []);
            if (extensions.TryGetValue(number, out var exts))
                foreach (var e in exts)
                {
                    if (e.Unsupported) return null;
                    extents.AddRange(e.Extents!);
                    if (size <= 0 && e.Size > 0) size = e.Size;
                }
            if (Merge(extents) is not { Count: > 0 } merged || size <= 0) return null;
            // os pedaços têm de cobrir o tamanho todo; senão falta um registo de extensão (já reutilizado)
            if (merged.Sum(m => m.Count) * info.ClusterSize < size) return null;
            runs = merged;
        }
        else if (size <= 0) return null;

        return new DeletedFile
        {
            Record = number, Name = r.Name!, Size = size, Modified = r.Modified, Deleted = r.Changed,
            Runs = runs, Resident = r.Resident, Folder = ResolveFolder(r.Parent, dirs),
        };
    }

    public static VolumeInfo ReadBoot(IVolume v)
    {
        var b = new byte[512];
        v.ReadAt(0, b);
        if (Encoding.ASCII.GetString(b, 3, 8) != "NTFS    ")
            throw new InvalidDataException(Loc.T("Este disco não é NTFS: só dá para recuperar em discos NTFS."));
        int bps = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(0x0B));
        int spc = b[0x0D];
        var totalSectors = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(0x28));
        var mftLcn = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(0x30));
        var cpr = (sbyte)b[0x40];
        if (bps is < 512 or > 4096 || spc == 0 || totalSectors <= 0 || mftLcn <= 0)
            throw new InvalidDataException(Loc.T("O setor de arranque deste disco não parece válido."));
        var cluster = bps * spc;
        var record = cpr > 0 ? cpr * cluster : 1 << -cpr;
        if (record is < 256 or > 65536) throw new InvalidDataException(Loc.T("O setor de arranque deste disco não parece válido."));
        return new VolumeInfo(bps, cluster, record, mftLcn, totalSectors * bps / cluster);
    }

    /// <summary>Lê <paramref name="dest"/>.Length bytes do "ficheiro lógico" descrito pelas runs (zeros nas zonas sparse).</summary>
    public static void ReadRuns(IVolume v, VolumeInfo info, IReadOnlyList<Run> runs, long logical, Span<byte> dest)
    {
        dest.Clear();
        long start = 0;
        var wantEnd = logical + dest.Length;
        foreach (var r in runs)
        {
            var end = start + r.Count * info.ClusterSize;
            if (end > logical && start < wantEnd && r.Lcn >= 0)
            {
                var from = Math.Max(start, logical);
                var to = Math.Min(end, wantEnd);
                v.ReadAt(info.ByteOffset(r.Lcn) + (from - start), dest.Slice((int)(from - logical), (int)(to - from)));
            }
            start = end;
            if (start >= wantEnd) break;
        }
    }

    /// <summary>
    /// A MFT é também um ficheiro e, em discos antigos ou muito cheios, está partida em vários registos de extensão.
    /// Lê o registo 0 e, se for preciso, a lista de atributos para juntar todos os pedaços.
    /// </summary>
    static List<Run> LoadMftRuns(IVolume v, VolumeInfo info, out long size)
    {
        var buf = new byte[info.RecordSize];
        v.ReadAt(info.ByteOffset(info.MftLcn), buf);
        var m = ParseRecord(buf);
        if (m?.Extents is null || m.Size <= 0) throw new InvalidDataException(Loc.T("Não deu para ler a tabela de ficheiros (MFT) deste disco."));
        var extents = new List<(long Vcn, List<Run> Runs)>(m.Extents);
        size = m.Size;

        var list = m.AttrList;
        if (list is null && m.AttrListRuns != null && m.AttrListSize is > 0 and < 16 << 20)
        {
            list = new byte[m.AttrListSize];
            ReadRuns(v, info, m.AttrListRuns, 0, list);
        }
        if (list != null)
        {
            var first = Merge(extents.Where(e => e.Vcn == 0).ToList()) ?? [];
            var seen = new HashSet<long>();
            for (var off = 0; off + 26 <= list.Length;)
            {
                var type = BinaryPrimitives.ReadUInt32LittleEndian(list.AsSpan(off));
                var len = BinaryPrimitives.ReadUInt16LittleEndian(list.AsSpan(off + 4));
                if (len < 26) break;
                var rec = BinaryPrimitives.ReadInt64LittleEndian(list.AsSpan(off + 16)) & 0xFFFFFFFFFFFF;
                if (type == 0x80 && list[off + 6] == 0 && rec != 0 && seen.Add(rec))
                {
                    var rbuf = new byte[info.RecordSize];
                    ReadRuns(v, info, first, rec * info.RecordSize, rbuf);
                    if (ParseRecord(rbuf) is { Extents: not null } ext) extents.AddRange(ext.Extents);
                }
                off += len;
            }
        }
        return Merge(extents) is { Count: > 0 } runs
            ? runs
            : throw new InvalidDataException(Loc.T("Não deu para ler a tabela de ficheiros (MFT) deste disco."));
    }

    /// <summary>Junta os pedaços por ordem. Devolve null se faltar algum (o cluster virtual onde cada um começa tem de bater certo).</summary>
    static List<Run>? Merge(List<(long Vcn, List<Run> Runs)>? extents)
    {
        if (extents is null || extents.Count == 0) return null;
        var all = new List<Run>();
        long vcn = 0;
        foreach (var (start, runs) in extents.OrderBy(e => e.Vcn))
        {
            if (start != vcn) return null;
            all.AddRange(runs);
            vcn += runs.Sum(r => r.Count);
        }
        return all;
    }

    static byte[] ReadBitmap(IVolume v, VolumeInfo info, List<Run> runs, long size)
    {
        var bytes = new byte[(int)Math.Min(size, info.TotalClusters / 8 + 64)];
        for (var done = 0; done < bytes.Length; done += 4 << 20)
            ReadRuns(v, info, runs, done, bytes.AsSpan(done, Math.Min(4 << 20, bytes.Length - done)));
        return bytes;
    }

    /// <summary>
    /// Decide se os clusters de cada ficheiro ainda estão livres e só dele. Um cluster livre pode já ter sido
    /// reutilizado por outro ficheiro apagado mais tarde: nesse caso o conteúdo antigo perdeu-se mesmo sem estar "em uso".
    /// </summary>
    public static void Classify(IVolume v, VolumeInfo info, ClusterMap map, List<DeletedFile> files)
    {
        var intervals = new List<(long Start, long End, DeletedFile File)>();
        var free = new Dictionary<DeletedFile, long>();
        var needed = new Dictionary<DeletedFile, long>();
        foreach (var f in files)
        {
            if (f.Resident != null) { f.State = RecoveryState.Intact; f.Intact = 1; continue; }
            var need = (f.Size + info.ClusterSize - 1) / info.ClusterSize;
            long seen = 0, ok = 0;
            foreach (var r in f.Runs)
            {
                var take = Math.Min(r.Count, need - seen);
                if (take <= 0) break;
                if (r.Lcn < 0) ok += take;
                else
                {
                    for (long c = 0; c < take; c++) if (map.IsFree(r.Lcn + c)) ok++;
                    intervals.Add((r.Lcn, r.Lcn + take, f));
                }
                seen += take;
            }
            free[f] = ok;
            needed[f] = need;
        }

        var lost = new Dictionary<DeletedFile, long>();
        intervals.Sort((a, b) => a.Start.CompareTo(b.Start));
        var active = new List<(long Start, long End, DeletedFile File)>();
        foreach (var x in intervals)
        {
            active.RemoveAll(a => a.End <= x.Start);
            foreach (var a in active)
            {
                if (a.File == x.File) continue;
                var overlap = Math.Min(a.End, x.End) - x.Start;
                // o apagado mais cedo perde: o outro escreveu por cima. Em caso de empate perdem os dois.
                if (a.File.Deleted <= x.File.Deleted) lost[a.File] = lost.GetValueOrDefault(a.File) + overlap;
                if (x.File.Deleted <= a.File.Deleted) lost[x.File] = lost.GetValueOrDefault(x.File) + overlap;
            }
            active.Add(x);
        }

        foreach (var f in files)
        {
            if (f.Resident != null) continue;
            var good = Math.Max(0, free[f] - lost.GetValueOrDefault(f));
            f.Intact = needed[f] == 0 ? 0 : (double)good / needed[f];
            f.State = f.Intact >= 1 ? RecoveryState.Intact : f.Intact > 0 ? RecoveryState.Partial : RecoveryState.Overwritten;
            if (f.State == RecoveryState.Intact && f.Runs[0].Lcn >= 0 && LooksTrimmed(v, info, f.Runs[0].Lcn))
                f.State = RecoveryState.Trimmed;
        }
    }

    /// <summary>Um ficheiro que começa com 4 KB de zeros quase de certeza foi limpo pelo TRIM.</summary>
    public static bool LooksTrimmed(IVolume v, VolumeInfo info, long lcn)
    {
        var probe = new byte[Math.Min(info.ClusterSize, 4096)];
        v.ReadAt(info.ByteOffset(lcn), probe);
        return probe.All(b => b == 0);
    }

    static string ResolveFolder(long parent, Dictionary<long, (long Parent, string Name)> dirs)
    {
        var parts = new List<string>();
        var cur = parent;
        for (var depth = 0; depth < 64 && cur != 5; depth++)
        {
            if (!dirs.TryGetValue(cur, out var d)) { parts.Add("?"); break; }
            parts.Add(d.Name);
            cur = d.Parent;
        }
        parts.Reverse();
        return "\\" + string.Join('\\', parts);
    }

    // ---------------- registo da MFT ----------------

    /// <summary>Lê um registo (1 KB normalmente). Devolve null se não for um registo válido.</summary>
    static Rec? ParseRecord(Span<byte> r)
    {
        if (r.Length < 48 || r[0] != 'F' || r[1] != 'I' || r[2] != 'L' || r[3] != 'E') return null;
        if (!ApplyFixups(r)) return null;
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(r[0x16..]);
        var rec = new Rec
        {
            InUse = (flags & 1) != 0,
            IsDir = (flags & 2) != 0,
            Base = BinaryPrimitives.ReadInt64LittleEndian(r[0x20..]) & 0xFFFFFFFFFFFF,
        };
        var off = (int)BinaryPrimitives.ReadUInt16LittleEndian(r[0x14..]);
        while (off + 16 <= r.Length)
        {
            var type = BinaryPrimitives.ReadUInt32LittleEndian(r[off..]);
            if (type == 0xFFFFFFFF) break;
            var len = (int)BinaryPrimitives.ReadUInt32LittleEndian(r[(off + 4)..]);
            if (len < 16 || off + len > r.Length) break;
            var a = r.Slice(off, len);
            var nonResident = a[8] != 0;
            switch (type)
            {
                case 0x10 when !nonResident && len >= 24 + 32:
                    var si = a[BinaryPrimitives.ReadUInt16LittleEndian(a[20..])..];
                    rec.Modified = FileTime(BinaryPrimitives.ReadInt64LittleEndian(si[8..]));
                    rec.Changed = FileTime(BinaryPrimitives.ReadInt64LittleEndian(si[16..]));
                    break;
                case 0x20:
                    rec.HasAttrList = true;
                    ReadAttrList(rec, a, nonResident);
                    break;
                case 0x30 when !nonResident:
                    ReadFileName(rec, a);
                    break;
                case 0x80 when a[9] == 0: // só o fluxo de dados sem nome
                    ReadData(rec, a, nonResident);
                    break;
            }
            off += len;
        }
        return rec;
    }

    static bool ApplyFixups(Span<byte> r)
    {
        var usaOff = BinaryPrimitives.ReadUInt16LittleEndian(r[4..]);
        var usaCount = BinaryPrimitives.ReadUInt16LittleEndian(r[6..]);
        if (usaCount < 2 || usaOff + usaCount * 2 > r.Length) return false;
        var usn = BinaryPrimitives.ReadUInt16LittleEndian(r[usaOff..]);
        for (var i = 1; i < usaCount; i++)
        {
            var end = i * Stride;
            if (end > r.Length) break;
            if (BinaryPrimitives.ReadUInt16LittleEndian(r[(end - 2)..]) != usn) return false; // registo a meio de ser escrito
            r[end - 2] = r[usaOff + 2 * i];
            r[end - 1] = r[usaOff + 2 * i + 1];
        }
        return true;
    }

    static void ReadAttrList(Rec rec, Span<byte> a, bool nonResident)
    {
        if (!nonResident)
        {
            var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(a[16..]);
            var at = BinaryPrimitives.ReadUInt16LittleEndian(a[20..]);
            if (at + size <= a.Length) rec.AttrList = a.Slice(at, size).ToArray();
        }
        else if (a.Length >= 64)
        {
            rec.AttrListSize = BinaryPrimitives.ReadInt64LittleEndian(a[48..]);
            rec.AttrListRuns = DecodeRuns(a[BinaryPrimitives.ReadUInt16LittleEndian(a[32..])..]);
        }
    }

    static void ReadFileName(Rec rec, Span<byte> a)
    {
        var c = a[BinaryPrimitives.ReadUInt16LittleEndian(a[20..])..];
        if (c.Length < 66) return;
        var ns = c[65];
        // preferir o nome longo (Win32) ao curto do DOS (8.3)
        var rank = ns switch { 1 or 3 => 3, 0 => 2, _ => 1 };
        if (rank <= rec.NameRank) return;
        var chars = c[64];
        if (66 + chars * 2 > c.Length) return;
        rec.NameRank = rank;
        rec.Name = Encoding.Unicode.GetString(c.Slice(66, chars * 2));
        rec.Parent = BinaryPrimitives.ReadInt64LittleEndian(c) & 0xFFFFFFFFFFFF;
    }

    static void ReadData(Rec rec, Span<byte> a, bool nonResident)
    {
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(a[12..]);
        // comprimido (LZNT1) e cifrado (EFS) não se leem diretamente; sparse lê-se bem (as zonas vazias são zeros)
        if ((flags & 0x4001) != 0) rec.Unsupported = true;
        if (!nonResident)
        {
            var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(a[16..]);
            var at = BinaryPrimitives.ReadUInt16LittleEndian(a[20..]);
            if (at + size > a.Length) return;
            rec.Size = size;
            rec.Resident = a.Slice(at, size).ToArray();
            return;
        }
        if (a.Length < 64) { rec.Unsupported = true; return; }
        var startVcn = BinaryPrimitives.ReadInt64LittleEndian(a[16..]);
        if (startVcn == 0) rec.Size = BinaryPrimitives.ReadInt64LittleEndian(a[48..]);
        var runOff = BinaryPrimitives.ReadUInt16LittleEndian(a[32..]);
        (rec.Extents ??= new()).Add((startVcn, DecodeRuns(a[runOff..])));
    }

    /// <summary>Lista de runs: [byte (tamanho do offset | tamanho do comprimento)] [comprimento] [offset com sinal, relativo à anterior].</summary>
    public static List<Run> DecodeRuns(ReadOnlySpan<byte> d)
    {
        var runs = new List<Run>();
        long lcn = 0;
        var pos = 0;
        while (pos < d.Length && d[pos] != 0)
        {
            int lenSize = d[pos] & 0xF, offSize = d[pos] >> 4;
            pos++;
            if (lenSize is 0 or > 8 || offSize > 8 || pos + lenSize + offSize > d.Length) break;
            long count = 0;
            for (var i = 0; i < lenSize; i++) count |= (long)d[pos + i] << (8 * i);
            pos += lenSize;
            if (offSize == 0) runs.Add(new Run(-1, count));
            else
            {
                long delta = 0;
                for (var i = 0; i < offSize; i++) delta |= (long)d[pos + i] << (8 * i);
                if ((d[pos + offSize - 1] & 0x80) != 0 && offSize < 8) delta -= 1L << (8 * offSize);
                lcn += delta;
                runs.Add(new Run(lcn, count));
            }
            pos += offSize;
        }
        return runs;
    }

    static DateTime FileTime(long t) =>
        t > 0 && t < 2650467743999999999 ? DateTime.FromFileTimeUtc(t).ToLocalTime() : DateTime.MinValue;
}
