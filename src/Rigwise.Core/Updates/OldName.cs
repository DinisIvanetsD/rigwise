namespace Rigwise.Core.Updates;

/// <summary>
/// Os nomes que a app usava antes de se chamar Rigwise em todo o lado (pastas, executável, registo, hosts, QoS).
/// Só servem para encontrar o que versões antigas deixaram no PC e passá-lo para o nome novo: não aparecem na app.
/// </summary>
public static class OldName
{
    /// <summary>Pasta de dados, executável, chave de arranque e de desinstalação.</summary>
    public const string Id = "PCOptimizer";
    /// <summary>Pasta da instalação.</summary>
    public const string Folder = "PC Optimizer";
    public const string Exe = Id + ".exe";
    public const string HostsBegin = "# >>> " + Folder + ": bloqueio de anúncios (não editar entre estas marcas)";
    public const string HostsEnd = "# <<< " + Folder;
    public const string QosPrefix = Id + "-";
    public const string SessionQosPrefix = "PCOptSession-";

    static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static string DataFolder => Path.Combine(LocalAppData, Id);
    public static string InstallDir => Path.Combine(LocalAppData, "Programs", Folder);
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + Id;
}
