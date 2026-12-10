using Rigwise.Core.Settings;
using Rigwise.Core.Util;

namespace Rigwise.Core.Maintenance;

/// <summary>Assuntos das notificações: cada um pode ser silenciado nas definições.</summary>
public static class NotifyCategory
{
    public const string Crash = "crash", Maintenance = "maintenance", AppUpdate = "app-update", Network = "network",
        Security = "security", Backup = "backup", General = "general";

    public static readonly string[] All = { Crash, Security, Maintenance, Backup, Network, AppUpdate, General };

    public static string Name(string c) => c switch
    {
        Crash => Loc.T("Ecrãs azuis e crashes"),
        Security => Loc.T("Segurança"),
        Maintenance => Loc.T("Manutenção (drivers, disco, problemas)"),
        Backup => Loc.T("Cópia de segurança atrasada"),
        Network => Loc.T("Rede"),
        AppUpdate => Loc.T("Versões novas do Rigwise"),
        _ => Loc.T("Outras"),
    };
}

public enum NotifyDecision { Show, Muted, Duplicate, Gaming, QuietHours, Disabled }

/// <summary>Uma notificação, mostrada ou não (fica sempre no registo para se ver na app).</summary>
public sealed record NotificationEntry(DateTime When, string Category, string Title, string Text, string Tab, bool Important, NotifyDecision Decision);

/// <summary>
/// Centro de notificações inteligente: decide se uma notificação aparece (assunto silenciado, repetida há pouco,
/// durante um jogo, horas de silêncio) e guarda as últimas <see cref="MaxEntries"/> em <c>notifications.json</c>
/// para se verem na app. As importantes (ex.: ecrã azul) furam as horas de silêncio, mas não um assunto silenciado.
/// </summary>
public static class NotificationCenter
{
    public const int MaxEntries = 100;
    static readonly object Gate = new();

    public static string FilePath => Environment.GetEnvironmentVariable("RIGWISE_NOTIFY_FILE") ?? Path.Combine(AppSettings.DataFolder, "notifications.json");

    /// <summary>Decide (puro). <paramref name="key"/>: a mesma chave não volta a aparecer antes de <paramref name="cooldown"/>.</summary>
    public static NotifyDecision Decide(AppSettings s, string category, bool important, string? key, TimeSpan cooldown, bool gaming, DateTime now)
    {
        if (!s.Notifications) return NotifyDecision.Disabled;
        if (s.MutedNotifyCategories.Contains(category)) return NotifyDecision.Muted;
        if (key != null && s.NotifiedAt.TryGetValue(key, out var last) && now - last < cooldown) return NotifyDecision.Duplicate;
        if (gaming && s.QuietWhileGaming) return NotifyDecision.Gaming;
        if (!important && s.QuietHours && InQuietHours(now, s.QuietFrom, s.QuietTo)) return NotifyDecision.QuietHours;
        return NotifyDecision.Show;
    }

    /// <summary>Horas de silêncio, também quando passam da meia-noite (ex.: 23 → 8). Iguais = desligado.</summary>
    public static bool InQuietHours(DateTime now, int from, int to)
    {
        from = Math.Clamp(from, 0, 23); to = Math.Clamp(to, 0, 23);
        if (from == to) return false;
        var h = now.Hour;
        return from < to ? h >= from && h < to : h >= from || h < to;
    }

    /// <summary>Decide, guarda no registo e (se aparecer) marca a chave. Devolve a decisão; a app mostra o balão quando é Show.</summary>
    public static NotifyDecision Submit(AppSettings s, string category, string title, string text, string tab, bool important,
        string? key, TimeSpan cooldown, bool gaming, DateTime now)
    {
        var d = Decide(s, category, important, key, cooldown, gaming, now);
        if (d == NotifyDecision.Duplicate) return d; // repetida: nem vai para o registo
        if (key != null && d != NotifyDecision.Disabled && d != NotifyDecision.Muted)
        {
            s.NotifiedAt[key] = now;
            // não deixa crescer para sempre
            foreach (var old in s.NotifiedAt.Where(kv => now - kv.Value > TimeSpan.FromDays(90)).Select(kv => kv.Key).ToList()) s.NotifiedAt.Remove(old);
            s.Save();
        }
        Append(new NotificationEntry(now, category, title, text, tab, important, d));
        return d;
    }

    public static List<NotificationEntry> Load()
    {
        lock (Gate)
        {
            var r = JsonFile.Read<List<NotificationEntry>>(FilePath);
            return r.Kind == JsonReadKind.Ok && r.Value != null ? r.Value.Where(e => e != null && e.Title != null).ToList() : new();
        }
    }

    static void Append(NotificationEntry e)
    {
        lock (Gate)
        {
            var r = JsonFile.Read<List<NotificationEntry>>(FilePath);
            if (r.Kind == JsonReadKind.Unreadable) return; // bloqueado: não grava por cima
            var list = r.Value ?? new();
            list.Insert(0, e);
            if (list.Count > MaxEntries) list.RemoveRange(MaxEntries, list.Count - MaxEntries);
            try { JsonFile.Write(FilePath, list); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    public static void Clear()
    {
        lock (Gate) try { File.Delete(FilePath); } catch (IOException) { }
    }

    public static string DecisionText(NotifyDecision d) => d switch
    {
        NotifyDecision.Show => Loc.T("mostrada"),
        NotifyDecision.Muted => Loc.T("assunto silenciado"),
        NotifyDecision.Gaming => Loc.T("guardada durante um jogo"),
        NotifyDecision.QuietHours => Loc.T("horas de silêncio"),
        NotifyDecision.Disabled => Loc.T("notificações desligadas"),
        _ => Loc.T("repetida"),
    };
}
