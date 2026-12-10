using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Rigwise.Core.History;
using Rigwise.Core.Util;

namespace Rigwise.Core.Diagnostics;

public enum UpdateResult { Succeeded, SucceededWithErrors, Failed, Aborted, InProgress, Unknown }

public sealed record UpdateEntry(DateTime When, string Title, string? Kb, UpdateResult Result);

/// <param name="RebootPending">null = não deu para ler.</param>
/// <param name="AutoUpdateDisabled">null = sem política (o normal) ou não deu para ler.</param>
public sealed record UpdateStatus(bool? RebootPending, DateTime? LastSearch, DateTime? LastInstall, DateTime? PausedUntil,
    bool? AutoUpdateDisabled, IReadOnlyList<UpdateEntry> History, IReadOnlyList<Finding> Advice, bool HistoryRead);

/// <summary>
/// Centro do Windows Update, SÓ LEITURA: histórico (com falhas), última procura/instalação, pausa e reinício pendente.
/// Nunca instala, nunca força reinícios e nunca desliga as atualizações: para agir abre as Definições do Windows.
/// </summary>
public static class WindowsUpdateCenter
{
    public const string SettingsUri = "ms-settings:windowsupdate";
    public const string HistoryUri = "ms-settings:windowsupdate-history";

    public static async Task<UpdateStatus> ReadAsync(CancellationToken ct = default)
    {
        string? json = null;
        const string script = """
            function Safe($b){ try { & $b } catch { $null } }
            function D($d){ if ($d -and $d.Year -gt 2000) { $d.ToUniversalTime().ToString('o') } else { $null } }
            $au = Safe { (New-Object -ComObject Microsoft.Update.AutoUpdate).Results }
            $hist = Safe {
              $s = (New-Object -ComObject Microsoft.Update.Session).CreateUpdateSearcher()
              $n = $s.GetTotalHistoryCount()
              if ($n -gt 0) { @($s.QueryHistory(0, [Math]::Min(60, $n)) | Where-Object { $_.Operation -eq 1 } |
                ForEach-Object { [ordered]@{ title = $_.Title; date = (D $_.Date); result = [int]$_.ResultCode } }) } else { @() }
            }
            $pause = Safe { (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\WindowsUpdate\UX\Settings' -ErrorAction Stop).PauseUpdatesExpiryTime }
            $noAu = Safe { $v = Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU' -ErrorAction SilentlyContinue; [bool]($v -and $v.NoAutoUpdate -eq 1) }
            [ordered]@{
              lastSearch = if ($au) { D $au.LastSearchSuccessDate } else { $null }
              lastInstall = if ($au) { D $au.LastInstallationSuccessDate } else { $null }
              pausedUntil = $pause
              noAutoUpdate = $noAu
              history = $hist
            } | ConvertTo-Json -Depth 4 -Compress
            """;
        try
        {
            var r = await Shell.PowerShellAsync(script, 90_000, ct);
            if (r.Ok) json = r.StdOut;
        }
        catch (OperationCanceledException) { throw; }
        catch { /* fica sem dados: "não deu para ler" */ }
        bool? reboot;
        try { reboot = SystemCheck.RebootPending(); } catch { reboot = null; }
        return Parse(json, reboot, DateTime.Now);
    }

    static readonly Regex KbRx = new(@"\bKB(\d{6,8})\b", RegexOptions.IgnoreCase);

    /// <summary>Puro: os testes passam o JSON do PowerShell (ou lixo) sem precisar do PC.</summary>
    public static UpdateStatus Parse(string? json, bool? rebootPending, DateTime now)
    {
        DateTime? lastSearch = null, lastInstall = null, paused = null;
        bool? noAu = null;
        var history = new List<UpdateEntry>();
        var read = false;
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    lastSearch = Date(root, "lastSearch");
                    lastInstall = Date(root, "lastInstall");
                    paused = Date(root, "pausedUntil");
                    if (root.TryGetProperty("noAutoUpdate", out var na) && na.ValueKind is JsonValueKind.True or JsonValueKind.False) noAu = na.GetBoolean();
                    if (root.TryGetProperty("history", out var h))
                    {
                        // o PowerShell devolve um objeto sozinho em vez de uma lista de um
                        var items = h.ValueKind == JsonValueKind.Array ? h.EnumerateArray().ToList()
                                  : h.ValueKind == JsonValueKind.Object ? new List<JsonElement> { h } : new();
                        read = h.ValueKind is JsonValueKind.Array or JsonValueKind.Object;
                        foreach (var it in items)
                        {
                            var title = it.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()!.Trim() : "";
                            if (title.Length == 0 || Date(it, "date") is not DateTime when) continue;
                            var code = it.TryGetProperty("result", out var rc) && rc.TryGetInt32(out var c) ? c : -1;
                            var kb = KbRx.Match(title);
                            history.Add(new UpdateEntry(when, title, kb.Success ? "KB" + kb.Groups[1].Value : null, code switch
                            {
                                1 => UpdateResult.InProgress, 2 => UpdateResult.Succeeded, 3 => UpdateResult.SucceededWithErrors,
                                4 => UpdateResult.Failed, 5 => UpdateResult.Aborted, _ => UpdateResult.Unknown,
                            }));
                        }
                    }
                }
            }
            catch (JsonException) { /* lixo: fica tudo sem leitura */ }
        }
        history = history.DistinctBy(h => (h.When, h.Title)).ToList(); // o histórico do Windows repete a mesma instalação
        history.Sort((a, b) => b.When.CompareTo(a.When));
        return new UpdateStatus(rebootPending, lastSearch, lastInstall, paused, noAu, history,
            Advise(rebootPending, lastSearch, paused, noAu, history, now), read);
    }

    /// <summary>Conselhos (puro). Nunca manda instalar nem reiniciar à força: só diz o que se passa e onde ver.</summary>
    public static List<Finding> Advise(bool? reboot, DateTime? lastSearch, DateTime? paused, bool? noAu, IReadOnlyList<UpdateEntry> history, DateTime now)
    {
        const string cat = "Windows Update";
        var list = new List<Finding>();
        if (noAu == true)
            list.Add(new Finding { Category = cat, Severity = Severity.Critical, Title = Loc.T("As atualizações automáticas estão desligadas por uma política"),
                Description = Loc.T("O PC deixa de receber correções de segurança. Volta a ligá-las nas Definições ou fala com quem gere este PC.") });
        if (reboot == true)
            list.Add(new Finding { Category = cat, Severity = Severity.Warning, Title = Loc.T("Há atualizações à espera de reinício"),
                Description = Loc.T("Reinicia quando te der jeito (guarda o trabalho antes). A app nunca reinicia o PC sozinha.") });
        if (paused is DateTime p && p > now)
            list.Add(new Finding { Category = cat, Severity = Severity.Info, Title = Loc.T($"Atualizações em pausa até {p:dd/MM/yyyy}"),
                Description = Loc.T("Podes retomá-las nas Definições do Windows Update.") });
        var failed = history.Where(h => h.Result is UpdateResult.Failed && now - h.When <= TimeSpan.FromDays(30))
            .GroupBy(h => h.Kb ?? h.Title).Select(g => g.First())
            // uma falha seguida de uma instalação com sucesso da mesma atualização já se resolveu
            .Where(f => !history.Any(h => h.Result == UpdateResult.Succeeded && h.When > f.When && (h.Kb ?? h.Title) == (f.Kb ?? f.Title)))
            .ToList();
        if (failed.Count > 0)
            list.Add(new Finding { Category = cat, Severity = Severity.Warning, Title = Loc.T($"{failed.Count} atualização(ões) falharam nos últimos 30 dias"),
                Description = string.Join("\n", failed.Take(5).Select(f => $"• {f.When:dd/MM} — {f.Kb ?? f.Title}")) + "\n" +
                              Loc.T("O Windows costuma tentar outra vez. Se continuar a falhar, abre o Windows Update e carrega em Tentar novamente.") });
        if (lastSearch is DateTime ls && now - ls > TimeSpan.FromDays(14) && (paused is null || paused <= now))
            list.Add(new Finding { Category = cat, Severity = Severity.Warning, Title = Loc.T($"O Windows não procura atualizações há {(now - ls).TotalDays:N0} dias"),
                Description = Loc.T("Abre o Windows Update e carrega em Procurar atualizações.") });
        return list;
    }

    /// <summary>Ecrãs azuis que começaram pouco depois de uma atualização do Windows (reusa a linha do tempo).</summary>
    public static List<Suspect> CrashSuspects(int days = 30) =>
        Timeline.Suspects(Timeline.Build(days)).Where(s => s.Change.Kind == TimelineKind.Update).ToList();

    public static void OpenSettings() => Shell.Open(SettingsUri);
    public static void OpenHistory() => Shell.Open(HistoryUri);

    static DateTime? Date(JsonElement o, string prop) =>
        o.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String &&
        DateTime.TryParse(v.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
            ? d.ToLocalTime() : null;
}
