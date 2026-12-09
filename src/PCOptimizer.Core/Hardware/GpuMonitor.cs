namespace PCOptimizer.Core.Hardware;

/// <summary>
/// Uma leitura de todas as placas gráficas, com a hora. Em cada fonte: null = a leitura falhou; vazia = não há placas
/// dessa fonte (ex.: sem NVIDIA).
/// </summary>
/// <param name="Nvidia">nvidia-smi (temperatura, ventoinha, energia, uso)</param>
/// <param name="EngineLoad">uso da placa principal pelos contadores do Windows (qualquer marca)</param>
/// <param name="AmdIntel">LibreHardwareMonitor nas placas AMD e Intel (temperatura quando o driver a dá)</param>
public sealed record GpuSnapshot(DateTime When, List<GpuSensor>? Nvidia, double? EngineLoad, List<GpuSensor>? AmdIntel)
{
    /// <summary>
    /// A placa a mostrar: a NVIDIA se houver; senão a AMD/Intel com temperatura (a dedicada, num portátil híbrido);
    /// senão a primeira AMD/Intel. Null quando nenhuma fonte deu uma placa.
    /// </summary>
    public GpuSensor? Primary => Nvidia?.FirstOrDefault()
        ?? AmdIntel?.FirstOrDefault(g => g.TempC is not null)
        ?? AmdIntel?.FirstOrDefault();

    /// <summary>O uso a mostrar: o da própria placa se a fonte o deu, senão o dos contadores do Windows.</summary>
    public double? Load => Primary?.LoadPercent ?? EngineLoad;

    /// <summary>Alguma fonte falhou nesta leitura (diferente de "não há placa dessa marca").</summary>
    public bool AnyFailed => Nvidia is null || AmdIntel is null;
}

/// <summary>
/// A fonte única das leituras da placa gráfica para o Início, o Centro de saúde e O meu PC. Se uma leitura recente
/// serve, devolve-a; se já há uma a decorrer, todos esperam por essa (nunca dois nvidia-smi ao mesmo tempo).
/// Cancelar um pedido só deixa de esperar; a leitura partilhada só é cancelada (nvidia-smi morto) quando já ninguém
/// espera por ela.
/// </summary>
public sealed class GpuMonitor
{
    public delegate Task<List<GpuSensor>?> SensorSource(CancellationToken ct);
    public delegate Task<double?> LoadSource(CancellationToken ct);

    public static GpuMonitor Shared { get; } = new(
        Sensors.ReadNvidiaAsync,
        ct => Task.Run(() => GpuEngine.Read(ct), ct),
        LibreGpu.ReadAsync);

    /// <summary>Quanto tempo uma leitura serve a quem não diz nada (as páginas atualizam de 5 em 5 s).</summary>
    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromSeconds(4);

    readonly SensorSource _nvidia, _amdIntel;
    readonly LoadSource _engine;
    readonly Func<DateTime> _clock;
    readonly object _gate = new();
    Task<GpuSnapshot>? _inflight;
    CancellationTokenSource? _readCts;
    int _waiters;

    public GpuMonitor(SensorSource nvidia, LoadSource engine, SensorSource amdIntel, Func<DateTime>? clock = null)
    {
        _nvidia = nvidia;
        _engine = engine;
        _amdIntel = amdIntel;
        _clock = clock ?? (() => DateTime.Now);
    }

    /// <summary>A última leitura completa (null antes da primeira).</summary>
    public GpuSnapshot? Last { get; private set; }

    /// <summary>Quantas leituras às fontes já se fizeram (para os testes confirmarem que não há repetidas).</summary>
    public int Reads { get; private set; }

    public async Task<GpuSnapshot> GetAsync(TimeSpan? maxAge = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Task<GpuSnapshot> task;
        lock (_gate)
        {
            if (Last is { } last && _clock() - last.When <= (maxAge ?? DefaultMaxAge)) return last;
            // uma leitura já cancelada (todos desistiram) não serve a quem chega agora: começa outra
            if (_inflight is null || _readCts is null || _readCts.IsCancellationRequested)
            {
                _readCts = new CancellationTokenSource();
                _inflight = ReadAllAsync(_readCts);
            }
            task = _inflight;
            _waiters++;
        }
        try
        {
            return await task.WaitAsync(ct);
        }
        finally
        {
            lock (_gate)
            {
                _waiters--;
                // o último a desistir cancela a leitura (mata o nvidia-smi); quem ainda espera mantém-na viva
                if (_waiters == 0 && ct.IsCancellationRequested && ReferenceEquals(_inflight, task) && !task.IsCompleted)
                    _readCts!.Cancel();
            }
        }
    }

    async Task<GpuSnapshot> ReadAllAsync(CancellationTokenSource cts)
    {
        var ct = cts.Token;
        await Task.Yield(); // o _inflight fica guardado antes de a leitura poder acabar
        try
        {
            Reads++;
            var nvidia = Guard(_nvidia(ct));
            var engine = Guard(_engine(ct));
            var amdIntel = Guard(_amdIntel(ct));
            await Task.WhenAll(nvidia, engine, amdIntel);
            ct.ThrowIfCancellationRequested();
            var snap = new GpuSnapshot(_clock(), nvidia.Result, engine.Result, amdIntel.Result);
            lock (_gate) Last = snap;
            return snap;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_readCts, cts))
                {
                    _inflight = null;
                    _readCts = null;
                }
                cts.Dispose();
            }
        }
    }

    /// <summary>Uma fonte que rebenta conta como "falhou" (null); o cancelamento passa.</summary>
    static async Task<T?> Guard<T>(Task<T?> read)
    {
        try { return await read; }
        catch (OperationCanceledException) { throw; }
        catch { return default; }
    }
}
