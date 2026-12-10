using System.Globalization;
using System.Text.Json;
using Rigwise.Core.History;
using Rigwise.Core.Settings;
using Rigwise.Core.Util;

namespace Rigwise.Core.Storage;

public enum BackupFrequency { Daily, Weekly }

/// <param name="Exists">false = não há agendamento. null em todos os outros = não deu para ler.</param>
public sealed record BackupScheduleInfo(bool Exists, bool? Enabled, DateTime? NextRun, DateTime? LastRun, int? LastResult);

/// <summary>
/// Agenda a cópia de segurança (<see cref="Backup"/>) nas Tarefas Agendadas do Windows, como o utilizador atual
/// (sem admin): a tarefa abre <c>Rigwise.exe --backup</c>, que copia e fecha sem janelas.
/// Criar fica no Histórico com Desfazer (apaga a tarefa).
/// </summary>
public static class BackupSchedule
{
    /// <summary>Nome fixo da tarefa: o Desfazer só aceita este (os dados do Histórico podem ter sido mexidos).</summary>
    public const string TaskName = @"\Rigwise\Backup";
    public const string Argument = "--backup";

    /// <summary>Argumentos do schtasks (puro). Recusa caminhos estranhos: vai para uma tarefa que corre sozinha.</summary>
    public static string BuildCreateArgs(string exePath, BackupFrequency freq, DayOfWeek day, TimeOnly at)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !Path.IsPathFullyQualified(exePath) || exePath.IndexOfAny(new[] { '"', '\r', '\n' }) >= 0 ||
            !exePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(Loc.T("Caminho da app inválido para agendar."));
        var when = at.ToString("HH:mm", CultureInfo.InvariantCulture);
        var sched = freq == BackupFrequency.Daily ? "/sc DAILY" : $"/sc WEEKLY /d {day.ToString()[..3].ToUpperInvariant()}";
        // /tr leva o comando entre aspas; as aspas do caminho escapam-se com \"
        return $"/create /tn \"{TaskName}\" /tr \"\\\"{exePath}\\\" {Argument}\" {sched} /st {when} /f";
    }

    public static async Task<string> CreateAsync(BackupFrequency freq, DayOfWeek day, TimeOnly at, CancellationToken ct = default)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException(Loc.T("Caminho da app inválido para agendar."));
        var args = BuildCreateArgs(exe, freq, day, at);
        Simulation.Guard(Loc.T("agendar a cópia de segurança"));
        var r = await Shell.RunAsync("schtasks.exe", args, 30_000, ct: ct);
        if (!r.Ok) throw new InvalidOperationException(Loc.T("O Windows recusou criar a tarefa: ") + Shell.CleanError(r));
        var text = Describe(freq, day, at);
        ChangeLog.Record(ChangeKind.Backup, Loc.T($"Cópia de segurança agendada: {text}"), TaskName, UndoKind.ScheduledTask,
            new() { ["task"] = TaskName });
        return Loc.T($"✓ Agendada: {text}. O PC tem de estar ligado a essa hora (se não estiver, corre na próxima vez).");
    }

    public static async Task<string> RemoveAsync(CancellationToken ct = default)
    {
        await DeleteAsync(ct);
        ChangeLog.Record(ChangeKind.Backup, Loc.T("Agendamento da cópia de segurança apagado"));
        return Loc.T("✓ Agendamento apagado.");
    }

    /// <summary>Desfazer do Histórico: só apaga a tarefa com o nome fixo da app.</summary>
    public static async Task<string> UndoAsync(IReadOnlyDictionary<string, string> data)
    {
        if (data.GetValueOrDefault("task") != TaskName) throw new InvalidOperationException(Loc.T("Dados do histórico inválidos."));
        await DeleteAsync(default);
        return Loc.T("✓ Agendamento apagado.");
    }

    static async Task DeleteAsync(CancellationToken ct)
    {
        Simulation.Guard(Loc.T("apagar o agendamento da cópia de segurança"));
        var r = await Shell.RunAsync("schtasks.exe", $"/delete /tn \"{TaskName}\" /f", 30_000, ct: ct);
        // já apagada à mão nas Tarefas Agendadas: é o que se queria
        if (!r.Ok && await ReadAsync(ct) is not { Exists: false })
            throw new InvalidOperationException(Loc.T("O Windows recusou apagar a tarefa: ") + Shell.CleanError(r));
    }

    /// <summary>
    /// O resultado da última vez que a tarefa correu (puro). Códigos do <c>--backup</c>: 0 copiou, 1 erro, 2 sem destino.
    /// 0x41303 = ainda não correu.
    /// </summary>
    public static string LastRunText(BackupScheduleInfo info) => info.LastRun is not DateTime l || info.LastResult is null or 0x41303 ? ""
        : info.LastResult switch
        {
            0 => Loc.T($" · última: {l:g} ✓"),
            1 => Loc.T($" · a última ({l:g}) falhou: vê o error.log"),
            2 => Loc.T($" · a última ({l:g}) não copiou: escolhe a pasta de destino"),
            _ => Loc.T($" · a última ({l:g}) terminou com o código {info.LastResult}"),
        };

    public static string Describe(BackupFrequency f, DayOfWeek d, TimeOnly at)
    {
        var time = at.ToString("HH:mm", CultureInfo.InvariantCulture);
        return f == BackupFrequency.Daily
            ? Loc.T($"todos os dias às {time}")
            : Loc.T($"todas as semanas ({CultureInfo.CurrentCulture.DateTimeFormat.GetDayName(d)}) às {time}");
    }

    public static async Task<BackupScheduleInfo?> ReadAsync(CancellationToken ct = default)
    {
        var script = $$"""
            $t = Get-ScheduledTask -TaskPath '\Rigwise\' -TaskName 'Backup' -ErrorAction SilentlyContinue
            if (-not $t) { '{"exists":false}'; return }
            $i = $t | Get-ScheduledTaskInfo
            function D($d){ if ($d -and $d.Year -gt 2000) { $d.ToUniversalTime().ToString('o') } else { $null } }
            [ordered]@{ exists = $true; enabled = ($t.State -ne 'Disabled'); next = (D $i.NextRunTime); last = (D $i.LastRunTime); result = $i.LastTaskResult } | ConvertTo-Json -Compress
            """;
        try
        {
            var r = await Shell.PowerShellAsync(script, 30_000, ct);
            return r.Ok ? Parse(r.StdOut) : null;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    /// <summary>Puro. null = não deu para ler (lixo).</summary>
    public static BackupScheduleInfo? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var o = doc.RootElement;
            if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty("exists", out var ex) || ex.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
            if (!ex.GetBoolean()) return new BackupScheduleInfo(false, null, null, null, null);
            bool? en = o.TryGetProperty("enabled", out var e) && e.ValueKind is JsonValueKind.True or JsonValueKind.False ? e.GetBoolean() : null;
            int? res = o.TryGetProperty("result", out var rr) && rr.TryGetInt32(out var n) ? n : null;
            return new BackupScheduleInfo(true, en, Date(o, "next"), Date(o, "last"), res);
        }
        catch (JsonException) { return null; }
    }

    static DateTime? Date(JsonElement o, string p) =>
        o.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String &&
        DateTime.TryParse(v.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d.ToLocalTime() : null;

    /// <summary>
    /// O que a tarefa agendada corre (<c>--backup</c>): copia as pastas das definições para o destino e grava a hora.
    /// Sem destino não faz nada. Devolve null quando não havia nada a fazer.
    /// </summary>
    public static BackupResult? RunScheduled(AppSettings s, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(s.BackupDestination) || !Directory.Exists(s.BackupDestination)) return null;
        var folders = s.BackupFolders.Count > 0 ? s.BackupFolders : Backup.DefaultFolders();
        var r = Backup.Run(folders, s.BackupDestination, null, ct);
        s.LastBackup = DateTime.Now;
        s.Save();
        return r;
    }

    /// <summary>A última cópia está atrasada (para o aviso das notificações): mais de 1 dia além do período.</summary>
    public static bool IsOverdue(DateTime? lastBackup, BackupFrequency? scheduled, DateTime now) =>
        scheduled is { } f && (lastBackup is not DateTime l || now - l > (f == BackupFrequency.Daily ? TimeSpan.FromDays(2) : TimeSpan.FromDays(8)));
}
