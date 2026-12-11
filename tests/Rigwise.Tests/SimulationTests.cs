using Rigwise.Core.History;
using Rigwise.Core.Optimization;
using Rigwise.Core.Recovery;
using Rigwise.Core.Storage;
using Rigwise.Core.Util;
using Xunit;

namespace Rigwise.Tests;

// liga o modo simulação (global): sem correr sozinho, faz falhar outros testes ao mesmo tempo (ex.: o instalador)
[CollectionDefinition("history", DisableParallelization = true)]
public class HistoryCollection { }

/// <summary>Em modo simulação nada pode mudar no PC — nem um ficheiro.</summary>
[Collection("history")]
public class SimulationTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "rigwise-cli-sim-" + Guid.NewGuid().ToString("N")[..8]);

    public SimulationTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "importante.txt"), "não apagar");
        Simulation.Enabled = true;
    }

    public void Dispose()
    {
        Simulation.Enabled = false;
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Apagar_pastas_nao_apaga_nada()
    {
        var ex = Assert.Throws<SimulatedException>(() => FolderAdvisor.RecycleContents(_dir));
        Assert.Contains("Reciclagem", ex.Message);
        Assert.True(File.Exists(Path.Combine(_dir, "importante.txt")));
    }

    [Fact]
    public async Task Ajustes_nao_sao_aplicados()
    {
        var tweak = TweakCatalog.Profiles.SelectMany(p => p.Tweaks).First();
        await Assert.ThrowsAsync<SimulatedException>(() => TweakEngine.ApplyAsync(tweak));
    }

    [Fact]
    public async Task Recuperar_ficheiros_nao_escreve_nada()
    {
        var other = Path.GetPathRoot(_dir)![0] == 'Z' ? "Y" : "Z";
        await Assert.ThrowsAsync<SimulatedException>(() => FileRecovery.RecoverAsync(new RecoverySession(other), [], _dir, false, null, default));
        Assert.Single(Directory.GetFiles(_dir));
    }

    [Fact]
    public void Copia_de_seguranca_e_ferramentas_de_disco_nao_escrevem_nada()
    {
        var src = Path.Combine(_dir, "src");
        Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, "a.txt"), "x");
        var dst = Path.Combine(_dir, "dst");
        Assert.Throws<SimulatedException>(() => Backup.Run([src], dst));
        Assert.False(Directory.Exists(dst));
        Assert.Throws<SimulatedException>(() => DiskSpeed.Run(Path.Combine(_dir, "speed"), 4));
        Assert.Throws<SimulatedException>(() => DuplicateFinder.RecycleFiles([new FoundFile(Path.Combine(src, "a.txt"), 1, DateTime.Now)]));
        Assert.True(File.Exists(Path.Combine(src, "a.txt")));
    }

    [Fact]
    public void Arranque_nao_e_alterado()
    {
        var item = new StartupItem { Name = "Teste", Command = "x", Location = "y" };
        Assert.Throws<SimulatedException>(() => StartupManager.SetEnabled(item, false));
    }

    [Fact]
    public async Task Ponto_de_restauro_nao_e_criado()
    {
        Assert.Contains("Simulação", await TweakEngine.CreateRestorePointAsync("teste"));
    }

    [Fact]
    public async Task Ferramentas_de_reparacao_so_dizem_o_que_fariam()
    {
        Assert.Contains("SFC", await Rigwise.Core.Diagnostics.Tools.SystemFileCheck());
    }

    [Fact]
    public void Fechar_programas_nao_fecha_nada()
    {
        Assert.Throws<SimulatedException>(() => ProcessSampler.Kill("notepad"));
    }
}
