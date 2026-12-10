using System.Text.Json;
using Microsoft.Win32;

namespace Rigwise.Core.Settings;

/// <summary>Preferências do utilizador, em %LOCALAPPDATA%\Rigwise\settings.json.</summary>
public sealed class AppSettings
{
    // geral
    /// <summary>"auto" (língua do Windows), "pt" ou "en". Null = definições de antes da tradução (ver Load).</summary>
    public string? Language { get; set; }
    public bool StartWithWindows { get; set; }
    public bool CloseToTray { get; set; } = true;
    public bool Notifications { get; set; } = true;

    // manutenção automática
    public bool AutoMaintenance { get; set; } = true;
    public int MaintenanceDays { get; set; } = 7;
    public bool MaintainDiagnostics { get; set; } = true;
    public bool MaintainDrivers { get; set; } = true;
    public bool MaintainDisk { get; set; } = true;
    public DateTime? LastMaintenance { get; set; }
    /// <summary>"Começar do zero": ecrãs azuis, desligares e crashes só contam a partir daqui (null = últimos 30 dias).</summary>
    public DateTime? StabilitySince { get; set; }
    /// <summary>Último ecrã azul já avisado com notificação.</summary>
    public DateTime? LastCrashNotified { get; set; }

    /// <summary>O que já foi avisado (para não repetir a mesma notificação).</summary>
    public HashSet<string> NotifiedKeys { get; set; } = new();

    // centro de notificações (NotificationCenter)
    /// <summary>Quando cada notificação com chave apareceu (para não a repetir antes do tempo).</summary>
    public Dictionary<string, DateTime> NotifiedAt { get; set; } = new();
    /// <summary>Assuntos silenciados (NotifyCategory).</summary>
    public HashSet<string> MutedNotifyCategories { get; set; } = new();
    /// <summary>Durante um jogo as notificações ficam só no registo da app.</summary>
    public bool QuietWhileGaming { get; set; } = true;
    public bool QuietHours { get; set; }
    public int QuietFrom { get; set; } = 23;
    public int QuietTo { get; set; } = 8;

    // janela
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    public bool FirstRunDone { get; set; }

    // segurança

    // modo jogo
    public bool GameMode { get; set; } = true;
    /// <summary>Resposta lembrada por jogo (exe → "always" | "never").</summary>
    public Dictionary<string, string> GameChoices { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Jogos acrescentados pelo utilizador (nome do executável).</summary>
    public List<string> CustomGames { get; set; } = new();
    public bool PauseUpdatesWhilePlaying { get; set; } = true;
    public bool OverlayEnabled { get; set; } = true;
    /// <summary>Gravar cada jogo para o Replay das sessões (aba FPS). Vale a partir do jogo seguinte.</summary>
    public bool ReplayEnabled { get; set; } = true;
    public double? OverlayLeft { get; set; }
    public double? OverlayTop { get; set; }
    /// <summary>Quando a medição de FPS foi ativada (utilizador no grupo "Performance Log Users"); null = não ativada.</summary>
    public DateTime? FpsEnabledAt { get; set; }
    /// <summary>O Depois (When) do veredito em que o utilizador carregou em Manter: esse veredito já não volta a aparecer.</summary>
    public DateTime? FpsVerdictKeptAt { get; set; }

    // atualizações
    public bool CheckUpdates { get; set; } = true;
    public DateTime? LastUpdateCheck { get; set; }
    public string? SkippedVersion { get; set; }

    // cópia de segurança (Definições)
    public List<string> BackupFolders { get; set; } = new();
    public string? BackupDestination { get; set; }
    public DateTime? LastBackup { get; set; }
    /// <summary>Frequência da cópia agendada nas Tarefas do Windows (null = sem agendamento). Serve para avisar de cópias atrasadas.</summary>
    public Rigwise.Core.Storage.BackupFrequency? BackupScheduledFrequency { get; set; }

    // ------------------------------------------------------------------

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    static AppSettings? _current;

    static string NewDataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rigwise");

    /// <summary>
    /// %LOCALAPPDATA%\Rigwise. Se a pasta antiga ainda não foi mudada (estava presa por outra cópia aberta),
    /// continua a usar a antiga: senão o histórico e os backups dos ajustes pareciam perdidos.
    /// </summary>
    public static string DataFolder =>
        !Directory.Exists(NewDataFolder) && Directory.Exists(Updates.OldName.DataFolder) ? Updates.OldName.DataFolder : NewDataFolder;

    /// <summary>Muda a pasta de dados do nome antigo para o novo. Chamar antes de ler as definições.</summary>
    public static void MoveOldDataFolder()
    {
        if (Directory.Exists(NewDataFolder) || !Directory.Exists(Updates.OldName.DataFolder)) return;
        try { Directory.Move(Updates.OldName.DataFolder, NewDataFolder); }
        catch (IOException) { } // presa por outra cópia aberta: fica a antiga (DataFolder usa-a) e tenta no próximo arranque
        catch (UnauthorizedAccessException) { }
    }
    static string FilePath => Environment.GetEnvironmentVariable("RIGWISE_SETTINGS_FILE") ?? Path.Combine(DataFolder, "settings.json");

    public static AppSettings Current => _current ??= Load();

    /// <summary>A hora da última cópia como está no disco: a tarefa agendada (<c>--backup</c>) grava-a noutro processo.</summary>
    public static DateTime? LastBackupOnDisk() => Util.JsonFile.Read<AppSettings>(FilePath).Value?.LastBackup;

    static AppSettings Load()
    {
        if (Util.JsonFile.Read<AppSettings>(FilePath).Value is { } s)
        {
            // quem já usava a app (em português) continua em português, mesmo com o Windows noutra língua
            s.Language ??= s.FirstRunDone ? "pt" : "auto";
            return s;
        }
        return new AppSettings { Language = "auto" };
    }

    public void Save()
    {
        // a cópia agendada (--backup) grava LastBackup noutro processo: não a apagar com a hora antiga desta cópia
        if (LastBackupOnDisk() is DateTime disk && (LastBackup is not DateTime mine || disk > mine)) LastBackup = disk;
        try { Util.JsonFile.Write(FilePath, this, Json); }
        catch { }
    }
}

/// <summary>Arrancar com o Windows (chave Run do utilizador; não precisa de administrador).</summary>
public static class AutoStart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "Rigwise";

    public static bool IsEnabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(Name) is string || k?.GetValue(Updates.OldName.Id) is string;
        }
    }

    public static void Set(bool enabled)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        // no pacote MSIX a pasta do .exe muda a cada atualização: aponta para o alias, que fica igual
        // shortcut: chave Run em vez de StartupTask (precisa de unvirtualizedResources); passar a StartupTask se a Store recusar
        var exe = Util.Packaging.IsPackaged ? Util.Packaging.ExecutionAlias : Environment.ProcessPath;
        k.DeleteValue(Updates.OldName.Id, false);
        if (enabled) k.SetValue(Name, $"\"{exe}\" --tray");
        else k.DeleteValue(Name, false);
    }
}
