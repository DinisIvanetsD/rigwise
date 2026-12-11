using System.Diagnostics;
using Microsoft.Win32;
using Rigwise.Core.Settings;
using Rigwise.Core.Util;

namespace Rigwise.Core.Updates;

/// <summary>
/// Instalação "por utilizador", sem precisar de administrador: copia a app para
/// %LOCALAPPDATA%\Programs\Rigwise, cria o atalho no Menu Iniciar e regista-a em
/// Definições › Aplicações (para se poder desinstalar como qualquer outro programa).
/// </summary>
public static class Installer
{
    /// <summary>RIGWISE_INSTALL_ROOT: instala numa pasta de teste (atalhos e registo à parte, sem mexer no arranque).</summary>
    static string? TestRoot => Environment.GetEnvironmentVariable("RIGWISE_INSTALL_ROOT");

    static string UninstallKey => @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Rigwise" + (TestRoot is null ? "" : "-Test");

    public static string InstallDir => TestRoot is string t ? Path.Combine(t, "Rigwise") : Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Rigwise");

    public static string StartMenuShortcut => Path.Combine(
        TestRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Rigwise.lnk");

    public static string DesktopShortcut => Path.Combine(
        TestRoot is string t ? Path.Combine(t, "Desktop") : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Rigwise.lnk");

    /// <summary>A app está a correr da pasta da instalação antiga (para onde o atualizador antigo a copiou)?</summary>
    public static bool IsRunningOldInstall => TestRoot is null &&
        AppContext.BaseDirectory.TrimEnd('\\').Equals(OldName.InstallDir, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Passa a instalação da pasta antiga para a nova: copia, cria os atalhos e o registo novos, tira os antigos
    /// e apaga a pasta antiga quando esta cópia fechar. Devolve o executável novo.
    /// </summary>
    public static async Task<string> MoveOldInstallAsync(string version)
    {
        var exe = await InstallCoreAsync(File.Exists(DesktopShortcut), version);
        try { File.Delete(Path.Combine(InstallDir, OldName.Exe)); } catch { }
        Registry.CurrentUser.DeleteSubKeyTree(OldName.UninstallKey, false);
        foreach (var lnk in new[] { StartMenuShortcut, DesktopShortcut })
            try { File.Delete(Path.Combine(Path.GetDirectoryName(lnk)!, OldName.Folder + ".lnk")); } catch { }
        DeleteAfterExit(new[] { OldName.InstallDir });
        return exe;
    }

    /// <summary>
    /// O atualizador só copia ficheiros: tira os ficheiros com o nome antigo que ficaram ao lado do Rigwise.exe
    /// e mantém a versão certa em "Aplicações instaladas".
    /// </summary>
    public static void CleanUpOldName()
    {
        if (Packaging.IsPackaged || !Path.GetFileName(Environment.ProcessPath ?? "").Equals("Rigwise.exe", StringComparison.OrdinalIgnoreCase)) return;
        foreach (var f in new[] { OldName.Exe, OldName.Id + ".dll", OldName.Id + ".Core.dll", OldName.Id + ".deps.json", OldName.Id + ".runtimeconfig.json", OldName.Id + ".pdb", OldName.Id + ".Core.pdb" })
            try { File.Delete(Path.Combine(AppContext.BaseDirectory, f)); } catch { }
        if (!IsRunningInstalled) return;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(UninstallKey, writable: true);
            // a atualização só copia ficheiros: sem isto "Aplicações instaladas" dizia sempre a versão da instalação original
            if (k is not null && CurrentVersion() is { } v && k.GetValue("DisplayVersion") as string != v) k.SetValue("DisplayVersion", v);
        }
        catch { }
    }

    /// <summary>A versão do executável em curso ("0.12.0"), sem o "+commit" do SourceLink.</summary>
    public static string? CurrentVersion() =>
        Environment.ProcessPath is { } p && FileVersionInfo.GetVersionInfo(p).ProductVersion?.Split('+')[0] is { Length: > 0 } v ? v : null;

    public static bool IsRegistered
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(UninstallKey);
            return k?.GetValue("UninstallString") is string;
        }
    }

    /// <summary>A app que está a correr é a instalada?</summary>
    public static bool IsRunningInstalled =>
        AppContext.BaseDirectory.TrimEnd('\\').Equals(InstallDir, StringComparison.OrdinalIgnoreCase);

    public static bool IsInstalled => File.Exists(Path.Combine(InstallDir, "Rigwise.exe"));

    /// <summary>Copia, cria atalhos e regista. Devolve o caminho do executável instalado.</summary>
    public static async Task<string> InstallAsync(bool desktopShortcut, string version)
    {
        Simulation.Guard(Loc.T("instalar a app no PC (Menu Iniciar)"));
        return await InstallCoreAsync(desktopShortcut, version);
    }

    static async Task<string> InstallCoreAsync(bool desktopShortcut, string version)
    {
        var source = AppContext.BaseDirectory.TrimEnd('\\');
        if (IsInstalled && TestRoot is null)
        {
            // a cópia instalada aberta prende os ficheiros (robocopy dá "ERROR 32"): dá-lhe uns segundos e depois explica
            for (var i = 0; i < 10 && OtherCopiesRunning(); i++) await Task.Delay(500);
            if (OtherCopiesRunning())
                throw new InvalidOperationException(Loc.T("O Rigwise instalado está aberto. Fecha-o (ícone junto ao relógio › Sair) e tenta outra vez."));
        }
        Directory.CreateDirectory(InstallDir);
        await CopyAppFilesAsync(source, InstallDir);

        var exe = Path.Combine(InstallDir, "Rigwise.exe");
        await CreateShortcutAsync(StartMenuShortcut, exe);
        if (desktopShortcut)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(DesktopShortcut)!);
            await CreateShortcutAsync(DesktopShortcut, exe);
        }

        using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", "Rigwise");
            k.SetValue("DisplayVersion", version);
            k.SetValue("Publisher", "Rigwise");
            k.SetValue("DisplayIcon", exe);
            k.SetValue("InstallLocation", InstallDir);
            k.SetValue("UninstallString", $"\"{exe}\" --uninstall");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            k.SetValue("EstimatedSize", (int)(Storage.StorageDrives.FolderSize(InstallDir) / 1024), RegistryValueKind.DWord);
            k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
        }

        // se arrancava com o Windows a partir da pasta antiga, passa a arrancar a instalada
        if (TestRoot is null && AutoStart.IsEnabled)
        {
            using var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            run.DeleteValue(OldName.Id, false);
            run.SetValue("Rigwise", $"\"{exe}\" --tray");
        }
        return exe;
    }

    /// <summary>A lista dos ficheiros da app (files.txt, criada ao publicar). Null = compilação de desenvolvimento.</summary>
    public static List<string>? ManifestFiles(string folder)
    {
        var path = Path.Combine(folder, "files.txt");
        if (!File.Exists(path)) return null;
        return File.ReadAllLines(path)
            .Select(l => l.Trim().Replace('/', '\\'))
            // só caminhos relativos dentro da pasta (nada de "..\" nem C:\)
            .Where(l => l.Length > 0 && !Path.IsPathRooted(l) && !l.Split('\\').Contains(".."))
            .ToList();
    }

    /// <summary>
    /// Copia só os ficheiros da app. Sem isto, quem extraísse o ZIP diretamente nas Transferências
    /// e carregasse em Instalar copiava a pasta Transferências inteira.
    /// </summary>
    public static async Task CopyAppFilesAsync(string source, string target)
    {
        if (ManifestFiles(source) is { } files)
        {
            await Task.Run(() =>
            {
                foreach (var rel in files.Append("files.txt"))
                {
                    var from = Path.Combine(source, rel);
                    if (!File.Exists(from)) continue;
                    var to = Path.Combine(target, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(from, to, overwrite: true);
                }
            });
            return;
        }
        // compilação de desenvolvimento (sem files.txt): a pasta tem de ser só da app
        if (!File.Exists(Path.Combine(source, "Rigwise.deps.json")) || IsUserFolder(source))
            throw new InvalidOperationException(Loc.T("Esta pasta não parece ser só da app. Extrai o ZIP para uma pasta própria e tenta outra vez."));
        var r = await Shell.RunAsync("robocopy.exe", $"\"{source}\" \"{target}\" /E /R:2 /W:1 /NFL /NDL /NJH /NJS", 300_000);
        if (r.ExitCode >= 8) throw new InvalidOperationException(Loc.T("Não foi possível copiar os ficheiros: ") + Shell.CleanError(r));
    }

    static bool IsUserFolder(string folder)
    {
        var f = folder.TrimEnd('\\');
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new[]
        {
            profile, Path.Combine(profile, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        }.Any(p => f.Equals(p.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Outra cópia da app aberta (se correr como administrador nem se vê o caminho: conta como aberta).</summary>
    static bool OtherCopiesRunning()
    {
        foreach (var p in Process.GetProcessesByName("Rigwise"))
            using (p)
            {
                if (p.Id == Environment.ProcessId) continue;
                try
                {
                    var path = p.MainModule?.FileName;
                    if (path is null || path.StartsWith(InstallDir + "\\", StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch { return true; }
            }
        return false;
    }

    static async Task CreateShortcutAsync(string lnk, string target)
    {
        var script = $"$s=(New-Object -ComObject WScript.Shell).CreateShortcut({Shell.Quote(lnk)});" +
                     $"$s.TargetPath={Shell.Quote(target)};$s.WorkingDirectory={Shell.Quote(Path.GetDirectoryName(target)!)};" +
                     $"$s.IconLocation={Shell.Quote(target + ",0")};$s.Description='Rigwise';$s.Save()";
        var r = await Shell.PowerShellAsync(script);
        if (!r.Ok) throw new InvalidOperationException(Loc.T("Não foi possível criar o atalho: ") + Shell.CleanError(r));
    }

    /// <summary>
    /// Remove atalhos, registo e arranque automático; a pasta é apagada por um script depois de a app fechar.
    /// <paramref name="removeData"/> apaga também histórico, definições e backups dos ajustes.
    /// </summary>
    public static void Uninstall(bool removeData)
    {
        Simulation.Guard("desinstalar a app");
        foreach (var f in new[] { StartMenuShortcut, DesktopShortcut })
            try { if (File.Exists(f)) File.Delete(f); } catch { }
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        if (TestRoot is null) AutoStart.Set(false);

        // só apaga a pasta de instalação (nunca uma cópia noutro sítio, ex.: a pasta de desenvolvimento)
        var folders = new List<string>();
        if (IsInstalled) folders.Add(InstallDir);
        if (removeData) folders.Add(AppSettings.DataFolder);
        DeleteAfterExit(folders);
    }

    /// <summary>Apaga as pastas depois de esta cópia da app fechar (enquanto corre, os ficheiros estão presos).</summary>
    static void DeleteAfterExit(IReadOnlyCollection<string> folders)
    {
        if (folders.Count == 0) return;
        var script = Path.Combine(Path.GetTempPath(), $"Rigwise-delete-{Environment.ProcessId}.cmd");
        File.WriteAllText(script, $"""
            @echo off
            chcp 65001 >nul
            rem ^ o script é UTF-8: sem isto, pastas com acentos (C:\Users\João) não são encontradas
            :wait
            tasklist /fi "PID eq {Environment.ProcessId}" | find "{Environment.ProcessId}" >nul && (timeout /t 1 /nobreak >nul & goto wait)
            {string.Join("\r\n", folders.Select(f => $"rmdir /s /q \"{f}\""))}
            del "%~f0"
            """.ReplaceLineEndings("\r\n")); // o cmd com chcp 65001 precisa de CRLF
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"") { CreateNoWindow = true, UseShellExecute = false });
    }
}
