using System.Management;

namespace Rigwise.Core.Util;

/// <summary>Resumo das peças do PC (para o relatório e o botão "Copiar"), sem o nome de utilizador.</summary>
public static class PcSummary
{
    public static string Redact(string s)
    {
        var user = Environment.UserName;
        return string.IsNullOrEmpty(user) ? s : s.Replace(user, "<utilizador>", StringComparison.OrdinalIgnoreCase);
    }

    static readonly System.Text.RegularExpressions.Regex Mac = new(@"\b[0-9A-Fa-f]{2}([:-])(?:[0-9A-Fa-f]{2}\1){4}[0-9A-Fa-f]{2}\b");
    static readonly System.Text.RegularExpressions.Regex Email = new(@"\b[\w.+-]+@[\w-]+(\.[\w-]+)+\b");
    static readonly System.Text.RegularExpressions.Regex ProductKey = new(@"\b([A-Z0-9]{5}-){4}[A-Z0-9]{5}\b");

    /// <summary>
    /// Para o que sai do PC (inventário, Multi-PC): além do nome de utilizador, esconde o nome do PC,
    /// endereços MAC, e-mails e chaves de produto. Os números de série nem chegam a ser lidos.
    /// </summary>
    public static string RedactSensitive(string s, string? user = null, string? machine = null)
    {
        if (string.IsNullOrEmpty(s)) return s;
        user ??= Environment.UserName;
        machine ??= Environment.MachineName;
        // padrões primeiro (um e-mail com o nome de utilizador lá dentro sai inteiro), depois o PC (que pode conter o utilizador)
        s = Email.Replace(s, "<email>");
        s = Mac.Replace(s, "<mac>");
        s = ProductKey.Replace(s, "<chave>");
        if (!string.IsNullOrEmpty(machine) && machine.Length >= 3) s = s.Replace(machine, "<pc>", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(user)) s = s.Replace(user, "<utilizador>", StringComparison.OrdinalIgnoreCase);
        return s;
    }

    static string? _summary;

    public static string Text()
    {
        if (_summary != null) return _summary;
        var lines = new List<string>();
        var os = Reg.Get(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName");
        var ver = Reg.Get(@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion");
        var build = Environment.OSVersion.Version.Build;
        // o registo ainda diz "Windows 10" no Windows 11; o número da build é o que conta
        lines.Add($"- Windows: {(build >= 22000 ? "Windows 11" : os)} {ver} (build {build})");
        lines.Add($"- RAM: {SystemInfo.GetMemory().TotalGb:N0} GB");
        Wmi("SELECT Name FROM Win32_Processor", o => lines.Add($"- CPU: {o["Name"]?.ToString()?.Trim()}"));
        var ram = Memory.RamStabilizer.Analyze();
        foreach (var m in ram.Modules) lines.Add($"- RAM {m}");
        if (ram.Modules.Count > 0) lines.Add(Loc.T($"- Perfil XMP/EXPO: {(ram.XmpActive ? Loc.T("ligado (overclock da RAM)") : Loc.T("desligado"))}"));
        Wmi("SELECT Name, DriverVersion FROM Win32_VideoController", o => lines.Add($"- GPU: {o["Name"]} (driver {o["DriverVersion"]})"));
        Wmi("SELECT Manufacturer, Product FROM Win32_BaseBoard", o => lines.Add($"- Motherboard: {o["Manufacturer"]} {o["Product"]}"));
        Wmi("SELECT SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS", o =>
        {
            var date = o["ReleaseDate"] is string d ? ManagementDateTimeConverter.ToDateTime(d).ToString("yyyy-MM-dd") : "?";
            lines.Add($"- BIOS: {o["SMBIOSBIOSVersion"]} ({date})");
        });
        Wmi("SELECT Model, Size FROM Win32_DiskDrive", o =>
        {
            var gb = o["Size"] is ulong size ? size / 1_000_000_000 : 0;
            lines.Add(Loc.T($"- Disco: {o["Model"]} ({gb} GB)"));
        });
        return _summary = string.Join("\n", lines);
    }

    static void Wmi(string query, Action<ManagementBaseObject> each) => Util.Wmi.Each(query, each);
}
