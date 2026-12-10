using System.Text.RegularExpressions;
using Rigwise.Core.History;
using Rigwise.Core.Util;

namespace Rigwise.Core.Services;

public enum ServiceStartMode { Automatic, Manual, Disabled, Boot, System, Unknown }

/// <summary>Protected = nunca se para nem se desativa (segurança/atualizações/UAC). Critical = o Windows pode deixar de funcionar.</summary>
public enum ServiceRisk { Normal, Critical, Protected }

public sealed record ServiceInfo(string Name, string DisplayName, string? Description, bool Running, ServiceStartMode StartMode,
    string? Path, string? Account, ServiceRisk Risk)
{
    public bool CanStop => Running && Risk != ServiceRisk.Protected;
    public bool CanDisable => StartMode != ServiceStartMode.Disabled && Risk == ServiceRisk.Normal;
    public bool IsMicrosoft => Path is { } p && p.Contains(@"\Windows\", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Gestor de serviços do Windows. Ler não precisa de admin; mudar precisa e segue a regra da app:
/// <c>Simulation.Guard → (confirmação na UI) → Admin.Require → guardar o estado → aplicar → ChangeLog.Record(UndoKind.Service)</c>.
/// Nunca para nem desativa o Windows Update, o Defender, a Firewall nem o UAC (<see cref="ProtectedNames"/>).
/// </summary>
public static class ServiceManager
{
    /// <summary>Segurança, atualizações e UAC: a app recusa pará-los ou desativá-los, sempre.</summary>
    public static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "wuauserv", "UsoSvc", "WaaSMedicSvc", "BITS", "TrustedInstaller",              // Windows Update
        "WinDefend", "WdNisSvc", "WdNisDrv", "Sense", "SecurityHealthService", "wscsvc", "MDCoreSvc", "WdBoot", "WdFilter", // Defender
        "mpssvc", "BFE",                                                                  // Firewall
        "Appinfo",                                                                        // UAC
    };

    /// <summary>Sem estes o Windows fica instável ou não arranca: pedem aviso e não se desativam.</summary>
    public static readonly HashSet<string> CriticalNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "RpcSs", "RpcEptMapper", "DcomLaunch", "LSM", "SamSs", "EventLog", "PlugPlay", "Power", "ProfSvc", "Winmgmt", "CryptSvc",
        "Dhcp", "Dnscache", "nsi", "NlaSvc", "netprofm", "Schedule", "BrokerInfrastructure", "CoreMessagingRegistrar", "SystemEventsBroker",
        "gpsvc", "AudioSrv", "AudioEndpointBuilder", "Themes", "UserManager", "StateRepository", "TokenBroker", "camsvc", "msiserver",
        "LanmanWorkstation", "KeyIso", "VaultSvc", "Wcmsvc", "WlanSvc", "EventSystem", "FontCache", "ShellHWDetection",
        "TimeBrokerSvc", "DispBrokerDesktopSvc", "DeviceInstall", "CoreUIRegistrar", "sppsvc", "WinHttpAutoProxySvc",
    };

    // nome de serviço: o que o Windows aceita, sem espaços nem aspas (vem de um ficheiro gravável quando se desfaz)
    static readonly Regex NameRx = new(@"^[A-Za-z0-9_.\-@$]{1,80}$", RegexOptions.Compiled);

    public static bool IsValidName(string? name) => name != null && NameRx.IsMatch(name);

    public static ServiceRisk RiskOf(string name) =>
        ProtectedNames.Contains(name) ? ServiceRisk.Protected : CriticalNames.Contains(name) ? ServiceRisk.Critical : ServiceRisk.Normal;

    public static ServiceStartMode ParseMode(string? wmi) => wmi?.Trim().ToLowerInvariant() switch
    {
        "auto" or "automatic" => ServiceStartMode.Automatic,
        "manual" => ServiceStartMode.Manual,
        "disabled" => ServiceStartMode.Disabled,
        "boot" => ServiceStartMode.Boot,
        "system" => ServiceStartMode.System,
        _ => ServiceStartMode.Unknown,
    };

    /// <summary>O argumento do <c>sc config start=</c>. Só os três que a app muda.</summary>
    public static string? ScMode(ServiceStartMode m) => m switch
    {
        ServiceStartMode.Automatic => "auto",
        ServiceStartMode.Manual => "demand",
        ServiceStartMode.Disabled => "disabled",
        _ => null,
    };

    public static async Task<List<ServiceInfo>> ListAsync(CancellationToken ct = default) => await Task.Run(() =>
    {
        var list = new List<ServiceInfo>();
        Wmi.Query("SELECT Name, DisplayName, Description, State, StartMode, PathName, StartName FROM Win32_Service", TimeSpan.FromSeconds(30), ct, o =>
        {
            if (o["Name"] is not string n || !IsValidName(n)) return;
            list.Add(new ServiceInfo(n, o["DisplayName"] as string ?? n, o["Description"] as string,
                string.Equals(o["State"] as string, "Running", StringComparison.OrdinalIgnoreCase),
                ParseMode(o["StartMode"] as string), o["PathName"] as string, o["StartName"] as string, RiskOf(n)));
        });
        return list.OrderBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }, ct);

    /// <summary>Filtra (puro): texto no nome/descrição e, opcionalmente, só os que estão a correr ou só os que não são da Microsoft.</summary>
    public static List<ServiceInfo> Query(IEnumerable<ServiceInfo> all, string? text, bool runningOnly, bool thirdPartyOnly)
    {
        var t = text?.Trim();
        return all.Where(s => (!runningOnly || s.Running) && (!thirdPartyOnly || !s.IsMicrosoft) &&
                              (string.IsNullOrEmpty(t) || s.Name.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                               s.DisplayName.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                               (s.Description?.Contains(t, StringComparison.OrdinalIgnoreCase) ?? false))).ToList();
    }

    /// <summary>Texto da confirmação (a UI mostra-o antes de chamar <see cref="StopAsync"/>).</summary>
    public static string StopConfirmText(ServiceInfo s) => s.Risk == ServiceRisk.Critical
        ? Loc.T($"⚠ \"{s.DisplayName}\" é um serviço importante do Windows. Pará-lo pode deixar o PC instável (rede, som, início de sessão…) até reiniciares.\n\nParar mesmo assim?")
        : Loc.T($"Parar \"{s.DisplayName}\"?\n\nOs programas que dependem dele podem deixar de funcionar até ele voltar a arrancar. Dá para desfazer no Histórico.");

    public static async Task<string> StopAsync(ServiceInfo s, CancellationToken ct = default)
    {
        if (!s.CanStop) throw new InvalidOperationException(Loc.T($"\"{s.DisplayName}\" protege o PC: a app nunca o para."));
        return await ApplyAsync(s, running: false, mode: null, ct);
    }

    public static Task<string> StartAsync(ServiceInfo s, CancellationToken ct = default) => ApplyAsync(s, running: true, mode: null, ct);

    public static async Task<string> SetStartModeAsync(ServiceInfo s, ServiceStartMode mode, CancellationToken ct = default)
    {
        if (ScMode(mode) is null) throw new ArgumentOutOfRangeException(nameof(mode));
        if (mode == ServiceStartMode.Disabled && !s.CanDisable)
            throw new InvalidOperationException(s.Risk == ServiceRisk.Protected
                ? Loc.T($"\"{s.DisplayName}\" protege o PC: a app nunca o desativa.")
                : Loc.T($"\"{s.DisplayName}\" é essencial ao Windows: a app não o desativa."));
        return await ApplyAsync(s, running: null, mode, ct);
    }

    static async Task<string> ApplyAsync(ServiceInfo s, bool? running, ServiceStartMode? mode, CancellationToken ct)
    {
        if (!IsValidName(s.Name)) throw new InvalidOperationException(Loc.T("Nome de serviço inválido."));
        Simulation.Guard(Loc.T($"mudar o serviço {s.DisplayName}"));
        Admin.Require();
        if (mode is { } m)
        {
            var r = await Shell.RunAsync("sc.exe", $"config {s.Name} start= {ScMode(m)}", 30_000, ct: ct);
            if (!r.Ok) throw new InvalidOperationException(Loc.T("O Windows recusou: ") + Shell.CleanError(r));
        }
        if (running is { } run)
        {
            var r = await Shell.RunAsync("sc.exe", $"{(run ? "start" : "stop")} {s.Name}", 60_000, ct: ct);
            // 1056 = já estava a correr; 1062 = já estava parado
            if (!r.Ok && r.ExitCode is not (1056 or 1062)) throw new InvalidOperationException(Loc.T("O Windows recusou: ") + Shell.CleanError(r));
        }
        var title = mode is { } mm
            ? Loc.T($"Serviço {s.DisplayName}: arranque {ModeText(s.StartMode)} → {ModeText(mm)}")
            : running == true ? Loc.T($"Serviço iniciado: {s.DisplayName}") : Loc.T($"Serviço parado: {s.DisplayName}");
        ChangeLog.Record(ChangeKind.Service, title, s.Name, UndoKind.Service, new()
        {
            ["name"] = s.Name,
            ["mode"] = ScMode(s.StartMode) ?? "",
            ["running"] = s.Running ? "1" : "0",
        });
        return "✓ " + title;
    }

    /// <summary>
    /// Desfaz (chamado pelo Histórico). Os dados vêm de history.json (gravável pelo utilizador): o nome e o modo
    /// são validados antes de chegar ao sc.exe elevado. Nunca deixa um serviço protegido parado/desativado.
    /// </summary>
    public static async Task<string> UndoAsync(IReadOnlyDictionary<string, string> data, CancellationToken ct = default)
    {
        if (!data.TryGetValue("name", out var name) || !IsValidName(name)) throw new InvalidOperationException(Loc.T("Nome de serviço inválido."));
        var mode = data.GetValueOrDefault("mode");
        if (mode is not (null or "" or "auto" or "demand" or "disabled")) throw new InvalidOperationException(Loc.T("Dados do histórico inválidos."));
        var protect = RiskOf(name) == ServiceRisk.Protected;
        if (protect && mode == "disabled") mode = null;
        var run = data.GetValueOrDefault("running") == "1";
        // protegido e o "repor" seria pará-lo/desativá-lo: não há nada a fazer (e não se diz que foi reposto)
        if (string.IsNullOrEmpty(mode) && protect && !run)
            return Loc.T($"Nada a repor em {name}: é um serviço protegido e a app nunca o para nem desativa.");
        Simulation.Guard(Loc.T($"repor o serviço {name}"));
        Admin.Require();
        if (!string.IsNullOrEmpty(mode))
        {
            var r = await Shell.RunAsync("sc.exe", $"config {name} start= {mode}", 30_000, ct: ct);
            if (!r.Ok) throw new InvalidOperationException(Loc.T("O Windows recusou: ") + Shell.CleanError(r));
        }
        if (run || !protect)
        {
            var r = await Shell.RunAsync("sc.exe", $"{(run ? "start" : "stop")} {name}", 60_000, ct: ct);
            if (!r.Ok && r.ExitCode is not (1056 or 1062)) throw new InvalidOperationException(Loc.T("O Windows recusou: ") + Shell.CleanError(r));
        }
        return Loc.T($"✓ Serviço {name} reposto como estava.");
    }

    public static string ModeText(ServiceStartMode m) => m switch
    {
        ServiceStartMode.Automatic => Loc.T("automático"),
        ServiceStartMode.Manual => Loc.T("manual"),
        ServiceStartMode.Disabled => Loc.T("desativado"),
        ServiceStartMode.Boot or ServiceStartMode.System => Loc.T("do sistema"),
        _ => "—",
    };

    public static void OpenServicesConsole() => Shell.Open("services.msc");
}
