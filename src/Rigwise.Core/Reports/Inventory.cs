using System.Management;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Rigwise.Core.Hardware;
using Rigwise.Core.Security;
using Rigwise.Core.Storage;
using Rigwise.Core.Util;

namespace Rigwise.Core.Reports;

public sealed record InventoryRow(string Label, string Value);
public sealed record InventorySection(string Title, List<InventoryRow> Rows);

/// <summary>
/// Inventário completo do PC, para guardar ou comparar no Multi-PC. Formato estável (<see cref="CurrentSchema"/>);
/// os campos de topo são os que o Multi-PC compara. Nunca leva números de série, MAC, IP, nome de utilizador
/// nem o nome do PC (a menos que a pessoa o escreva como <see cref="Label"/>).
/// </summary>
public sealed class PcInventory
{
    public int Schema { get; set; } = Inventory.CurrentSchema;
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public DateTime Generated { get; set; }
    public string AppVersion { get; set; } = "";
    public string? Os { get; set; }
    public string? Cpu { get; set; }
    public string? Gpu { get; set; }
    public double? RamGb { get; set; }
    public double? DiskTotalGb { get; set; }
    public double? DiskFreeGb { get; set; }
    public int? SecurityScore { get; set; }
    public int? Health { get; set; }
    public int Apps { get; set; }
    public List<InventorySection> Sections { get; set; } = new();
}

public static class Inventory
{
    public const int CurrentSchema = 1;
    /// <summary>Um inventário verdadeiro tem poucos KB; mais do que isto não é um ficheiro da app.</summary>
    public const long MaxImportBytes = 5 * 1024 * 1024;

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Identificador estável e anónimo deste PC (hash do MachineGuid): distingue PCs no Multi-PC sem revelar nada.</summary>
    public static string MachineId()
    {
        var guid = Reg.Get(@"HKLM\SOFTWARE\Microsoft\Cryptography", "MachineGuid") as string ?? Environment.MachineName;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("rigwise:" + guid)))[..12];
    }

    public static async Task<PcInventory> CollectAsync(string? label, string appVersion, int? health, CancellationToken ct = default)
    {
        var inv = new PcInventory { Id = MachineId(), Generated = DateTime.Now, AppVersion = appVersion, Health = health };
        inv.Label = string.IsNullOrWhiteSpace(label) ? "PC-" + inv.Id[..4] : label.Trim();
        var to = TimeSpan.FromSeconds(20);

        // ----- sistema -----
        var sys = new List<InventoryRow>();
        var build = Environment.OSVersion.Version.Build;
        var ver = Reg.Get(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion") as string;
        var edition = Reg.Get(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID") as string;
        inv.Os = $"{(build >= 22000 ? "Windows 11" : "Windows 10")} {edition} {ver} (build {build})".Replace("  ", " ");
        sys.Add(new("Windows", inv.Os));
        sys.Add(new(Loc.T("Ligado há"), Loc.T($"{SystemInfo.Uptime.TotalDays:N1} dias")));
        Wmi.Query("SELECT Manufacturer, Model FROM Win32_ComputerSystem", to, ct, o => sys.Add(new(Loc.T("Modelo"), $"{o["Manufacturer"]} {o["Model"]}".Trim())));
        Wmi.Query("SELECT Manufacturer, Product FROM Win32_BaseBoard", to, ct, o => sys.Add(new(Loc.T("Placa-mãe"), $"{o["Manufacturer"]} {o["Product"]}".Trim())));
        Wmi.Query("SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS", to, ct, o =>
        {
            var date = o["ReleaseDate"] is string d ? Try(() => ManagementDateTimeConverter.ToDateTime(d).ToString("yyyy-MM-dd")) : null;
            sys.Add(new("BIOS", $"{o["SMBIOSBIOSVersion"]} {(date is null ? "" : $"({date})")}".Trim()));
        });
        inv.Sections.Add(new(Loc.T("Sistema"), sys));

        // ----- peças -----
        var hw = new List<InventoryRow>();
        Wmi.Query("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor", to, ct, o =>
        {
            inv.Cpu ??= (o["Name"] as string)?.Trim();
            hw.Add(new("CPU", $"{(o["Name"] as string)?.Trim()} · {o["NumberOfCores"]}C/{o["NumberOfLogicalProcessors"]}T"));
        });
        var mem = SystemInfo.GetMemory();
        inv.RamGb = mem.TotalBytes == 0 ? null : Math.Round(mem.TotalGb, 1);
        hw.Add(new("RAM", inv.RamGb is double r ? $"{r:N1} GB" : "—"));
        Wmi.Query("SELECT Manufacturer, Capacity, Speed, PartNumber FROM Win32_PhysicalMemory", to, ct, o =>
        {
            var gb = o["Capacity"] is ulong c ? c / 1073741824.0 : 0;
            hw.Add(new(Loc.T("Módulo de RAM"), $"{o["Manufacturer"]} {(o["PartNumber"] as string)?.Trim()} · {gb:N0} GB · {o["Speed"]} MT/s".Trim()));
        });
        Wmi.Query("SELECT Name, DriverVersion FROM Win32_VideoController", to, ct, o =>
        {
            var n = (o["Name"] as string)?.Trim();
            if (n is null || n.Contains("Virtual", StringComparison.OrdinalIgnoreCase) || n.Contains("Parsec", StringComparison.OrdinalIgnoreCase)) return;
            inv.Gpu ??= n;
            hw.Add(new("GPU", $"{n} · driver {o["DriverVersion"]}"));
        });
        Wmi.Query("SELECT Model, Size, MediaType, InterfaceType FROM Win32_DiskDrive", to, ct, o =>
        {
            var gb = o["Size"] is ulong size ? size / 1_000_000_000.0 : 0;
            hw.Add(new(Loc.T("Disco"), $"{(o["Model"] as string)?.Trim()} · {gb:N0} GB · {o["InterfaceType"]}"));
        });
        inv.Sections.Add(new(Loc.T("Peças"), hw));

        // ----- discos (volumes) -----
        var vols = new List<InventoryRow>();
        double total = 0, free = 0;
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType != DriveType.Fixed) continue;
                total += d.TotalSize / 1e9; free += d.AvailableFreeSpace / 1e9;
                vols.Add(new(d.Name.TrimEnd('\\'), Loc.T($"{d.AvailableFreeSpace / 1e9:N0} GB livres de {d.TotalSize / 1e9:N0} GB · {d.DriveFormat}")));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        inv.DiskTotalGb = total > 0 ? Math.Round(total, 0) : null;
        inv.DiskFreeGb = total > 0 ? Math.Round(free, 0) : null;
        inv.Sections.Add(new(Loc.T("Discos"), vols));

        // ----- periféricos -----
        ct.ThrowIfCancellationRequested();
        try
        {
            var per = await Peripherals.ListAsync(ct);
            inv.Sections.Add(new(Loc.T("Periféricos"), per.Select(p => new InventoryRow(p.Kind.ToString(),
                p.Name + (p.Count > 1 ? $" ×{p.Count}" : "") + (p.Problem is null ? "" : " — " + p.Problem))).ToList()));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { inv.Sections.Add(new(Loc.T("Periféricos"), new() { new("—", Loc.T("Não deu para ler.")) })); }

        // ----- rede (só o tipo e a velocidade; sem MAC nem IP) -----
        var net = new List<InventoryRow>();
        foreach (var n in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            if (n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up &&
                n.NetworkInterfaceType is not (System.Net.NetworkInformation.NetworkInterfaceType.Loopback or System.Net.NetworkInformation.NetworkInterfaceType.Tunnel))
                net.Add(new(n.NetworkInterfaceType.ToString(), $"{n.Description} · {(n.Speed > 0 ? $"{n.Speed / 1_000_000:N0} Mbps" : "—")}"));
        inv.Sections.Add(new(Loc.T("Rede"), net));

        // ----- segurança -----
        ct.ThrowIfCancellationRequested();
        try
        {
            var sec = await SecurityCenter.ReadAsync(ct);
            inv.SecurityScore = sec.Score;
            inv.Sections.Add(new(Loc.T("Segurança"), sec.Items.Select(i => new InventoryRow(i.Name, $"{i.State} — {i.Detail}")).ToList()));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { }

        // ----- programas -----
        ct.ThrowIfCancellationRequested();
        try
        {
            var apps = await AppInventory.ScanAsync();
            inv.Apps = apps.Count;
            inv.Sections.Add(new(Loc.T("Programas"), apps.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(a => new InventoryRow(a.Name, string.Join(" · ", new[] { a.Version, a.Publisher, a.Source }.Where(x => !string.IsNullOrWhiteSpace(x))))).ToList()));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { }

        return Redact(inv);
    }

    static string? Try(Func<string> f) { try { return f(); } catch { return null; } }

    /// <summary>Passa todos os textos por <see cref="PcSummary.RedactSensitive"/> (puro, os testes dão o utilizador e o PC).</summary>
    public static PcInventory Redact(PcInventory inv, string? user = null, string? machine = null)
    {
        string R(string? s) => s is null ? "" : PcSummary.RedactSensitive(s, user, machine);
        string? Rn(string? s) => s is null ? null : PcSummary.RedactSensitive(s, user, machine);
        inv.Label = R(inv.Label);
        inv.Os = Rn(inv.Os); inv.Cpu = Rn(inv.Cpu); inv.Gpu = Rn(inv.Gpu);
        inv.Sections = inv.Sections.Select(s => new InventorySection(R(s.Title), s.Rows.Select(r => new InventoryRow(R(r.Label), R(r.Value))).ToList())).ToList();
        return inv;
    }

    public static string ToJson(PcInventory inv) => JsonSerializer.Serialize(inv, Json);

    /// <summary>
    /// Lê um inventário (para o Multi-PC). Ficheiro de fora: não confiável. Recusa esquemas desconhecidos,
    /// lixo e valores impossíveis; nunca executa nada do que lá vem (só mostra texto).
    /// </summary>
    public static PcInventory? Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxImportBytes) return null;
        try
        {
            var inv = JsonSerializer.Deserialize<PcInventory>(json);
            if (inv is null || inv.Schema != CurrentSchema || string.IsNullOrWhiteSpace(inv.Id) || inv.Id.Length > 64 || inv.Generated == default) return null;
            inv.Label = Clip(inv.Label, 60);
            inv.Os = ClipN(inv.Os); inv.Cpu = ClipN(inv.Cpu); inv.Gpu = ClipN(inv.Gpu);
            inv.RamGb = inv.RamGb is >= 0 and < 100_000 ? inv.RamGb : null;
            inv.DiskTotalGb = inv.DiskTotalGb is >= 0 and < 10_000_000 ? inv.DiskTotalGb : null;
            inv.DiskFreeGb = inv.DiskFreeGb is >= 0 && inv.DiskFreeGb <= (inv.DiskTotalGb ?? double.MaxValue) ? inv.DiskFreeGb : null;
            inv.SecurityScore = inv.SecurityScore is >= 0 and <= 100 ? inv.SecurityScore : null;
            inv.Health = inv.Health is >= 0 and <= 100 ? inv.Health : null;
            inv.Apps = Math.Max(0, inv.Apps);
            inv.Sections ??= new();
            inv.Sections = inv.Sections.Where(s => s?.Rows != null).Take(50)
                .Select(s => new InventorySection(Clip(s.Title, 80), s.Rows.Where(r => r != null).Take(2000).Select(r => new InventoryRow(Clip(r.Label, 120), Clip(r.Value, 400))).ToList())).ToList();
            return inv;
        }
        catch (JsonException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    static string Clip(string? s, int max) => s is null ? "" : s.Length <= max ? s : s[..max] + "…";
    static string? ClipN(string? s) => s is null ? null : Clip(s, 200);

    /// <summary>HTML para ver no browser ou imprimir em PDF (Ctrl+P › Guardar como PDF). Tudo escapado.</summary>
    public static string ToHtml(PcInventory inv)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "—");
        var sb = new StringBuilder();
        sb.Append($$"""
            <!doctype html>
            <html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{{E(Loc.T("Inventário do PC"))}} — {{E(inv.Label)}}</title>
            <style>
              :root { --bg:#0e1116; --card:#161a22; --text:#e8eaed; --muted:#9aa3af; --line:#262b35; --accent:#2878FF; }
              body { margin:0; background:var(--bg); color:var(--text); font:15px/1.5 Inter, "Segoe UI", system-ui, sans-serif; }
              main { max-width:900px; margin:0 auto; padding:32px 16px 64px; }
              h1 { margin:0 0 4px; font-size:26px; } h2 { font-size:17px; margin:28px 0 8px; color:var(--accent); }
              .muted { color:var(--muted); } .card { background:var(--card); border:1px solid var(--line); border-radius:12px; padding:12px 16px; }
              table { width:100%; border-collapse:collapse; } td { padding:5px 8px; border-top:1px solid var(--line); vertical-align:top; }
              td:first-child { color:var(--muted); width:34%; }
              .kpi { display:flex; gap:12px; flex-wrap:wrap; margin-top:16px; } .kpi div { background:var(--card); border:1px solid var(--line); border-radius:12px; padding:10px 14px; }
              @media print { :root { --bg:#fff; --card:#fff; --text:#111; --muted:#555; --line:#ddd; } .card, tr { break-inside:avoid; } }
            </style></head><body><main>
            <h1>{{E(Loc.T("Inventário do PC"))}} — {{E(inv.Label)}}</h1>
            <div class="muted">Rigwise {{E(inv.AppVersion)}} · {{inv.Generated:yyyy-MM-dd HH:mm}} · ID {{E(inv.Id)}}</div>
            <div class="kpi"><div>CPU<br><b>{{E(inv.Cpu)}}</b></div><div>GPU<br><b>{{E(inv.Gpu)}}</b></div><div>RAM<br><b>{{(inv.RamGb is double ram ? $"{ram:N0} GB" : "—")}}</b></div>
            <div>{{E(Loc.T("Segurança"))}}<br><b>{{(inv.SecurityScore?.ToString() ?? "—")}}/100</b></div></div>
            """);
        foreach (var s in inv.Sections)
        {
            sb.Append($"<h2>{E(s.Title)}</h2><div class=\"card\"><table>");
            foreach (var r in s.Rows) sb.Append($"<tr><td>{E(r.Label)}</td><td>{E(r.Value)}</td></tr>");
            if (s.Rows.Count == 0) sb.Append("<tr><td>—</td><td></td></tr>");
            sb.Append("</table></div>");
        }
        sb.Append($"<p class=\"muted\">{E(Loc.T("Sem nome de utilizador, nome do PC, números de série, MAC nem IP. Para PDF: Ctrl+P › Guardar como PDF."))}</p></main></body></html>");
        return sb.ToString();
    }

    /// <summary>Grava HTML + JSON em Documentos\Rigwise e devolve os dois caminhos.</summary>
    public static (string Html, string Json) Save(PcInventory inv)
    {
        Directory.CreateDirectory(ReportBuilder.Folder);
        var safe = string.Concat(inv.Label.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var baseName = Path.Combine(ReportBuilder.Folder, Loc.T($"Inventário {safe} {inv.Generated:yyyy-MM-dd HH-mm}"));
        File.WriteAllText(baseName + ".html", ToHtml(inv), new UTF8Encoding(true));
        File.WriteAllText(baseName + ".json", ToJson(inv), new UTF8Encoding(false));
        return (baseName + ".html", baseName + ".json");
    }
}
