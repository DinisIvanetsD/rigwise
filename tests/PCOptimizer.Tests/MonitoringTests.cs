using System.Diagnostics;
using System.Management;
using LibreHardwareMonitor.Hardware;
using PCOptimizer.Core;
using PCOptimizer.Core.Diagnostics;
using PCOptimizer.Core.Hardware;
using PCOptimizer.Core.Util;
using Xunit;

namespace PCOptimizer.Tests;

/// <summary>
/// Cancelamento, tempos limite e a leitura partilhada das placas gráficas. Os testes do Shell correm processos
/// reais (powershell, cmd); os do GpuMonitor e das placas AMD/Intel usam fontes simuladas: não provam que funciona
/// numa placa AMD ou Intel a sério, só que a app trata bem o que essas fontes devolvem.
/// </summary>
public class MonitoringTests
{
    // ---------- Shell: cancelamento a sério de processos ----------

    /// <summary>Processos vivos cuja linha de comandos tem este marcador.</summary>
    static List<int> Alive(string marker)
    {
        var pids = new List<int>();
        Wmi.Each($"SELECT ProcessId FROM Win32_Process WHERE CommandLine LIKE '%{marker}%' AND NOT Name = 'WMIC.exe'",
            o => pids.Add(Convert.ToInt32(o["ProcessId"])));
        return pids;
    }

    static async Task WaitUntil(Func<bool> cond, int ms = 10_000)
    {
        var sw = Stopwatch.StartNew();
        while (!cond() && sw.ElapsedMilliseconds < ms) await Task.Delay(100);
    }

    [Fact]
    public async Task Cancelar_mata_o_processo_e_os_filhos()
    {
        var marker = "rigwise-test-" + Guid.NewGuid().ToString("N");
        using var cts = new CancellationTokenSource();
        // cmd abre um powershell filho: os dois têm de morrer
        var run = Shell.RunAsync("cmd.exe", $"/c powershell -NoProfile -Command \"Start-Sleep -Seconds 60 # {marker}\"", 120_000, ct: cts.Token);
        await WaitUntil(() => Alive(marker).Count > 0);
        Assert.NotEmpty(Alive(marker));

        var sw = Stopwatch.StartNew();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.True(sw.ElapsedMilliseconds < 10_000, $"o cancelamento demorou {sw.ElapsedMilliseconds} ms");
        await WaitUntil(() => Alive(marker).Count == 0, 5_000);
        Assert.Empty(Alive(marker));
    }

    [Fact]
    public async Task Tempo_limite_mata_o_processo_e_devolve_menos_um()
    {
        var marker = "rigwise-test-" + Guid.NewGuid().ToString("N");
        var r = await Shell.RunAsync("powershell.exe", $"-NoProfile -Command \"Start-Sleep -Seconds 60 # {marker}\"", 1_500);
        Assert.Equal(-1, r.ExitCode);
        await WaitUntil(() => Alive(marker).Count == 0, 5_000);
        Assert.Empty(Alive(marker));
    }

    [Fact]
    public async Task Ja_cancelado_nem_comeca_o_processo()
    {
        var marker = "rigwise-test-" + Guid.NewGuid().ToString("N");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Shell.RunAsync("powershell.exe", $"-NoProfile -Command \"Start-Sleep 30 # {marker}\"", ct: new CancellationToken(true)));
        Assert.Empty(Alive(marker));
    }

    [Fact]
    public async Task Processo_que_acaba_devolve_a_saida()
    {
        var r = await Shell.RunAsync("cmd.exe", "/c echo ola", 10_000);
        Assert.True(r.Ok);
        Assert.Equal("ola", r.StdOut.Trim());
    }

    // ---------- WMI ----------

    [Fact]
    public void Wmi_ja_cancelado_nao_consulta()
    {
        var called = false;
        Assert.ThrowsAny<OperationCanceledException>(() =>
            Wmi.Query("SELECT Caption FROM Win32_OperatingSystem", TimeSpan.FromSeconds(5), new CancellationToken(true), _ => called = true));
        Assert.False(called);
    }

    [Fact]
    public void Wmi_com_tempo_limite_devolve_os_resultados()
    {
        var names = new List<string>();
        Wmi.Query("SELECT Caption FROM Win32_OperatingSystem", TimeSpan.FromSeconds(10), CancellationToken.None, o => names.Add(o["Caption"]?.ToString() ?? ""));
        Assert.Single(names);
    }

    [Fact]
    public void Wmi_cancelado_a_meio_para_de_ler()
    {
        using var cts = new CancellationTokenSource();
        var seen = 0;
        Assert.ThrowsAny<OperationCanceledException>(() =>
            Wmi.Query("SELECT Name FROM Win32_Process", TimeSpan.FromSeconds(10), cts.Token, _ => { if (++seen == 2) cts.Cancel(); }));
        Assert.Equal(2, seen);
    }

    // ---------- GpuMonitor: uma leitura partilhada ----------

    static readonly GpuSensor Rtx = new("NVIDIA GeForce RTX 3060 Ti", 60, 40, 120, 55);

    sealed class Fake
    {
        public int Calls;
        public TaskCompletionSource Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Wait;
        public CancellationToken LastToken;
        public List<GpuSensor>? Nvidia = new() { Rtx };
        public double? Engine = 55;
        public List<GpuSensor>? AmdIntel = new();
        public Exception? Throw;
        public DateTime Now = new(2026, 12, 9, 12, 0, 0);

        public GpuMonitor Monitor() => new(NvidiaRead, ct => Task.FromResult(Engine), ct => Task.FromResult(AmdIntel), () => Now);

        async Task<List<GpuSensor>?> NvidiaRead(CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            LastToken = ct;
            if (Wait) await Gate.Task.WaitAsync(ct);
            if (Throw is not null) throw Throw;
            return Nvidia;
        }
    }

    [Fact]
    public async Task Pedidos_ao_mesmo_tempo_fazem_uma_so_leitura()
    {
        var f = new Fake { Wait = true };
        var m = f.Monitor();
        var a = m.GetAsync();
        var b = m.GetAsync();
        var c = m.GetAsync();
        f.Gate.SetResult();
        var all = await Task.WhenAll(a, b, c);
        Assert.Equal(1, f.Calls);
        Assert.Equal(1, m.Reads);
        Assert.All(all, s => Assert.Same(all[0], s));
    }

    [Fact]
    public async Task Leitura_recente_e_reaproveitada_e_a_antiga_nao()
    {
        var f = new Fake();
        var m = f.Monitor();
        var first = await m.GetAsync();
        f.Now = f.Now.AddSeconds(3);
        Assert.Same(first, await m.GetAsync()); // dentro dos 4 s
        f.Now = f.Now.AddSeconds(2);
        var second = await m.GetAsync();         // 5 s depois: lê outra vez
        Assert.NotSame(first, second);
        Assert.Equal(2, f.Calls);
        Assert.Equal(f.Now, second.When);
    }

    [Fact]
    public async Task Fonte_que_falha_fica_null_e_nao_zero()
    {
        var f = new Fake { Throw = new InvalidOperationException("nvidia-smi rebentou"), Engine = null };
        var s = await f.Monitor().GetAsync();
        Assert.Null(s.Nvidia);
        Assert.True(s.AnyFailed);
        Assert.Null(s.Primary);
        Assert.Null(s.Load);
    }

    [Fact]
    public async Task O_ultimo_a_desistir_cancela_a_leitura_partilhada()
    {
        var f = new Fake { Wait = true };
        var m = f.Monitor();
        using var cts = new CancellationTokenSource();
        var a = m.GetAsync(null, cts.Token);
        await WaitUntil(() => f.Calls == 1);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a);
        await WaitUntil(() => f.LastToken.IsCancellationRequested, 2_000);
        Assert.True(f.LastToken.IsCancellationRequested); // a fonte (o nvidia-smi) recebeu o cancelamento
        Assert.Null(m.Last);                              // nada de meio-lido ficou guardado
    }

    [Fact]
    public async Task Desistir_um_nao_cancela_a_leitura_dos_outros()
    {
        var f = new Fake { Wait = true };
        var m = f.Monitor();
        using var cts = new CancellationTokenSource();
        var quits = m.GetAsync(null, cts.Token);
        var stays = m.GetAsync();
        await WaitUntil(() => f.Calls == 1);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => quits);
        Assert.False(f.LastToken.IsCancellationRequested);
        f.Gate.SetResult();
        Assert.Equal(Rtx, (await stays).Primary);
        Assert.Equal(1, f.Calls);
    }

    [Fact]
    public async Task Quem_chega_depois_de_uma_leitura_cancelada_tem_uma_nova()
    {
        var f = new Fake { Wait = true };
        var m = f.Monitor();
        using var cts = new CancellationTokenSource();
        var a = m.GetAsync(null, cts.Token);
        await WaitUntil(() => f.Calls == 1);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a);
        f.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Gate.SetResult();
        var b = await m.GetAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(Rtx, b.Primary);
        Assert.Equal(2, f.Calls);
    }

    // ---------- Escolha da placa (NVIDIA, AMD, Intel) ----------

    static readonly GpuSensor Radeon = new("AMD Radeon RX 7800 XT", 58, 30, 180, 40);
    static readonly GpuSensor IntelIgpu = new("Intel(R) UHD Graphics 770", null, null, null, null);

    [Fact]
    public void Nvidia_tem_prioridade()
    {
        var s = new GpuSnapshot(DateTime.Now, new() { Rtx }, 10, new() { IntelIgpu });
        Assert.Equal(Rtx, s.Primary);
        Assert.Equal(55, s.Load); // o uso do nvidia-smi, não o dos contadores
    }

    [Fact]
    public void Amd_com_temperatura_ganha_a_intel_integrada()
    {
        var s = new GpuSnapshot(DateTime.Now, new(), 33, new() { IntelIgpu, Radeon });
        Assert.Equal(Radeon, s.Primary);
    }

    [Fact]
    public void Intel_sem_temperatura_mostra_o_uso_dos_contadores_e_nao_inventa_graus()
    {
        var s = new GpuSnapshot(DateTime.Now, new(), 12, new() { IntelIgpu });
        Assert.Equal(IntelIgpu, s.Primary);
        Assert.Null(s.Primary!.TempC);
        Assert.Equal(12, s.Load);
        Assert.False(s.AnyFailed);
    }

    [Fact]
    public void Sem_placas_e_sem_falhas_nao_ha_placa_nem_falha()
    {
        var s = new GpuSnapshot(DateTime.Now, new(), null, new());
        Assert.Null(s.Primary);
        Assert.False(s.AnyFailed);
    }

    // ---------- LibreHardwareMonitor (AMD/Intel): que sensores se aceitam ----------

    [Fact]
    public void Amd_usa_a_temperatura_do_nucleo_e_nao_a_hot_spot()
    {
        var g = LibreGpu.FromSensors("AMD Radeon RX 7800 XT", new List<(SensorType, string, float?)>
        {
            (SensorType.Temperature, "GPU Hot Spot", 88),
            (SensorType.Temperature, "GPU Core", 61.4f),
            (SensorType.Temperature, "GPU Memory", 70),
            (SensorType.Load, "GPU Core", 37.6f),
            (SensorType.Power, "GPU Package", 182.3f),
            (SensorType.Control, "GPU Fan", 41),
        });
        Assert.Equal(61, g.TempC);
        Assert.Equal(38, g.LoadPercent);
        Assert.Equal(182.3, g.PowerW);
        Assert.Equal(41, g.FanPercent);
    }

    [Theory]
    [InlineData(0f)]    // driver sem sensor
    [InlineData(255f)]  // "não disponível" em alguns drivers
    [InlineData(-40f)]
    public void Temperaturas_impossiveis_ficam_sem_leitura(float bogus)
    {
        var g = LibreGpu.FromSensors("Intel Arc A770", new List<(SensorType, string, float?)> { (SensorType.Temperature, "GPU Core", bogus) });
        Assert.Null(g.TempC);
    }

    [Fact]
    public void Sem_sensor_de_nucleo_usa_outra_temperatura_valida_mas_nunca_a_hot_spot_nem_a_memoria()
    {
        var g = LibreGpu.FromSensors("Intel Arc A770", new List<(SensorType, string, float?)>
        {
            (SensorType.Temperature, "GPU Memory", 75),
            (SensorType.Temperature, "GPU Hot Spot", 90),
        });
        Assert.Null(g.TempC);

        var pkg = LibreGpu.FromSensors("Intel Arc A770", new List<(SensorType, string, float?)> { (SensorType.Temperature, "GPU Package", 55) });
        Assert.Equal(55, pkg.TempC);
    }

    // ---------- Pontuação quando a monitorização falha ----------

    sealed class Check(string name, Func<IEnumerable<Finding>> run) : IDiagnosticCheck
    {
        public string Name => name;
        public Task<IEnumerable<Finding>> RunAsync(CancellationToken ct) => Task.FromResult(run());
    }

    sealed class Sync<T>(List<T> into) : IProgress<T> { public void Report(T v) => into.Add(v); }

    [Fact]
    public async Task Verificacao_que_falha_fica_por_verificar_e_nao_conta_como_bem()
    {
        var progress = new List<double>();
        var checks = new IDiagnosticCheck[]
        {
            new Check("Sensores", () => throw new ManagementException("WMI em baixo")),
            new Check("Disco", () => new[] { new Finding { Category = "Disco", Severity = Severity.Warning, Title = "Pouco espaço", Description = "" } }),
        };
        var findings = await DiagnosticsEngine.RunChecksAsync(checks, fraction: new Sync<double>(progress));

        var failed = Assert.Single(findings, f => f.Unverified);
        Assert.Equal(Severity.Info, failed.Severity);
        var verified = checks.Length - findings.Count(f => f.Unverified);
        Assert.Equal(1, verified);
        Assert.Equal(94, Dashboard.HealthScore(0, 1, verified)); // só o aviso tira pontos; a falha não dá nem tira
        Assert.Equal(new[] { 0, 0.5, 1 }, progress);
    }

    [Fact]
    public async Task Todas_as_verificacoes_falham_nao_ha_pontuacao()
    {
        var checks = new IDiagnosticCheck[] { new Check("A", () => throw new Exception()), new Check("B", () => throw new Exception()) };
        var findings = await DiagnosticsEngine.RunChecksAsync(checks);
        Assert.Null(Dashboard.HealthScore(0, 0, checks.Length - findings.Count(f => f.Unverified)));
    }

    [Fact]
    public async Task Cancelar_o_diagnostico_nao_vira_verificacao_falhada()
    {
        using var cts = new CancellationTokenSource();
        var checks = new IDiagnosticCheck[] { new Check("A", () => { cts.Cancel(); cts.Token.ThrowIfCancellationRequested(); return []; }) };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DiagnosticsEngine.RunChecksAsync(checks, ct: cts.Token));
    }
}
