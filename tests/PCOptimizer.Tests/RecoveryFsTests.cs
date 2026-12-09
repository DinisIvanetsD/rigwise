using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using PCOptimizer.Core.Recovery;
using Xunit;

namespace PCOptimizer.Tests;

/// <summary>Ficheiros de teste com a estrutura certa de cada formato (a recuperação mede e verifica-os pela estrutura).</summary>
static class TestFiles
{
    public static byte[] NonZero(int length, byte seed = 1)
    {
        var b = new byte[length];
        for (var i = 0; i < length; i++) b[i] = (byte)(1 + (seed + i) % 250); // nunca 0 nem 0xFF
        return b;
    }

    static byte[] Chunk(string type, byte[] data)
    {
        var t = Encoding.ASCII.GetBytes(type);
        var c = new byte[12 + data.Length];
        BinaryPrimitives.WriteUInt32BigEndian(c, (uint)data.Length);
        t.CopyTo(c, 4);
        data.CopyTo(c, 8);
        BinaryPrimitives.WriteUInt32BigEndian(c.AsSpan(8 + data.Length), FileIntegrityCheck.Crc32(c.AsSpan(4, 4 + data.Length)));
        return c;
    }

    public static byte[] Png(int idatLength) =>
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        .. Chunk("IHDR", [0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0]),
        .. Chunk("IDAT", NonZero(idatLength, 3)),
        .. Chunk("IEND", []),
    ];

    /// <summary>JPEG com um APP1 que traz um FFD9 lá dentro (uma "miniatura"), para provar que não corta o ficheiro a meio.</summary>
    public static byte[] Jpeg(int entropyLength)
    {
        var app1 = new byte[40];
        app1[10] = 0xFF; app1[11] = 0xD9; // falso fim dentro do EXIF
        var list = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE1, 0x00, (byte)(app1.Length + 2) };
        list.AddRange(app1);
        list.AddRange([0xFF, 0xDB, 0x00, 0x05, 1, 2, 3]);
        list.AddRange([0xFF, 0xDA, 0x00, 0x08, 1, 2, 3, 4, 5, 6]);
        list.AddRange(NonZero(entropyLength, 9));
        list.AddRange([0xFF, 0xD9]);
        return [.. list];
    }

    public static byte[] Zip()
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            using var w = z.CreateEntry("word/document.xml").Open();
            w.Write(NonZero(3000, 5));
        }
        return ms.ToArray();
    }

    public static byte[] Pdf() => [.. "%PDF-1.4\n"u8.ToArray(), .. NonZero(2000, 2), .. "\n%%EOF\n"u8.ToArray()];

    static byte[] Box(string type, int payload)
    {
        var b = new byte[8 + payload];
        BinaryPrimitives.WriteUInt32BigEndian(b, (uint)b.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(b, 4);
        NonZero(payload, 4).CopyTo(b, 8);
        return b;
    }

    public static byte[] Mp4()
    {
        var ftyp = Box("ftyp", 16);
        Encoding.ASCII.GetBytes("isom").CopyTo(ftyp, 8);
        return [.. ftyp, .. Box("mdat", 5000), .. Box("moov", 300)];
    }
}

/// <summary>Mini disco FAT32 montado à mão: pasta DOCS, ficheiros apagados com e sem nome longo, e um cluster reutilizado.</summary>
sealed class FakeFat32
{
    public const int Bps = 512, Spc = 8, Cluster = Bps * Spc, Reserved = 32, FatSectors = 1, DataStart = Reserved + 2 * FatSectors;
    public readonly byte[] Image = new byte[(DataStart + 64 * Spc) * Bps];

    public FakeFat32()
    {
        var b = Image.AsSpan();
        BinaryPrimitives.WriteUInt16LittleEndian(b[0x0B..], Bps);
        b[0x0D] = Spc;
        BinaryPrimitives.WriteUInt16LittleEndian(b[0x0E..], Reserved);
        b[0x10] = 2;
        BinaryPrimitives.WriteUInt32LittleEndian(b[0x20..], (uint)(Image.Length / Bps));
        BinaryPrimitives.WriteUInt32LittleEndian(b[0x24..], FatSectors);
        BinaryPrimitives.WriteUInt32LittleEndian(b[0x2C..], 2);
        Encoding.ASCII.GetBytes("FAT32   ").CopyTo(Image, 0x52);
        Fat(0, 0x0FFFFFF8); Fat(1, 0x0FFFFFFF); Fat(2, 0x0FFFFFFF);
    }

    public int Offset(int cluster) => (DataStart + (cluster - 2) * Spc) * Bps;
    public void Fat(int cluster, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Image.AsSpan(Reserved * Bps + cluster * 4), value);
    public void Fill(int cluster, byte[] data) => data.CopyTo(Image, Offset(cluster));
    public void Entry(int dirCluster, int index, byte[] e) => e.CopyTo(Image, Offset(dirCluster) + index * 32);

    public static byte[] Short(string name11, byte attr, int first, int size, bool deleted = false)
    {
        var e = new byte[32];
        Encoding.Latin1.GetBytes(name11).CopyTo(e, 0);
        if (deleted) e[0] = 0xE5;
        e[11] = attr;
        BinaryPrimitives.WriteUInt16LittleEndian(e.AsSpan(20), (ushort)(first >> 16));
        BinaryPrimitives.WriteUInt16LittleEndian(e.AsSpan(26), (ushort)first);
        BinaryPrimitives.WriteUInt16LittleEndian(e.AsSpan(22), (ushort)((10 << 11) | (30 << 5)));   // 10:30
        BinaryPrimitives.WriteUInt16LittleEndian(e.AsSpan(24), (ushort)(((2024 - 1980) << 9) | (5 << 5) | 17)); // 2024-05-17
        BinaryPrimitives.WriteUInt32LittleEndian(e.AsSpan(28), (uint)size);
        return e;
    }

    /// <summary>Entradas de nome longo, pela ordem em que ficam no disco (a última parte primeiro).</summary>
    public static List<byte[]> Lfn(string name, string short11, bool deleted)
    {
        byte sum = 0;
        foreach (var c in Encoding.Latin1.GetBytes(short11)) sum = (byte)(((sum & 1) << 7) + (sum >> 1) + c);
        var parts = (name.Length + 12) / 13;
        var list = new List<byte[]>();
        for (var p = parts; p >= 1; p--)
        {
            var e = new byte[32];
            e[0] = deleted ? (byte)0xE5 : (byte)(p | (p == parts ? 0x40 : 0));
            e[11] = 0x0F;
            e[13] = sum;
            var slots = new[] { 1, 3, 5, 7, 9, 14, 16, 18, 20, 22, 24, 28, 30 };
            for (var k = 0; k < 13; k++)
            {
                var idx = (p - 1) * 13 + k;
                ushort ch = idx < name.Length ? name[idx] : idx == name.Length ? (ushort)0 : (ushort)0xFFFF;
                BinaryPrimitives.WriteUInt16LittleEndian(e.AsSpan(slots[k]), ch);
            }
            list.Add(e);
        }
        return list;
    }
}

/// <summary>Mini disco exFAT: pasta "Fotos" com um ficheiro apagado intacto e outro cujo cluster foi reutilizado.</summary>
sealed class FakeExFat
{
    public const int Bps = 512, Spc = 8, Cluster = Bps * Spc, HeapSector = 32, Clusters = 60;
    public readonly byte[] Image = new byte[(HeapSector + Clusters * Spc) * Bps];

    public FakeExFat()
    {
        var b = Image.AsSpan();
        Encoding.ASCII.GetBytes("EXFAT   ").CopyTo(Image, 3);
        BinaryPrimitives.WriteUInt32LittleEndian(b[0x50..], 24);
        BinaryPrimitives.WriteUInt32LittleEndian(b[0x54..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(b[0x58..], HeapSector);
        BinaryPrimitives.WriteUInt32LittleEndian(b[0x5C..], Clusters);
        BinaryPrimitives.WriteUInt32LittleEndian(b[0x60..], 4);
        b[0x6C] = 9;
        b[0x6D] = 3;
        // FAT: a pasta raiz (cluster 4) é uma cadeia de um cluster
        BinaryPrimitives.WriteUInt32LittleEndian(b[(24 * Bps + 4 * 4)..], 0xFFFFFFFF);
    }

    public int Offset(int cluster) => (HeapSector + (cluster - 2) * Spc) * Bps;
    public void Fill(int cluster, byte[] data) => data.CopyTo(Image, Offset(cluster));
    public void Entry(int dirCluster, int index, byte[] e) => e.CopyTo(Image, Offset(dirCluster) + index * 32);

    public void Used(params int[] clusters)
    {
        foreach (var c in clusters) Image[Offset(2) + (c - 2) / 8] |= (byte)(1 << ((c - 2) % 8));
    }

    public static byte[] Bitmap(int first, int length)
    {
        var e = new byte[32];
        e[0] = 0x81;
        BinaryPrimitives.WriteUInt32LittleEndian(e.AsSpan(20), (uint)first);
        BinaryPrimitives.WriteInt64LittleEndian(e.AsSpan(24), length);
        return e;
    }

    /// <summary>O conjunto de entradas de um ficheiro ou pasta: principal + fluxo + nome.</summary>
    public static byte[][] Set(string name, bool dir, bool deleted, int first, long length)
    {
        var primary = new byte[32];
        primary[0] = (byte)(deleted ? 0x05 : 0x85);
        primary[1] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(primary.AsSpan(4), (ushort)(dir ? 0x10 : 0x20));
        BinaryPrimitives.WriteUInt32LittleEndian(primary.AsSpan(12), (uint)(((2024 - 1980) << 25) | (5 << 21) | (17 << 16) | (10 << 11) | (30 << 5)));
        var stream = new byte[32];
        stream[0] = (byte)(deleted ? 0x40 : 0xC0);
        stream[1] = 3; // espaço reservado + sem cadeia na FAT (seguido no disco)
        stream[3] = (byte)name.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(stream.AsSpan(20), (uint)first);
        BinaryPrimitives.WriteInt64LittleEndian(stream.AsSpan(24), length);
        var nm = new byte[32];
        nm[0] = (byte)(deleted ? 0x41 : 0xC1);
        for (var i = 0; i < name.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(nm.AsSpan(2 + 2 * i), name[i]);
        return [primary, stream, nm];
    }
}

public class RecoveryFsTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "pcopt-recfs-" + Guid.NewGuid().ToString("N")[..8]);
    public RecoveryFsTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    // ---------------- NTFS: ficheiros partidos e clusters reutilizados

    [Fact]
    public void Ficheiro_partido_em_registos_de_extensao_junta_os_pedacos()
    {
        var d = new FakeNtfs();
        d.Fill(60, TestFiles.NonZero(FakeNtfs.Cluster, 1));
        d.Fill(70, TestFiles.NonZero(FakeNtfs.Cluster, 7));
        d.DeleteFragmented(26, "video.bin", 25, 8092, [(60, 1)]);
        d.Extension(27, 26, 1, [(70, 1)]);

        using var v = d.Volume();
        var r = NtfsScanner.Scan(v);
        var f = Assert.Single(r.Files);
        Assert.Equal(RecoveryState.Intact, f.State);
        Assert.Equal([new Run(60, 1), new Run(70, 1)], f.Runs);

        var report = FileRecovery.Recover(v, r.Info, r.Files, _dir);
        var expected = d.Image.AsSpan(60 * FakeNtfs.Cluster, FakeNtfs.Cluster).ToArray().Concat(d.Image.AsSpan(70 * FakeNtfs.Cluster, FakeNtfs.Cluster).ToArray()).Take(8092);
        Assert.Equal(expected, File.ReadAllBytes(report.Recovered.Single()));
    }

    [Fact]
    public void Se_falta_um_pedaco_o_ficheiro_nao_e_oferecido()
    {
        var d = new FakeNtfs();
        d.Fill(60, TestFiles.NonZero(FakeNtfs.Cluster));
        d.DeleteFragmented(26, "video.bin", 25, 8092, [(60, 1)]); // o 2.º pedaço já se perdeu
        using var v = d.Volume();
        var r = NtfsScanner.Scan(v);
        Assert.Empty(r.Files);
        Assert.Equal(1, r.Skipped);
    }

    [Fact]
    public void Clusters_que_outro_apagado_mais_tarde_ocupou_contam_como_perdidos()
    {
        var d = new FakeNtfs();
        d.Fill(80, TestFiles.NonZero(FakeNtfs.Cluster, 1));
        d.Fill(81, TestFiles.NonZero(FakeNtfs.Cluster, 2));
        d.Delete(26, "antigo.bin", 25, 8192, [(80, 2)], changed: new DateTime(2025, 1, 1));
        d.Delete(27, "novo.bin", 25, 8192, [(80, 2)], changed: new DateTime(2025, 6, 1));
        using var v = d.Volume();
        var r = NtfsScanner.Scan(v);
        Assert.Equal(RecoveryState.Overwritten, r.Files.Single(f => f.Name == "antigo.bin").State);
        Assert.Equal(RecoveryState.Intact, r.Files.Single(f => f.Name == "novo.bin").State);
    }

    [Fact]
    public void Mantem_as_pastas_originais_se_pedido()
    {
        var d = new FakeNtfs();
        d.Fill(20, TestFiles.NonZero(FakeNtfs.Cluster));
        d.Delete(26, "foto.jpg", 25, 3000, [(20, 1)]);
        using var v = d.Volume();
        var r = NtfsScanner.Scan(v);
        var report = FileRecovery.Recover(v, r.Info, r.Files, _dir, keepFolders: true);
        Assert.Equal(Path.Combine(_dir, "Users", "Ana", "foto.jpg"), report.Recovered.Single());
    }

    // ---------------- FAT32

    static FakeFat32 Fat()
    {
        var d = new FakeFat32();
        d.Fat(3, 0x0FFFFFFF); d.Fat(8, 0x0FFFFFFF);
        for (var c = 5; c <= 8; c++) d.Fill(c, TestFiles.NonZero(FakeFat32.Cluster, (byte)c));
        d.Entry(2, 0, FakeFat32.Short("DOCS       ", 0x10, 3, 0));
        var lfn = FakeFat32.Lfn("foto de ferias.jpg", "FOTODE~1JPG", deleted: true);
        for (var i = 0; i < lfn.Count; i++) d.Entry(2, 1 + i, lfn[i]);
        d.Entry(2, 1 + lfn.Count, FakeFat32.Short("FOTODE~1JPG", 0x20, 5, 6000, deleted: true));
        d.Entry(2, 2 + lfn.Count, FakeFat32.Short("NOTA    TXT", 0x20, 7, 20, deleted: true));
        d.Entry(2, 3 + lfn.Count, FakeFat32.Short("LIVE    BIN", 0x20, 8, 4096)); // reutilizou o cluster 8
        d.Entry(3, 0, FakeFat32.Short(".          ", 0x10, 3, 0));
        d.Entry(3, 1, FakeFat32.Short("..         ", 0x10, 0, 0));
        d.Entry(3, 2, FakeFat32.Short("RELAT   DOC", 0x20, 8, 100, deleted: true));
        // pasta apagada: a entrada tem E5, mas o que está lá dentro ficou sem marca nenhuma
        d.Entry(2, 4 + lfn.Count, FakeFat32.Short("OLD        ", 0x10, 9, 0, deleted: true));
        d.Entry(9, 0, FakeFat32.Short(".          ", 0x10, 9, 0));
        d.Entry(9, 1, FakeFat32.Short("..         ", 0x10, 0, 0));
        d.Entry(9, 2, FakeFat32.Short("KEEP    TXT", 0x20, 10, 50));
        d.Fill(10, TestFiles.NonZero(FakeFat32.Cluster, 10));
        return d;
    }

    [Fact]
    public void Fat32_acha_apagados_com_nome_longo_e_em_pastas()
    {
        var d = Fat();
        using var v = new StreamVolume(new MemoryStream(d.Image));
        var r = FatScanner.Scan(v);
        Assert.Equal(4, r.Files.Count);
        var keep = r.Files.Single(f => f.Name == "KEEP.TXT");
        Assert.Equal(@"\_LD", keep.Folder);
        Assert.Equal(RecoveryState.Intact, keep.State);

        var foto = r.Files.Single(f => f.Name == "foto de ferias.jpg");
        Assert.Equal(RecoveryState.Intact, foto.State);
        Assert.Equal(new DateTime(2024, 5, 17, 10, 30, 0), foto.Modified);
        Assert.Equal(RecoveryState.Intact, r.Files.Single(f => f.Name == "_OTA.TXT").State);
        var relat = r.Files.Single(f => f.Name == "_ELAT.DOC");
        Assert.Equal(@"\DOCS", relat.Folder);
        Assert.Equal(RecoveryState.Overwritten, relat.State);

        var report = FileRecovery.Recover(v, r.Info, r.Files, _dir);
        Assert.Equal(d.Image.AsSpan(d.Offset(5), 6000).ToArray(), File.ReadAllBytes(Path.Combine(_dir, "foto de ferias.jpg")));
        Assert.Equal(3, report.Recovered.Count);
    }

    [Fact]
    public void Escolhe_o_leitor_pelo_tipo_de_disco()
    {
        using var fat = new StreamVolume(new MemoryStream(Fat().Image));
        Assert.Equal("FAT32", FileRecovery.ScanVolume(fat, null, default).Info.FileSystem);
        using var ntfs = new StreamVolume(new MemoryStream(new FakeNtfs().Image));
        Assert.Equal("NTFS", FileRecovery.ScanVolume(ntfs, null, default).Info.FileSystem);
    }

    // ---------------- exFAT

    [Fact]
    public void ExFat_acha_apagados_na_pasta_e_diz_quais_foram_reutilizados()
    {
        var d = new FakeExFat();
        d.Fill(10, TestFiles.NonZero(FakeExFat.Cluster, 1));
        d.Fill(11, TestFiles.NonZero(FakeExFat.Cluster, 2));
        d.Fill(20, TestFiles.NonZero(FakeExFat.Cluster, 3));
        d.Used(2, 3, 4, 5, 20);
        d.Entry(4, 0, FakeExFat.Bitmap(2, 8));
        var fotos = FakeExFat.Set("Fotos", dir: true, deleted: false, first: 5, length: FakeExFat.Cluster);
        for (var i = 0; i < 3; i++) d.Entry(4, 1 + i, fotos[i]);
        var foto = FakeExFat.Set("foto.jpg", false, true, 10, 6000);
        var gone = FakeExFat.Set("gone.bin", false, true, 20, 100);
        for (var i = 0; i < 3; i++) { d.Entry(5, i, foto[i]); d.Entry(5, 3 + i, gone[i]); }
        // pasta apagada com um ficheiro lá dentro que ficou com a marca de "em uso"
        var old = FakeExFat.Set("Old", dir: true, deleted: true, first: 12, length: FakeExFat.Cluster);
        var keep = FakeExFat.Set("keep.txt", dir: false, deleted: false, first: 13, length: 100);
        for (var i = 0; i < 3; i++) { d.Entry(4, 4 + i, old[i]); d.Entry(12, i, keep[i]); }
        d.Fill(13, TestFiles.NonZero(FakeExFat.Cluster, 5));

        using var v = new StreamVolume(new MemoryStream(d.Image));
        var r = ExFatScanner.Scan(v);
        var f = r.Files.Single(x => x.Name == "foto.jpg");
        Assert.Equal(@"\Fotos", f.Folder);
        Assert.Equal(RecoveryState.Intact, f.State);
        Assert.Equal(RecoveryState.Overwritten, r.Files.Single(x => x.Name == "gone.bin").State);
        var keepFile = r.Files.Single(x => x.Name == "keep.txt");
        Assert.Equal(@"\Old", keepFile.Folder);
        Assert.Equal(RecoveryState.Intact, keepFile.State);

        var report = FileRecovery.Recover(v, r.Info, r.Files.Where(x => x.Name == "foto.jpg").ToList(), _dir);
        Assert.Equal(d.Image.AsSpan(d.Offset(10), 6000).ToArray(), File.ReadAllBytes(report.Recovered.Single()));
    }

    // ---------------- procura profunda e verificação

    [Fact]
    public void Jpeg_com_miniatura_dentro_nao_e_cortado_a_meio()
    {
        var jpg = TestFiles.Jpeg(2000);
        Assert.Equal(jpg.Length, Carver.JpegLength([.. jpg, .. new byte[500]]));
        Assert.Equal(0, Carver.JpegLength(jpg.AsSpan(0, jpg.Length - 2)));
    }

    [Fact]
    public void Procura_profunda_mede_um_video_pelas_caixas()
    {
        var d = new FakeNtfs();
        var mp4 = TestFiles.Mp4();
        d.Fill(150, mp4);
        using var v = d.Volume();
        var r = NtfsScanner.Scan(v);
        var carved = Carver.Scan(v, r.Info, r.Map).Single(c => c.Name.EndsWith(".mp4"));
        Assert.Equal(mp4.Length, carved.Size);
    }

    [Fact]
    public void Procura_profunda_num_disco_sem_tabela_de_ficheiros()
    {
        // um cartão formatado ou de um sistema que a app não lê: tudo é espaço livre, em blocos de 512 bytes
        var image = new byte[64 * 1024];
        var png = TestFiles.Png(3000);
        png.CopyTo(image, 4096);
        using var v = new StreamVolume(new MemoryStream(image));
        var info = new VolumeInfo(512, 512, 0, 0, image.Length / 512, "?");
        var found = Carver.Scan(v, info, Carver.EverythingFree(info.TotalClusters));
        Assert.Equal(png.Length, found.Single().Size);
    }

    [Fact]
    public void Verifica_a_integridade_pela_estrutura()
    {
        static FileIntegrity Check(byte[] data, string ext) => FileIntegrityCheck.Check(new MemoryStream(data), ext);

        var png = TestFiles.Png(4000);
        Assert.Equal(FileIntegrity.Ok, Check(png, ".png"));
        var broken = (byte[])png.Clone();
        broken[100] ^= 0x55; // dentro do IDAT: o CRC já não bate
        Assert.Equal(FileIntegrity.Damaged, Check(broken, ".png"));
        Assert.Equal(FileIntegrity.Damaged, Check(png[..^20], ".png"));

        var jpg = TestFiles.Jpeg(2000);
        Assert.Equal(FileIntegrity.Ok, Check(jpg, ".jpg"));
        Assert.Equal(FileIntegrity.Damaged, Check(jpg[..^100], ".jpg"));

        var zip = TestFiles.Zip();
        Assert.Equal(FileIntegrity.Ok, Check(zip, ".docx"));
        Assert.Equal(FileIntegrity.Damaged, Check(zip[..^30], ".docx"));

        var pdf = TestFiles.Pdf();
        Assert.Equal(FileIntegrity.Ok, Check(pdf, ".pdf"));
        Assert.Equal(FileIntegrity.Damaged, Check(pdf[..^200], ".pdf"));

        var mp4 = TestFiles.Mp4();
        Assert.Equal(FileIntegrity.Ok, Check(mp4, ".mp4"));
        Assert.Equal(FileIntegrity.Damaged, Check(mp4[..^50], ".mp4"));

        Assert.Equal(FileIntegrity.NotChecked, Check([1, 2, 3], ".xyz"));
    }

    [Fact]
    public void Recuperar_diz_quantos_ficheiros_vieram_inteiros()
    {
        var d = new FakeNtfs();
        var png = TestFiles.Png(3000);
        d.Fill(20, png);
        d.Fill(22, TestFiles.NonZero(FakeNtfs.Cluster)); // lixo a fingir ser um PNG
        d.Delete(26, "bom.png", 25, png.Length, [(20, 1)]);
        d.Delete(27, "mau.png", 25, 3000, [(22, 1)]);
        using var v = d.Volume();
        var r = NtfsScanner.Scan(v);
        var report = FileRecovery.Recover(v, r.Info, r.Files, _dir);
        Assert.Equal(1, report.Verified);
        Assert.Equal(1, report.Damaged);
    }

    [Fact]
    public void Reciclagem_e_copias_de_sombra_pesam_mais_na_relevancia()
    {
        DeletedFile F(FileSource s) => new() { Name = "a.docx", Folder = @"\Users\Ana\Documents", Size = 50_000, State = RecoveryState.Intact, Source = s };
        Assert.True(RecoveryRanker.Score(F(FileSource.RecycleBin)) > RecoveryRanker.Score(F(FileSource.ShadowCopy)));
        Assert.True(RecoveryRanker.Score(F(FileSource.ShadowCopy)) > RecoveryRanker.Score(F(FileSource.Disk)));
    }

    [Fact]
    public void Ficheiros_de_ficheiro_normal_copiam_se_sem_ler_o_disco()
    {
        // Reciclagem e cópias de sombra são ficheiros inteiros: não precisam do disco em bruto nem de outro disco
        var src = Path.Combine(_dir, "origem.txt");
        File.WriteAllText(src, "conteudo");
        var f = new DeletedFile { Name = "origem.txt", Folder = @"\Users\Ana", Size = 8, Source = FileSource.RecycleBin, SourcePath = src, State = RecoveryState.Intact };
        var dest = Path.Combine(_dir, "saida");
        var report = FileRecovery.Recover(null, null, [f], dest);
        Assert.Equal("conteudo", File.ReadAllText(report.Recovered.Single()));
        // mesmo disco de onde vem: permitido, porque o original não é tocado
        FileRecovery.ValidateDestination(dest, Path.GetPathRoot(dest)![0], [f]);
    }
}
