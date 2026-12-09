using System.Buffers.Binary;
using System.Text;
using PCOptimizer.Core.Recovery;
using Xunit;

namespace PCOptimizer.Tests;

/// <summary>Um mini disco NTFS montado à mão (1 MB) para testar a leitura da MFT sem tocar num disco verdadeiro.</summary>
sealed class FakeNtfs
{
    public const int Cluster = 4096, RecordSize = 1024, Clusters = 256;
    public readonly byte[] Image = new byte[Clusters * Cluster];
    readonly HashSet<int> _used = [];

    public FakeNtfs()
    {
        // setor de arranque: 512 B/setor, 8 setores/cluster, MFT no cluster 4, registos de 1 KB
        var b = Image.AsSpan();
        Encoding.ASCII.GetBytes("NTFS    ").CopyTo(b[3..]);
        BinaryPrimitives.WriteUInt16LittleEndian(b[0x0B..], 512);
        b[0x0D] = 8;
        BinaryPrimitives.WriteInt64LittleEndian(b[0x28..], Clusters * 8);
        BinaryPrimitives.WriteInt64LittleEndian(b[0x30..], 4);
        b[0x40] = 0xF6; // -10 => 2^10 = 1024
        for (var c = 0; c <= 12; c++) _used.Add(c);

        Put(0, Rec(1, Name("$MFT", 5), Data(runs: [(4, 8)], size: 8 * Cluster)));
        Put(5, Rec(3, Name(".", 5)));
        Put(6, Rec(1, Name("$Bitmap", 5), Data(runs: [(12, 1)], size: 32)));
        Put(24, Rec(3, Name("Users", 5)));
        Put(25, Rec(3, Name("Ana", 24)));
        Put(31, Rec(1, Name("vivo.txt", 25), Data(resident: "estou vivo"u8.ToArray())));
    }

    public void Use(params int[] clusters) { foreach (var c in clusters) _used.Add(c); }

    public void Fill(int cluster, byte[] data) => data.CopyTo(Image, cluster * Cluster);

    public void Delete(int record, string name, int parent, long size, (long, long)[]? runs = null, byte[]? resident = null, DateTime? changed = null) =>
        Put(record, Rec(0, StdInfo(changed ?? new DateTime(2025, 1, 1)), Name(name, parent), Data(runs, size, resident)));

    /// <summary>Ficheiro apagado cujo $DATA está partido: o 1.º pedaço no registo principal e os outros em registos de extensão.</summary>
    public void DeleteFragmented(int record, string name, int parent, long size, (long, long)[] firstRuns)
    {
        Put(record, Rec(0, StdInfo(new DateTime(2025, 1, 1)), Resident(0x20, new byte[26]), Name(name, parent), Data(firstRuns, size)));
    }

    public void Extension(int record, int baseRecord, long startVcn, (long, long)[] runs)
    {
        var r = Rec(0, Data(runs, 0, startVcn: startVcn));
        BinaryPrimitives.WriteInt64LittleEndian(r.AsSpan(0x20), baseRecord);
        Put(record, r);
    }

    static byte[] StdInfo(DateTime changed)
    {
        var c = new byte[48];
        BinaryPrimitives.WriteInt64LittleEndian(c.AsSpan(8), changed.ToFileTimeUtc());
        BinaryPrimitives.WriteInt64LittleEndian(c.AsSpan(16), changed.ToFileTimeUtc());
        return Resident(0x10, c);
    }

    /// <summary>Escreve o $Bitmap e devolve o volume.</summary>
    public IVolume Volume()
    {
        var bits = new byte[32];
        foreach (var c in _used) bits[c / 8] |= (byte)(1 << (c % 8));
        bits.CopyTo(Image, 12 * Cluster);
        return new StreamVolume(new MemoryStream(Image));
    }

    void Put(int number, byte[] record) => record.CopyTo(Image, 4 * Cluster + number * RecordSize);

    // ---- registos e atributos

    static byte[] Rec(ushort flags, params byte[][] attrs)
    {
        var r = new byte[RecordSize];
        "FILE"u8.CopyTo(r);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(4), 0x30);  // onde começa o update sequence
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(6), 3);     // 1 + 2 setores
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(0x14), 0x38);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(0x16), flags);
        var off = 0x38;
        foreach (var a in attrs) { a.CopyTo(r, off); off += a.Length; }
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(off), 0xFFFFFFFF);
        // fixups: guarda o fim de cada setor e põe lá o número de sequência
        const ushort usn = 0x0001;
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(0x30), usn);
        for (var i = 1; i <= 2; i++)
        {
            var end = i * 512;
            r[0x30 + 2 * i] = r[end - 2];
            r[0x30 + 2 * i + 1] = r[end - 1];
            BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(end - 2), usn);
        }
        return r;
    }

    static byte[] Name(string name, int parent)
    {
        var content = new byte[66 + name.Length * 2];
        BinaryPrimitives.WriteInt64LittleEndian(content, (long)parent | (1L << 48));
        content[64] = (byte)name.Length;
        content[65] = 1; // Win32
        Encoding.Unicode.GetBytes(name).CopyTo(content, 66);
        return Resident(0x30, content);
    }

    static byte[] Data(IEnumerable<(long Lcn, long Count)>? runs = null, long size = 0, byte[]? resident = null, long startVcn = 0)
    {
        if (resident != null) return Resident(0x80, resident);
        var list = new List<byte>();
        long prev = 0;
        foreach (var (lcn, count) in runs ?? [])
        {
            list.Add(0x22); // 2 bytes de comprimento, 2 de offset
            list.AddRange(BitConverter.GetBytes((ushort)count));
            list.AddRange(BitConverter.GetBytes((short)(lcn - prev)));
            prev = lcn;
        }
        list.Add(0);
        var clusters = (runs ?? []).Sum(r => r.Count);
        var a = new byte[((0x40 + list.Count + 7) / 8) * 8];
        BinaryPrimitives.WriteUInt32LittleEndian(a, 0x80);
        BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(4), (uint)a.Length);
        a[8] = 1;
        BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(0x10), startVcn);
        BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(0x18), startVcn + clusters - 1);
        BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(0x20), 0x40);
        BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(0x28), size);
        BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(0x30), size);
        BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(0x38), size);
        list.CopyTo(a, 0x40);
        return a;
    }

    static byte[] Resident(uint type, byte[] content)
    {
        var a = new byte[((0x18 + content.Length + 7) / 8) * 8];
        BinaryPrimitives.WriteUInt32LittleEndian(a, type);
        BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(4), (uint)a.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(a.AsSpan(0x10), (uint)content.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(a.AsSpan(0x14), 0x18);
        content.CopyTo(a, 0x18);
        return a;
    }
}

public class RecoveryTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "pcopt-rec-" + Guid.NewGuid().ToString("N")[..8]);
    public RecoveryTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    static byte[] Bytes(int length, byte seed)
    {
        var b = new byte[length];
        for (var i = 0; i < length; i++) b[i] = (byte)(seed + i % 251 + 1); // nunca zero
        return b;
    }

    static FakeNtfs Disk()
    {
        var d = new FakeNtfs();
        d.Fill(20, Bytes(2 * FakeNtfs.Cluster, 7));
        d.Delete(26, "foto.jpg", 25, 6000, [(20, 2)]);
        d.Delete(27, "nota.txt", 25, 9, resident: "ola mundo"u8.ToArray());
        d.Delete(28, "perdido.bin", 25, 3000, [(30, 1)]);
        d.Use(30);
        d.Delete(29, "trim.dat", 25, 4000, [(40, 1)]); // cluster 40 fica a zeros
        d.Fill(50, Bytes(FakeNtfs.Cluster, 3));
        d.Fill(51, Bytes(FakeNtfs.Cluster, 9));
        d.Delete(30, "meio.bin", 25, 8000, [(50, 2)]);
        d.Use(50);
        return d;
    }

    static ScanResult Scan(FakeNtfs d, out IVolume v)
    {
        v = d.Volume();
        return NtfsScanner.Scan(v);
    }

    [Fact]
    public void Encontra_os_apagados_com_pasta_e_estado()
    {
        var r = Scan(Disk(), out var v);
        using (v)
        {
            Assert.Equal(5, r.Files.Count);
            Assert.DoesNotContain(r.Files, f => f.Name == "vivo.txt"); // este não foi apagado
            var foto = r.Files.Single(f => f.Name == "foto.jpg");
            Assert.Equal(@"\Users\Ana", foto.Folder);
            Assert.Equal(6000, foto.Size);
            Assert.Equal(RecoveryState.Intact, foto.State);
            Assert.Equal(RecoveryState.Intact, r.Files.Single(f => f.Name == "nota.txt").State);
            Assert.Equal(RecoveryState.Overwritten, r.Files.Single(f => f.Name == "perdido.bin").State);
            Assert.Equal(RecoveryState.Trimmed, r.Files.Single(f => f.Name == "trim.dat").State);
            var meio = r.Files.Single(f => f.Name == "meio.bin");
            Assert.Equal(RecoveryState.Partial, meio.State);
            Assert.Equal(0.5, meio.Intact);
        }
    }

    [Fact]
    public void Registo_corrompido_e_ignorado()
    {
        var d = Disk();
        d.Image[4 * FakeNtfs.Cluster + 26 * FakeNtfs.RecordSize + 510] ^= 0xFF; // estraga o fim do 1.º setor do registo
        var r = Scan(d, out var v);
        using (v) Assert.DoesNotContain(r.Files, f => f.Name == "foto.jpg");
    }

    [Fact]
    public void Disco_que_nao_e_NTFS_da_erro_claro()
    {
        using var v = new StreamVolume(new MemoryStream(new byte[8192]));
        var ex = Assert.Throws<InvalidDataException>(() => NtfsScanner.Scan(v));
        Assert.Contains("NTFS", ex.Message);
    }

    [Fact]
    public void Recupera_os_bytes_certos_e_salta_o_que_ja_nao_existe()
    {
        var d = Disk();
        var r = Scan(d, out var v);
        using (v)
        {
            var report = FileRecovery.Recover(v, r.Info, r.Files, _dir);
            // foto, nota e o ficheiro parcial; ficam de fora o reescrito e o limpo pelo TRIM
            Assert.Equal(3, report.Recovered.Count);
            Assert.Equal(2, report.Skipped);
            Assert.Equal(0, report.Failed);
            Assert.Equal("ola mundo", File.ReadAllText(Path.Combine(_dir, "nota.txt")));
            Assert.Equal(d.Image.AsSpan(20 * FakeNtfs.Cluster, 6000).ToArray(), File.ReadAllBytes(Path.Combine(_dir, "foto.jpg")));
        }
    }

    [Fact]
    public void Nomes_repetidos_nao_se_sobrepoem()
    {
        var r = Scan(Disk(), out var v);
        using (v)
        {
            var nota = r.Files.Where(f => f.Name == "nota.txt").ToList();
            FileRecovery.Recover(v, r.Info, nota, _dir);
            var second = FileRecovery.Recover(v, r.Info, nota, _dir);
            Assert.EndsWith("nota (2).txt", second.Recovered.Single());
        }
    }

    [Fact]
    public void Nao_deixa_recuperar_para_o_mesmo_disco()
    {
        var letter = Path.GetPathRoot(_dir)![0];
        DeletedFile[] raw = [new() { Name = "x", Size = 1, State = RecoveryState.Intact }];
        var ex = Assert.Throws<InvalidOperationException>(() => FileRecovery.ValidateDestination(_dir, letter, raw));
        Assert.Contains("outro disco", ex.Message);
        var other = letter == 'Z' ? 'Y' : 'Z';
        FileRecovery.ValidateDestination(_dir, other, raw); // não lança
    }

    [Theory]
    [InlineData("a:b?.txt", "a_b_.txt")]
    [InlineData("CON.txt", "_CON.txt")]
    [InlineData("fim. ", "fim")]
    public void Nomes_seguros_para_o_Windows(string name, string expected) => Assert.Equal(expected, FileRecovery.SafeName(name));

    [Fact]
    public void Runs_com_offset_negativo_e_zonas_vazias()
    {
        // run 1: 4 clusters no 0x100; run 2: 2 vazios (sparse); run 3: 3 clusters 0x10 antes (offset -0x10 = 0xFFF0)
        byte[] raw = [0x21, 0x04, 0x00, 0x01, 0x01, 0x02, 0x21, 0x03, 0xF0, 0xFF, 0x00];
        var runs = NtfsScanner.DecodeRuns(raw);
        Assert.Equal(new[] { new Run(0x100, 4), new Run(-1, 2), new Run(0x100 - 0x10, 3) }, runs);
    }

    [Fact]
    public void Procura_profunda_acha_formatos_conhecidos_no_espaco_livre()
    {
        var d = new FakeNtfs();
        var png = TestFiles.Png(5000);
        d.Fill(100, png);

        var jpg = TestFiles.Jpeg(3000);
        d.Fill(110, jpg);

        var docx = new List<byte> { 0x50, 0x4B, 0x03, 0x04 };
        docx.AddRange("word/document.xml"u8.ToArray());
        docx.AddRange(Bytes(1000, 4).Select(b => b is 0x50 ? (byte)0x51 : b));
        var eocd = new byte[22];
        eocd[0] = 0x50; eocd[1] = 0x4B; eocd[2] = 0x05; eocd[3] = 0x06;
        docx.AddRange(eocd);
        d.Fill(130, [.. docx]);

        using var v = d.Volume();
        var r = NtfsScanner.Scan(v);
        var carved = Carver.Scan(v, r.Info, r.Map);

        var p = carved.Single(c => c.Name.EndsWith(".png"));
        Assert.Equal(png.Length, p.Size);
        Assert.Equal(100, p.Runs[0].Lcn);
        Assert.Equal(jpg.Length, carved.Single(c => c.Name.EndsWith(".jpg")).Size);
        Assert.Equal(docx.Count, carved.Single(c => c.Name.EndsWith(".docx")).Size);

        var report = FileRecovery.Recover(v, r.Info, carved, _dir);
        Assert.Equal(3, report.Recovered.Count);
        Assert.Equal(png, File.ReadAllBytes(report.Recovered.Single(x => x.EndsWith(".png"))));
    }

    [Fact]
    public void Relevancia_poe_as_tuas_coisas_antes_do_lixo()
    {
        DeletedFile F(string name, string folder, long size = 200_000) => new()
            { Name = name, Folder = folder, Size = size, State = RecoveryState.Intact };
        var tese = RecoveryRanker.Score(F("tese.docx", @"\Users\Ana\Documents"));
        var foto = RecoveryRanker.Score(F("IMG_1.jpg", @"\Users\Ana\Pictures"));
        var cache = RecoveryRanker.Score(F("f_0001", @"\Users\Ana\AppData\Local\Chrome\Cache"));
        var tmp = RecoveryRanker.Score(F("x.tmp", @"\Windows\Temp"));
        Assert.True(tese > foto && foto > cache && cache > tmp);
        Assert.True(RecoveryRanker.Score(new DeletedFile { Name = "tese.docx", Folder = @"\Users\Ana\Documents", Size = 5000, State = RecoveryState.Overwritten }) < 0);
    }
}
