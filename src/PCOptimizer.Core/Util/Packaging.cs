using System.Runtime.InteropServices;

namespace PCOptimizer.Core.Util;

/// <summary>
/// A app corre como pacote MSIX (Microsoft Store)? Aí é a Store que instala e atualiza,
/// e a pasta da app só se pode ler.
/// </summary>
public static class Packaging
{
    const int AppModelErrorNoPackage = 15700;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetCurrentPackageFullName(ref int length, char[]? fullName);

    public static bool IsPackaged { get; } = Detect();

    static bool Detect()
    {
        var length = 0;
        return GetCurrentPackageFullName(ref length, null) != AppModelErrorNoPackage;
    }

    /// <summary>
    /// O alias "rigwise.exe" que o pacote cria (AppExecutionAlias no manifesto). Ao contrário da pasta da app,
    /// que muda a cada versão, este caminho fica igual entre atualizações.
    /// </summary>
    public static string ExecutionAlias => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "rigwise.exe");
}
