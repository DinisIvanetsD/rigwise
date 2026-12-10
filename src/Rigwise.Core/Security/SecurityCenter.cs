using System.Text.Json;
using Rigwise.Core.Util;

namespace Rigwise.Core.Security;

/// <summary>Estado de uma proteção. Incompatível (NotSupported) ≠ vulnerável (AtRisk) ≠ não deu para ler (Unknown).</summary>
public enum ProtectionState { Protected, AtRisk, NotSupported, Unknown, NeedsAdmin }

/// <param name="Advice">O que fazer; null quando está protegido.</param>
public sealed record SecurityItem(string Key, string Name, ProtectionState State, string Detail, string? Advice = null);

/// <param name="Score">0–100 só das proteções aplicáveis (NotSupported fica de fora); null se nenhuma deu para ler.</param>
public sealed record SecurityReport(IReadOnlyList<SecurityItem> Items, int? Score);

/// <summary>
/// Centro de segurança, SÓ LEITURA: mostra o estado do Defender, da Firewall (por perfil), do Secure Boot,
/// do TPM, do BitLocker, do UAC e das atualizações. Nunca liga nem desliga nada — abre as Definições do Windows.
/// </summary>
public static class SecurityCenter
{
    public static async Task<SecurityReport> ReadAsync(CancellationToken ct = default)
    {
        var raw = await ProbeAsync(ct);
        var items = Build(raw, Reg.Get(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA"));
        return new SecurityReport(items, ScoreOf(items));
    }

    /// <summary>Pontuação: percentagem de proteções aplicáveis que estão em Protected. NotSupported não conta.</summary>
    public static int? ScoreOf(IReadOnlyList<SecurityItem> items)
    {
        var applicable = items.Where(i => i.State is ProtectionState.Protected or ProtectionState.AtRisk or ProtectionState.NeedsAdmin).ToList();
        if (applicable.Count == 0) return null;
        return (int)Math.Round(100.0 * applicable.Count(i => i.State == ProtectionState.Protected) / applicable.Count);
    }

    /// <summary>Monta os itens a partir dos valores lidos (puro: os testes passam valores sem precisar do PC).</summary>
    public static IReadOnlyList<SecurityItem> Build(Dictionary<string, JsonElement> p, object? enableLua)
    {
        var list = new List<SecurityItem>();

        // ----- Defender -----
        if (Get(p, "defender") is { ValueKind: JsonValueKind.Object } d)
        {
            var rt = Bool(d, "RealTimeProtectionEnabled");
            var av = Bool(d, "AntivirusEnabled");
            list.Add(rt == true && av == true
                ? new("defender", Loc.T("Antivírus (Defender)"), ProtectionState.Protected, Loc.T("Proteção em tempo real ligada."))
                : new("defender", Loc.T("Antivírus (Defender)"), ProtectionState.AtRisk,
                    Loc.T("A proteção em tempo real está desligada."), Loc.T("Abre Segurança do Windows › Proteção contra vírus.")));
        }
        else list.Add(Unknown("defender", Loc.T("Antivírus (Defender)"), p));

        // ----- Firewall por perfil -----
        if (Get(p, "firewall") is { ValueKind: JsonValueKind.Array } fw)
        {
            var off = fw.EnumerateArray().Where(x => Bool(x, "Enabled") != true)
                        .Select(x => Str(x, "Name")).Where(n => n.Length > 0).ToList();
            list.Add(off.Count == 0
                ? new("firewall", Loc.T("Firewall"), ProtectionState.Protected, Loc.T("Ligada nos três perfis."))
                : new("firewall", Loc.T("Firewall"), ProtectionState.AtRisk,
                    Loc.T($"Desligada em: {string.Join(", ", off)}."), Loc.T("Abre Firewall do Windows e liga todos os perfis.")));
        }
        else list.Add(Unknown("firewall", Loc.T("Firewall"), p));

        // ----- Secure Boot ----- (bool, ou "unsupported" em BIOS/legacy)
        list.Add(Get(p, "secureboot") switch
        {
            { ValueKind: JsonValueKind.True } => new("secureboot", "Secure Boot", ProtectionState.Protected, Loc.T("Ligado.")),
            { ValueKind: JsonValueKind.False } => new("secureboot", "Secure Boot", ProtectionState.AtRisk, Loc.T("Desligado."), Loc.T("Liga o Secure Boot no UEFI/BIOS.")),
            { ValueKind: JsonValueKind.String } => new("secureboot", "Secure Boot", ProtectionState.NotSupported, Loc.T("Este PC não suporta (arranque antigo/BIOS).")),
            _ => Unknown("secureboot", "Secure Boot", p),
        });

        // ----- TPM -----
        if (Get(p, "tpm") is { ValueKind: JsonValueKind.Object } t)
        {
            var present = Bool(t, "TpmPresent");
            var ready = Bool(t, "TpmReady");
            list.Add(present is null ? Unknown("tpm", "TPM", p)
                : present == false
                ? new("tpm", "TPM", ProtectionState.NotSupported, Loc.T("Este PC não tem TPM."))
                : ready == true
                    ? new("tpm", "TPM", ProtectionState.Protected, Loc.T("Presente e pronto."))
                    : ready is null
                    // sem administrador só se sabe que existe
                    ? new("tpm", "TPM", ProtectionState.Protected, Loc.T("Presente (o estado completo só se lê como administrador)."))
                    : new("tpm", "TPM", ProtectionState.AtRisk, Loc.T("Presente mas não configurado."), Loc.T("Abre tpm.msc.")));
        }
        else list.Add(Unknown("tpm", "TPM", p));

        // ----- BitLocker (disco do Windows) -----
        list.Add(Get(p, "bitlocker") switch
        {
            { ValueKind: JsonValueKind.True } => new("bitlocker", "BitLocker", ProtectionState.Protected, Loc.T("Disco do Windows cifrado.")),
            { ValueKind: JsonValueKind.False } => new("bitlocker", "BitLocker", ProtectionState.AtRisk, Loc.T("Disco do Windows não cifrado."), Loc.T("Liga o BitLocker nas Definições (guarda a chave de recuperação).")),
            _ => Unknown("bitlocker", "BitLocker", p),
        });

        // ----- UAC ----- (registo, não vem do PowerShell)
        list.Add(enableLua switch
        {
            int v when v != 0 => new("uac", "UAC", ProtectionState.Protected, Loc.T("Ligado.")),
            int => new("uac", "UAC", ProtectionState.AtRisk, Loc.T("Desligado."), Loc.T("Liga o Controlo de Conta de Utilizador.")),
            _ => Unknown("uac", "UAC", p),
        });

        // ----- Atualizações do Windows -----
        if (Get(p, "updatesDisabled") is { ValueKind: JsonValueKind.True })
            list.Add(new("update", Loc.T("Windows Update"), ProtectionState.AtRisk,
                Loc.T("As atualizações automáticas estão desligadas."), Loc.T("Volta a ligar o Windows Update nas Definições.")));
        else if (Get(p, "updatesDisabled") is { ValueKind: JsonValueKind.False })
            list.Add(new("update", Loc.T("Windows Update"), ProtectionState.Protected, Loc.T("Atualizações automáticas ligadas.")));
        else list.Add(Unknown("update", Loc.T("Windows Update"), p));

        return list;
    }

    // Lê tudo o que dá num só PowerShell (só leitura). Cada chave falha para null sem parar as outras.
    static async Task<Dictionary<string, JsonElement>> ProbeAsync(CancellationToken ct)
    {
        const string script = """
            function Safe($b){ try { & $b } catch { $null } }
            $sys = $env:SystemDrive
            [ordered]@{
              defender  = Safe { Get-MpComputerStatus | Select-Object AntivirusEnabled,RealTimeProtectionEnabled,AntispywareEnabled }
              firewall  = Safe { Get-NetFirewallProfile | Select-Object Name,Enabled }
              # sem administrador o Confirm-SecureBootUEFI e o Get-Tpm não leem: usa o registo e os dispositivos
              secureboot= Safe {
                if ((Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control' -ErrorAction SilentlyContinue).PEFirmwareType -eq 1) { 'unsupported' }
                else { try { [bool](Confirm-SecureBootUEFI -ErrorAction Stop) } catch {
                  $v = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\SecureBoot\State' -ErrorAction SilentlyContinue).UEFISecureBootEnabled
                  if ($v -eq 1) { $true } elseif ($v -eq 0) { $false } else { $null } } }
              }
              tpm       = Safe {
                $t = Get-Tpm -ErrorAction SilentlyContinue | Select-Object TpmPresent,TpmReady
                if ($t -and $t.TpmPresent -ne $null) { $t }
                elseif (Get-PnpDevice -Class SecurityDevices -PresentOnly -ErrorAction SilentlyContinue | Where-Object FriendlyName -like '*Trusted Platform Module*') { [ordered]@{ TpmPresent = $true; TpmReady = $null } }
                else { $null }
              }
              bitlocker = Safe {
                # sem administrador o Get-BitLockerVolume dá "acesso negado": usa o estado que o Explorador mostra (1 = ligado, 2 = desligado)
                try { (Get-BitLockerVolume -MountPoint $sys -ErrorAction Stop).ProtectionStatus -eq 'On' }
                catch { $b = (New-Object -ComObject Shell.Application).NameSpace("$sys\").Self.ExtendedProperty('System.Volume.BitLockerProtection'); if ($b -eq 1) { $true } elseif ($b -eq 2) { $false } else { $null } }
              }
              updatesDisabled = Safe { $v = Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU' -ErrorAction SilentlyContinue; [bool]($v -and $v.NoAutoUpdate -eq 1) }
            } | ConvertTo-Json -Depth 4 -Compress
            """;
        try
        {
            var r = await Shell.PowerShellAsync(script, 60_000, ct);
            if (!r.Ok || r.StdOut.Trim().Length == 0) return new();
            using var doc = JsonDocument.Parse(r.StdOut);
            return doc.RootElement.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone());
        }
        catch (OperationCanceledException) { throw; }
        catch { return new(); }
    }

    static SecurityItem Unknown(string key, string name, Dictionary<string, JsonElement> p) =>
        new(key, name, ProtectionState.Unknown, Loc.T("Não deu para ler o estado."));

    static JsonElement? Get(Dictionary<string, JsonElement> p, string k) =>
        p.TryGetValue(k, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;
    // o ConvertTo-Json passa enums como número: o Enabled da firewall (GpoBoolean) chega como 1/0, não true/false
    static bool? Bool(JsonElement o, string prop) =>
        o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(prop, out var v) ? null
        : v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean()
        : v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n is 0 or 1 ? n == 1 : null;
    static string Str(JsonElement o, string prop) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(prop, out var v) ? v.ToString() : "";
}
