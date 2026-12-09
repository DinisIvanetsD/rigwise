using PCOptimizer.Core.Util;
namespace PCOptimizer.Core.Diagnostics;

public interface IDiagnosticCheck
{
    string Name { get; }
    Task<IEnumerable<Finding>> RunAsync(CancellationToken ct);
}

public static class DiagnosticsEngine
{
    public static IReadOnlyList<IDiagnosticCheck> Checks { get; } = new IDiagnosticCheck[]
    {
        new ResourceCheck(),
        new DiskCheck(),
        new EventLogCheck(),
        new DriverCheck(),
        new SystemCheck(),
        new GameCheck(),
    };

    /// <summary>Quantas verificações o diagnóstico faz (para mostrar "x de y").</summary>
    public static int CheckCount => Checks.Count;

    public static Task<List<Finding>> RunAsync(IProgress<string>? progress = null, CancellationToken ct = default, IProgress<double>? fraction = null) =>
        RunChecksAsync(Checks, progress, ct, fraction);

    /// <summary>Corre estas verificações (os testes passam verificações próprias, ex.: uma que falha).</summary>
    public static async Task<List<Finding>> RunChecksAsync(IReadOnlyList<IDiagnosticCheck> checks, IProgress<string>? progress = null, CancellationToken ct = default, IProgress<double>? fraction = null)
    {
        var all = new List<Finding>();
        for (var i = 0; i < checks.Count; i++)
        {
            var check = checks[i];
            fraction?.Report((double)i / checks.Count);
            progress?.Report($"A verificar: {check.Name}…");
            try
            {
                all.AddRange(await Task.Run(() => check.RunAsync(ct), ct));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                all.Add(new Finding
                {
                    Category = check.Name,
                    Severity = Severity.Info,
                    Title = Loc.T($"Não foi possível verificar: {check.Name}"),
                    Description = ex.Message,
                    Unverified = true,
                });
            }
        }
        fraction?.Report(1);
        progress?.Report(Loc.T("Análise concluída."));
        return all.OrderBy(f => f.Severity).ToList();
    }
}
