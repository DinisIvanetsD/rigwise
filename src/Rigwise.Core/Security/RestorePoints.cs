using System.Globalization;
using System.Text.Json;
using Rigwise.Core.Util;

namespace Rigwise.Core.Security;

public sealed record RestorePoint(int Sequence, string Description, DateTime When);

/// <summary>
/// Gestão dos pontos de restauro do Windows: listar, criar e abrir o Restauro do Sistema (rstrui.exe).
/// Restaurar é sempre o utilizador que o faz no assistente do Windows — a app nunca reverte sozinha.
/// </summary>
public static class RestorePoints
{
    /// <summary>Lista os pontos (mais recente primeiro). Lista vazia = nenhum, ou o Restauro está desligado.</summary>
    public static async Task<List<RestorePoint>> ListAsync(CancellationToken ct = default)
    {
        try
        {
            var r = await Shell.PowerShellAsync(
                "Get-ComputerRestorePoint | Select-Object SequenceNumber,Description,CreationTime | ConvertTo-Json -Compress", 60_000, ct);
            return r.Ok ? Parse(r.StdOut) : new();
        }
        catch (OperationCanceledException) { throw; }
        catch { return new(); }
    }

    /// <summary>Converte a saída de Get-ComputerRestorePoint (puro: testável sem o PC).</summary>
    public static List<RestorePoint> Parse(string json)
    {
        var list = new List<RestorePoint>();
        if (string.IsNullOrWhiteSpace(json)) return list;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var items = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray()
                : new[] { doc.RootElement }.AsEnumerable();
            foreach (var e in items)
            {
                var seq = e.TryGetProperty("SequenceNumber", out var s) && s.TryGetInt32(out var n) ? n : 0;
                var desc = e.TryGetProperty("Description", out var d) ? d.ToString() : "";
                var when = e.TryGetProperty("CreationTime", out var c) ? ParseCimOrDotNet(c) : DateTime.MinValue;
                list.Add(new RestorePoint(seq, desc, when));
            }
        }
        catch (JsonException) { }
        return list.OrderByDescending(p => p.When).ToList();
    }

    /// <summary>Cria um ponto. Precisa de admin; o Windows só deixa um por hora (a mensagem explica).</summary>
    public static async Task<string> CreateAsync(string description, CancellationToken ct = default)
    {
        Simulation.Guard(Loc.T("criar um ponto de restauro"));
        Admin.Require();
        var r = await Shell.PowerShellAsync(
            $"Checkpoint-Computer -Description {Shell.Quote(description)} -RestorePointType MODIFY_SETTINGS -ErrorAction Stop", 300_000, ct);
        return r.Ok
            ? Loc.T("Ponto de restauro criado.")
            : Loc.T("Não foi possível criar o ponto (o Restauro do Sistema pode estar desligado, ou já foi criado um na última hora).");
    }

    /// <summary>Abre o assistente do Windows para o utilizador escolher um ponto e restaurar.</summary>
    public static void OpenRestoreUi() => Shell.Open("rstrui.exe");

    // CreationTime vem como CIM_DATETIME ("20261209143000.000000-000") no PowerShell 5, ou ISO no 7.
    static DateTime ParseCimOrDotNet(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.String)
        {
            var s = e.GetString() ?? "";
            if (s.Length >= 14 && DateTime.TryParseExact(s[..14], "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var cim))
                return cim;
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var iso)) return iso;
            // PowerShell 7: "/Date(1765291800000)/"
            var m = System.Text.RegularExpressions.Regex.Match(s, @"/Date\((\d+)");
            if (m.Success && long.TryParse(m.Groups[1].Value, out var ms))
                return DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
        }
        return DateTime.MinValue;
    }
}
