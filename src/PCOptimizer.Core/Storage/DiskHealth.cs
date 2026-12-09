using System.Runtime.InteropServices;
using System.Text.Json;
using PCOptimizer.Core.Util;

namespace PCOptimizer.Core.Storage;

public enum HealthLevel { Good, Warning, Bad, Unknown }

public sealed record DiskHealthInfo(string Name, string Status, int? TempC, int? WearPercent, long? PowerOnHours, long? Errors, string[] Letters)
{
    public HealthLevel Level =>
        !Status.Equals("Healthy", StringComparison.OrdinalIgnoreCase) && Status.Length > 0 ? HealthLevel.Bad
        : Errors is > 0 || WearPercent is >= 90 ? HealthLevel.Bad
        : WearPercent is >= 70 || TempC is >= 70 ? HealthLevel.Warning
        : Status.Length == 0 ? HealthLevel.Unknown
        : HealthLevel.Good;

    /// <summary>Uma linha curta para o cartão do disco.</summary>
    public string Summary => Level switch
    {
        HealthLevel.Bad => Loc.T("⚠ Saúde: com problemas. Faz já cópia dos ficheiros importantes."),
        HealthLevel.Warning => Loc.T("Saúde: atenção") + Details(),
        HealthLevel.Good => Loc.T("✓ Saúde: boa") + Details(),
        _ => "",
    };

    string Details()
    {
        var parts = new List<string>();
        if (TempC is int t) parts.Add($"{t} °C");
        if (WearPercent is int w) parts.Add(Loc.T($"desgaste {w}%"));
        return parts.Count == 0 ? "" : " · " + string.Join(" · ", parts);
    }

    public string Tooltip =>
        $"{Name}\n{Loc.T("Estado")}: {Status}" +
        (TempC is int t ? $"\n{Loc.T("Temperatura")}: {t} °C" : "") +
        (WearPercent is int w ? $"\n{Loc.T("Desgaste")}: {w}%" : "") +
        (PowerOnHours is long h ? $"\n{Loc.T("Horas ligado")}: {h:N0}" : "") +
        (Errors is long e ? $"\n{Loc.T("Erros de leitura/escrita")}: {e:N0}" : "");
}

/// <summary>Estado de saúde dos discos (o Windows lê o SMART). Só lê.</summary>
public static class DiskHealth
{
    public static async Task<List<DiskHealthInfo>> ReadAsync()
    {
        const string script = """
            Get-PhysicalDisk | ForEach-Object {
              $r = $_ | Get-StorageReliabilityCounter -ErrorAction SilentlyContinue
              $letters = @(Get-Partition -DiskNumber $_.DeviceId -ErrorAction SilentlyContinue | Where-Object DriveLetter | ForEach-Object { [string]$_.DriveLetter })
              [pscustomobject]@{ Name = $_.FriendlyName; Status = [string]$_.HealthStatus; Temp = $r.Temperature; Wear = $r.Wear; Hours = $r.PowerOnHours
                                 Errors = $(if ($r) { [long]$r.ReadErrorsUncorrected + [long]$r.WriteErrorsUncorrected } else { $null }); Letters = $letters }
            } | ConvertTo-Json -Compress -Depth 3
            """;
        try { return Parse((await Shell.PowerShellAsync(script, 30_000)).StdOut); }
        catch { return new(); }
    }

    /// <summary>Aceita um objeto ou uma lista (o PowerShell devolve um objeto só quando há um disco).</summary>
    public static List<DiskHealthInfo> Parse(string json)
    {
        var list = new List<DiskHealthInfo>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        using var doc = JsonDocument.Parse(json);
        var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
        foreach (var e in items)
        {
            var letters = e.TryGetProperty("Letters", out var l)
                ? (l.ValueKind == JsonValueKind.Array ? l.EnumerateArray().Select(x => x.GetString() ?? "") : new[] { l.GetString() ?? "" }).Where(x => x.Length > 0).ToArray()
                : [];
            list.Add(new DiskHealthInfo(Str(e, "Name"), Str(e, "Status"), Int(e, "Temp"), Int(e, "Wear"), Long(e, "Hours"), Long(e, "Errors"), letters));
        }
        return list;
    }

    static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    static long? Long(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : null;
    static int? Int(JsonElement e, string name) => Long(e, name) is long l ? (int)l : null;
}

/// <summary>Velocidade de leitura e escrita seguidas, sem a cache do Windows (senão o resultado seria da RAM e não do disco).</summary>
public static class DiskSpeed
{
    const int Block = 1 << 20;
    const FileOptions NoBuffering = (FileOptions)0x20000000;

    public sealed record Result(double WriteMBps, double ReadMBps)
    {
        public string Text => Loc.T($"Escrita {WriteMBps:N0} MB/s · Leitura {ReadMBps:N0} MB/s");
    }

    public static Task<Result> RunAsync(string driveRoot, int megabytes = 256, CancellationToken ct = default) =>
        Task.Run(() => Run(driveRoot, megabytes, ct), ct);

    public static unsafe Result Run(string folder, int megabytes, CancellationToken ct = default)
    {
        Simulation.Guard(Loc.T($"testar a velocidade escrevendo um ficheiro temporário em {folder}"));
        var created = !Directory.Exists(folder);
        Directory.CreateDirectory(folder);
        if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace < (megabytes + 64L) << 20)
            throw new IOException(Loc.T("Não há espaço livre para o teste."));
        var path = Path.Combine(folder, "rigwise-speedtest-" + Guid.NewGuid().ToString("N")[..8] + ".tmp");
        var mem = NativeMemory.AlignedAlloc((nuint)Block, 4096); // com NoBuffering a memória tem de estar alinhada ao setor
        try
        {
            var buf = new Span<byte>(mem, Block);
            new Random(1).NextBytes(buf); // dados não comprimíveis: alguns SSD comprimem e mentiriam
            var watch = System.Diagnostics.Stopwatch.StartNew();
            using (var h = File.OpenHandle(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, FileOptions.WriteThrough | NoBuffering))
                for (var i = 0; i < megabytes; i++) { ct.ThrowIfCancellationRequested(); RandomAccess.Write(h, buf, (long)i * Block); }
            var write = megabytes / watch.Elapsed.TotalSeconds;

            watch.Restart();
            using (var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.None, NoBuffering))
                for (var i = 0; i < megabytes; i++) { ct.ThrowIfCancellationRequested(); RandomAccess.Read(h, buf, (long)i * Block); }
            return new Result(write, megabytes / watch.Elapsed.TotalSeconds);
        }
        finally
        {
            NativeMemory.AlignedFree(mem);
            try { File.Delete(path); } catch { }
            if (created) try { Directory.Delete(folder); } catch { }
        }
    }
}
