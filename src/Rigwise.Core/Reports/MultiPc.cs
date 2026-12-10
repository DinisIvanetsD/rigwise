using System.Text.RegularExpressions;
using Rigwise.Core.Util;

namespace Rigwise.Core.Reports;

/// <summary>Um PC na lista, com o que merece atenção (texto já traduzido).</summary>
public sealed record PcEntry(PcInventory Inv, IReadOnlyList<string> Flags);

public enum ImportOutcome { Added, Updated, Older, Invalid, TooBig }

/// <summary>
/// Multi-PC: junta os inventários JSON (<see cref="Inventory"/>) de vários PCs para os comparar.
/// SÓ importa ficheiros que a pessoa escolhe; não liga a outros PCs nem os controla.
/// Guarda uma cópia validada em <c>%LOCALAPPDATA%\Rigwise\pcs\&lt;id&gt;.json</c>.
/// </summary>
public static class MultiPc
{
    public static string Folder => Environment.GetEnvironmentVariable("RIGWISE_PCS_DIR") ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rigwise", "pcs");

    static readonly Regex IdRx = new("^[A-Za-z0-9]{4,64}$");

    /// <summary>Importa um ficheiro escolhido pela pessoa. Um PC já conhecido só é substituído por um inventário mais recente.</summary>
    public static (ImportOutcome Outcome, PcInventory? Inv) Import(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return (ImportOutcome.Invalid, null);
        if (info.Length > Inventory.MaxImportBytes) return (ImportOutcome.TooBig, null);
        var inv = Inventory.Parse(File.ReadAllText(path));
        return inv is null ? (ImportOutcome.Invalid, null) : Add(inv);
    }

    /// <summary>Junta um inventário já validado (ex.: o deste PC).</summary>
    public static (ImportOutcome Outcome, PcInventory? Inv) Add(PcInventory inv)
    {
        if (!IdRx.IsMatch(inv.Id)) return (ImportOutcome.Invalid, null);
        Directory.CreateDirectory(Folder);
        var target = Path.Combine(Folder, inv.Id + ".json");
        var existing = File.Exists(target) ? Inventory.Parse(File.ReadAllText(target)) : null;
        if (existing != null && existing.Generated >= inv.Generated) return (ImportOutcome.Older, existing);
        JsonFile.Write(target, inv);
        return (existing is null ? ImportOutcome.Added : ImportOutcome.Updated, inv);
    }

    public static List<PcInventory> LoadAll()
    {
        var list = new List<PcInventory>();
        if (!Directory.Exists(Folder)) return list;
        foreach (var f in Directory.GetFiles(Folder, "*.json"))
        {
            try { if (Inventory.Parse(File.ReadAllText(f)) is { } inv) list.Add(inv); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return list.OrderBy(i => i.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Tira um PC da lista (só apaga a cópia guardada aqui). O ID é validado: nada de caminhos.</summary>
    public static bool Remove(string id)
    {
        if (!IdRx.IsMatch(id)) return false;
        var f = Path.Combine(Folder, id + ".json");
        if (!File.Exists(f)) return false;
        File.Delete(f);
        return true;
    }

    /// <summary>O que merece atenção em cada PC (puro).</summary>
    public static List<PcEntry> Compare(IEnumerable<PcInventory> pcs, DateTime now) => pcs.Select(p =>
    {
        var flags = new List<string>();
        if (p.SecurityScore is int s && s < 70) flags.Add(Loc.T($"Segurança {s}/100"));
        if (p.Health is int h && h < 60) flags.Add(Loc.T($"Saúde {h}/100"));
        if (p.DiskTotalGb is double t && t > 0 && p.DiskFreeGb is double f && f / t < 0.10) flags.Add(Loc.T($"Disco quase cheio ({f:N0} GB livres)"));
        if (p.RamGb is double r && r < 8) flags.Add(Loc.T($"Pouca RAM ({r:N0} GB)"));
        if (now - p.Generated > TimeSpan.FromDays(30)) flags.Add(Loc.T($"Inventário com {(now - p.Generated).TotalDays:N0} dias"));
        return new PcEntry(p, flags);
    }).OrderByDescending(e => e.Flags.Count).ThenBy(e => e.Inv.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
}
