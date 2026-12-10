using System.Management;
using Rigwise.Core.Drivers;
using Rigwise.Core.Util;

namespace Rigwise.Core.Hardware;

public enum PeripheralKind { Keyboard, Mouse, Controller, Audio, Camera, Monitor, Printer, Bluetooth, Storage }

/// <summary>Um dispositivo tal como o WMI o dá (Win32_PnPEntity + o driver de Win32_PnPSignedDriver, se houver).</summary>
public sealed record PnpRaw(string Name, string InstanceId, string Class, string? Manufacturer, uint ErrorCode,
    string? DriverVersion = null, DateTime? DriverDate = null, string? DriverProvider = null);

/// <param name="Count">Quantos iguais foram juntos (ex.: 3 × "Dispositivo de teclado HID").</param>
/// <param name="Problem">Explicação do erro do Gestor de Dispositivos; null = a funcionar.</param>
public sealed record Peripheral(PeripheralKind Kind, string Name, string InstanceId, string? Manufacturer, int Count, bool Usb,
    uint ErrorCode, string? Problem, string? DriverVersion, DateTime? DriverDate, string? DriverProvider);

/// <summary>
/// Periféricos ligados (teclados, ratos, comandos, áudio, câmaras, monitores, impressoras, Bluetooth, discos USB),
/// com o estado do driver. Só lê. Complementa <see cref="Components"/> (peças internas) e <see cref="DriverManager"/>
/// (dispositivos com erro); para reparar um com erro usa-se <see cref="DriverManager.ReinstallDeviceAsync"/>.
/// </summary>
public static class Peripherals
{
    public static async Task<List<Peripheral>> ListAsync(CancellationToken ct = default) => await Task.Run(() =>
    {
        var drivers = new Dictionary<string, (string? V, DateTime? D, string? P)>(StringComparer.OrdinalIgnoreCase);
        Wmi.Query("SELECT DeviceID, DriverVersion, DriverDate, DriverProviderName FROM Win32_PnPSignedDriver", TimeSpan.FromSeconds(30), ct, o =>
        {
            if (o["DeviceID"] is not string id) return;
            DateTime? date = null;
            if (o["DriverDate"] is string raw) try { date = ManagementDateTimeConverter.ToDateTime(raw); } catch { }
            drivers[id] = (o["DriverVersion"] as string, date, o["DriverProviderName"] as string);
        });
        var raws = new List<PnpRaw>();
        Wmi.Query("SELECT Name, DeviceID, PNPClass, Manufacturer, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE Present = TRUE",
            TimeSpan.FromSeconds(30), ct, o =>
            {
                var id = o["DeviceID"] as string ?? "";
                drivers.TryGetValue(id, out var d);
                raws.Add(new PnpRaw(o["Name"] as string ?? "", id, o["PNPClass"] as string ?? "", o["Manufacturer"] as string,
                    o["ConfigManagerErrorCode"] is { } c ? Convert.ToUInt32(c) : 0, d.V, d.D, d.P));
            });
        return Build(raws);
    }, ct);

    // HID que o Windows cria aos montes para cada rato/teclado: não são periféricos à parte
    static readonly string[] HidNoise =
    {
        "vendor-defined", "consumer control", "system controller", "definido pelo fornecedor", "controlo do consumidor",
        "controlador do sistema", "HID-compliant device", "Dispositivo compatível com HID", "USB Input Device", "Dispositivo de entrada USB",
        "Portable Device Control", "Wireless Radio Controls",
    };

    /// <summary>Que periférico é (puro). null = não é um periférico que interesse mostrar.</summary>
    public static PeripheralKind? Classify(string pnpClass, string name, string instanceId)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var usb = instanceId.StartsWith("USB", StringComparison.OrdinalIgnoreCase) || instanceId.StartsWith("USBSTOR", StringComparison.OrdinalIgnoreCase);
        switch (pnpClass.ToUpperInvariant())
        {
            case "KEYBOARD": return PeripheralKind.Keyboard;
            case "MOUSE": return PeripheralKind.Mouse;
            case "XNACOMPOSITE": return PeripheralKind.Controller;
            case "HIDCLASS":
                if (HidNoise.Any(n => name.Contains(n, StringComparison.OrdinalIgnoreCase))) return null;
                return name.Contains("game", StringComparison.OrdinalIgnoreCase) || name.Contains("controller", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("comando", StringComparison.OrdinalIgnoreCase) || name.Contains("jogo", StringComparison.OrdinalIgnoreCase)
                    ? PeripheralKind.Controller : null;
            case "AUDIOENDPOINT": return PeripheralKind.Audio;
            case "CAMERA": case "IMAGE": return PeripheralKind.Camera;
            case "MONITOR": return PeripheralKind.Monitor;
            case "PRINTQUEUE": return instanceId.Equals(@"SWD\PRINTENUM\PRINTQUEUES", StringComparison.OrdinalIgnoreCase) // a raiz das filas
                    || name.Contains("PDF", StringComparison.OrdinalIgnoreCase) || name.Contains("OneNote", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("XPS", StringComparison.OrdinalIgnoreCase) || name.Contains("Fax", StringComparison.OrdinalIgnoreCase)
                ? null : PeripheralKind.Printer;
            case "BLUETOOTH":
                // só o aparelho emparelhado (BTHENUM\DEV_<endereço> ou BTHLE\DEV_…); os perfis dele ({GUID}_…) e os enumeradores não são aparelhos
                return instanceId.StartsWith(@"BTHENUM\DEV_", StringComparison.OrdinalIgnoreCase) || instanceId.StartsWith(@"BTHLE\DEV_", StringComparison.OrdinalIgnoreCase)
                    ? PeripheralKind.Bluetooth : null;
            case "DISKDRIVE": return usb ? PeripheralKind.Storage : null;
            default: return null;
        }
    }

    /// <summary>Monta a lista (puro): classifica, junta os iguais e explica os erros com o texto do Gestor de Dispositivos.</summary>
    public static List<Peripheral> Build(IEnumerable<PnpRaw> raws)
    {
        var list = new List<Peripheral>();
        foreach (var g in raws
                     .Select(r => (R: r, K: Classify(r.Class, r.Name.Trim(), r.InstanceId)))
                     .Where(x => x.K != null)
                     .GroupBy(x => (x.K, Name: x.R.Name.Trim().ToLowerInvariant(), Bad: x.R.ErrorCode != 0 && x.R.ErrorCode is not (45 or 47))))
        {
            var first = g.First().R;
            var code = g.Key.Bad ? g.Select(x => x.R.ErrorCode).First(c => c != 0) : 0u;
            list.Add(new Peripheral(g.Key.K!.Value, first.Name.Trim(), first.InstanceId, Clean(first.Manufacturer), g.Count(),
                g.Any(x => x.R.InstanceId.StartsWith("USB", StringComparison.OrdinalIgnoreCase)),
                code, code == 0 ? null : DriverManager.Explain(code).Text,
                first.DriverVersion, first.DriverDate, Clean(first.DriverProvider)));
        }
        return list.OrderBy(p => p.ErrorCode == 0).ThenBy(p => p.Kind).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // "(Standard keyboards)" / "(Tipos de monitor padrão)" não diz nada
    static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) || s.TrimStart().StartsWith('(') ? null : s.Trim();

    public static void OpenDeviceManager() => Shell.Open("devmgmt.msc");
    public static void OpenBluetoothSettings() => Shell.Open("ms-settings:bluetooth");
    public static void OpenPrinterSettings() => Shell.Open("ms-settings:printers");
}
