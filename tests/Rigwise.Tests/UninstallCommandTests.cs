using Rigwise.Core.Storage;
using Xunit;

namespace Rigwise.Tests;

/// <summary>Os comandos de desinstalação vêm do registo, onde outros programas escrevem: nunca passam pelo cmd.</summary>
public class UninstallCommandTests
{
    [Theory]
    [InlineData(@"""C:\Program Files\Git\unins000.exe"" /SILENT", @"C:\Program Files\Git\unins000.exe", "/SILENT")]
    [InlineData(@"C:\Program Files (x86)\Steam\uninstall.exe", @"C:\Program Files (x86)\Steam\uninstall.exe", "")]
    [InlineData(@"C:\Users\x\Discord\Update.exe --uninstall -s", @"C:\Users\x\Discord\Update.exe", "--uninstall -s")]
    [InlineData(@"C:\WINDOWS\system32\sdbinst.exe -u ""C:\a b\{1}.sdb""", @"C:\WINDOWS\system32\sdbinst.exe", @"-u ""C:\a b\{1}.sdb""")]
    [InlineData(@"rundll32.exe C:\a\DIFxAppA.dll, Remover C:\b.inf", "rundll32.exe", @"C:\a\DIFxAppA.dll, Remover C:\b.inf")]
    [InlineData("winget uninstall --product-code A.B", "winget", "uninstall --product-code A.B")]
    [InlineData("MsiExec /X{12} /qn", "MsiExec", "/X{12} /qn")]
    public void Splits_the_program_from_its_arguments(string command, string file, string args) =>
        Assert.Equal((file, args), AppInventory.SplitCommand(command));

    [Theory]
    [InlineData(@"""C:\x\u.exe"" /S & calc.exe", null)]
    [InlineData(null, @"C:\x\remover.exe & calc.exe")]
    [InlineData(null, "winget uninstall x & calc.exe")]
    public void Never_goes_through_cmd(string? quiet, string? normal)
    {
        var (file, args, _) = AppInventory.SilentCommand(new InstalledApp { Name = "X", Source = "Programa", QuietUninstallCommand = quiet, UninstallCommand = normal });
        Assert.DoesNotContain("cmd", file);
        Assert.EndsWith("& calc.exe", args); // vai como texto para o desinstalador, não corre
    }

    [Theory]
    [InlineData(@"C:\x\unins000.exe", "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART", true)]
    [InlineData(@"""C:\x\Update.exe"" --uninstall", "--uninstall -s", true)]
    [InlineData(@"""C:\x\uninstall.exe"" /allusers", "/allusers /S", true)]
    [InlineData(@"""C:\x\setup.exe"" /remove", "/remove", false)]
    public void Keeps_the_silent_options_of_each_installer(string command, string args, bool silent)
    {
        var r = AppInventory.SilentCommand(new InstalledApp { Name = "X", Source = "Programa", UninstallCommand = command });
        Assert.Equal((args, silent), (r.Args, r.Silent));
    }

    [Theory]
    [InlineData(@"HKCU\SOFTWARE\X", true, true)]
    [InlineData(null, true, true)]
    [InlineData(@"HKLM\SOFTWARE\X", true, false)]
    [InlineData(@"HKCU\SOFTWARE\X", false, false)]
    public void Commands_any_program_can_write_never_run_as_admin(string? key, bool elevated, bool drop) =>
        Assert.Equal(drop, AppInventory.MustDropAdmin(key, elevated));
}
