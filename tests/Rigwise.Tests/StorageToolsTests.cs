using Rigwise.Core.Storage;
using Xunit;

namespace Rigwise.Tests;

public class StorageToolsTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "rigwise-cli-st-" + Guid.NewGuid().ToString("N")[..8]);
    public StorageToolsTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    string Write(string rel, byte[] data, DateTime? when = null)
    {
        var path = Path.Combine(_dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
        if (when != null) File.SetLastWriteTime(path, when.Value);
        return path;
    }

    static byte[] Bytes(int length, byte seed) => Enumerable.Range(0, length).Select(i => (byte)(seed + i % 200)).ToArray();

    // ---------------- duplicados

    [Fact]
    public void Acha_copias_iguais_e_ignora_as_que_so_tem_o_mesmo_tamanho()
    {
        Write("a.bin", Bytes(5000, 1));
        Write(@"sub\copia.bin", Bytes(5000, 1));
        Write(@"sub\outra.bin", Bytes(5000, 2)); // mesmo tamanho, conteúdo diferente
        Write("unico.bin", Bytes(7000, 1));
        Write(@"node_modules\x.bin", Bytes(5000, 1)); // pasta ignorada

        var groups = DuplicateFinder.FindDuplicates([_dir], 1024);
        var g = Assert.Single(groups);
        Assert.Equal(2, g.Files.Count);
        Assert.Equal(5000, g.Wasted);
        Assert.All(g.Files, f => Assert.DoesNotContain("node_modules", f.Path));
    }

    [Fact]
    public void Diferenca_so_no_fim_do_ficheiro_nao_e_duplicado()
    {
        var a = Bytes(200_000, 1);
        var b = (byte[])a.Clone();
        b[^1] ^= 0xFF; // o início (64 KB) é igual: só a comparação completa o apanha
        Write("a.bin", a);
        Write("b.bin", b);
        Assert.Empty(DuplicateFinder.FindDuplicates([_dir], 1024));
    }

    [Fact]
    public void Nunca_apaga_a_ultima_copia()
    {
        var p1 = Write("a.bin", Bytes(5000, 1), new DateTime(2020, 1, 1));
        var p2 = Write("b.bin", Bytes(5000, 1), new DateTime(2021, 1, 1));
        var group = Assert.Single(DuplicateFinder.FindDuplicates([_dir], 1024));

        var (bytes, items, failed) = DuplicateFinder.RecycleDuplicates([(group, group.Files)]); // escolheu todas
        Assert.Equal((0, 0, 2), (bytes, items, failed));
        Assert.True(File.Exists(p1) && File.Exists(p2));
    }

    [Fact]
    public void Grupo_ordena_do_mais_antigo_para_o_mais_recente()
    {
        Write("novo.bin", Bytes(5000, 1), new DateTime(2024, 1, 1));
        Write("velho.bin", Bytes(5000, 1), new DateTime(2019, 1, 1));
        var g = Assert.Single(DuplicateFinder.FindDuplicates([_dir], 1024));
        Assert.EndsWith("velho.bin", g.Files[0].Path);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\x.dll", true)]
    [InlineData(@"D:\Program Files (x86)\App\a.exe", true)]
    [InlineData(@"C:\ProgramData\x", true)]
    [InlineData(@"C:\Users\Ana\Documents\a.docx", false)]
    [InlineData(@"D:\Fotos\Windows\a.jpg", false)]
    public void Pastas_do_sistema_e_dos_programas_sao_protegidas(string path, bool expected) =>
        Assert.Equal(expected, DuplicateFinder.IsProtected(path));

    [Fact]
    public void Ficheiros_grandes_e_antigos()
    {
        Write("velho.iso", Bytes(300_000, 1), DateTime.Now.AddDays(-800));
        Write("recente.iso", Bytes(400_000, 1), DateTime.Now.AddDays(-2));
        Write("pequeno.txt", Bytes(100, 1), DateTime.Now.AddDays(-900));
        var big = DuplicateFinder.LargeOldFiles([_dir], 100_000, 365, 10);
        Assert.EndsWith("velho.iso", Assert.Single(big).Path);
    }

    // ---------------- saúde do disco

    [Fact]
    public void Le_a_saude_de_varios_discos()
    {
        const string json = """
            [{"Name":"WDS500G3X0C","Status":"Healthy","Temp":38,"Wear":3,"Hours":1200,"Errors":0,"Letters":["C"]},
             {"Name":"ST1000DM010","Status":"Healthy","Temp":null,"Wear":null,"Hours":null,"Errors":0,"Letters":["E","F"]}]
            """;
        var disks = DiskHealth.Parse(json);
        Assert.Equal(2, disks.Count);
        Assert.Equal(["C"], disks[0].Letters);
        Assert.Equal(38, disks[0].TempC);
        Assert.Equal(HealthLevel.Good, disks[0].Level);
        Assert.Equal(["E", "F"], disks[1].Letters);
        Assert.Null(disks[1].TempC);
    }

    [Fact]
    public void Um_disco_so_vem_como_objeto_e_uma_letra_so_como_texto()
    {
        var d = Assert.Single(DiskHealth.Parse("""{"Name":"X","Status":"Healthy","Temp":40,"Wear":1,"Hours":5,"Errors":0,"Letters":"C"}"""));
        Assert.Equal(["C"], d.Letters);
    }

    [Theory]
    [InlineData("Healthy", 40, 3, 0, HealthLevel.Good)]
    [InlineData("Healthy", 40, 75, 0, HealthLevel.Warning)]
    [InlineData("Healthy", 72, 3, 0, HealthLevel.Warning)]
    [InlineData("Healthy", 40, 95, 0, HealthLevel.Bad)]
    [InlineData("Healthy", 40, 3, 4, HealthLevel.Bad)]
    [InlineData("Warning", 40, 3, 0, HealthLevel.Bad)]
    [InlineData("", null, null, null, HealthLevel.Unknown)]
    public void Classifica_a_saude(string status, int? temp, int? wear, int? errors, HealthLevel expected) =>
        Assert.Equal(expected, new DiskHealthInfo("d", status, temp, wear, null, errors, []).Level);

    [Fact]
    public void Resposta_vazia_ou_estragada_nao_rebenta()
    {
        Assert.Empty(DiskHealth.Parse(""));
        Assert.Empty(DiskHealth.Parse("   "));
    }

    // ---------------- velocidade

    [Fact]
    public void Teste_de_velocidade_mede_e_nao_deixa_ficheiros()
    {
        var folder = Path.Combine(_dir, "speed");
        var r = DiskSpeed.Run(folder, 16);
        Assert.True(r.WriteMBps > 0 && r.ReadMBps > 0);
        Assert.False(Directory.Exists(folder)); // a pasta criada para o teste também sai
    }

    // ---------------- cópia de segurança

    [Fact]
    public void Copia_so_o_que_mudou_e_nunca_apaga_no_destino()
    {
        var src = Path.Combine(_dir, "origem");
        var dst = Path.Combine(_dir, "destino");
        Write(@"origem\a.txt", Bytes(100, 1));
        Write(@"origem\sub\b.txt", Bytes(200, 2));
        Write(@"origem\Thumbs.db", Bytes(10, 3));
        Write(@"origem\~$lock.docx", Bytes(10, 3));

        var first = Backup.Run([src], dst);
        Assert.Equal((2, 0, 0), (first.Copied, first.Unchanged, first.Failed));
        Assert.True(File.Exists(Path.Combine(dst, "origem", "sub", "b.txt")));

        var second = Backup.Run([src], dst);
        Assert.Equal((0, 2), (second.Copied, second.Unchanged));

        Write(@"origem\a.txt", Bytes(150, 9)); // mudou
        File.Delete(Path.Combine(src, "sub", "b.txt")); // apagado na origem: o destino fica com ele
        var third = Backup.Run([src], dst);
        Assert.Equal(1, third.Copied);
        Assert.True(File.Exists(Path.Combine(dst, "origem", "sub", "b.txt")));
        Assert.Equal(150, new FileInfo(Path.Combine(dst, "origem", "a.txt")).Length);
    }

    [Fact]
    public void Duas_pastas_com_o_mesmo_nome_nao_se_misturam()
    {
        Write(@"d\Fotos\praia.jpg", Bytes(100, 1));
        Write(@"e\Fotos\praia.jpg", Bytes(200, 2));
        var dst = Path.Combine(_dir, "destino");

        var r = Backup.Run([Path.Combine(_dir, "d", "Fotos"), Path.Combine(_dir, "e", "Fotos")], dst);

        Assert.Equal(2, r.Copied);
        Assert.Equal(100, new FileInfo(Path.Combine(dst, "Fotos", "praia.jpg")).Length);
        Assert.Equal(200, new FileInfo(Path.Combine(dst, "Fotos (e)", "praia.jpg")).Length);
    }

    [Fact]
    public void Destino_dentro_da_origem_e_recusado()
    {
        var src = Path.Combine(_dir, "origem");
        Write(@"origem\a.txt", Bytes(10, 1));
        Assert.Throws<InvalidOperationException>(() => Backup.Run([src], Path.Combine(src, "copia")));
        Assert.Throws<InvalidOperationException>(() => Backup.Run([src], src));
        Assert.False(Directory.Exists(Path.Combine(src, "copia")));
    }

    [Fact]
    public void Avisa_quando_a_copia_fica_no_mesmo_disco()
    {
        Assert.True(Backup.SameDrive(@"C:\Users\a", @"c:\Backups"));
        Assert.False(Backup.SameDrive(@"C:\Users\a", @"D:\Backups"));
    }
}
