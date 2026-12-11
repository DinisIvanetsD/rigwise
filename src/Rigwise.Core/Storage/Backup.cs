using Rigwise.Core.History;
using Rigwise.Core.Util;

namespace Rigwise.Core.Storage;

public sealed record BackupResult(int Copied, int Unchanged, int Failed, long Bytes);

/// <summary>
/// Cópia de segurança simples: copia para o destino só o que é novo ou mudou (tamanho ou data) e nunca apaga nada no destino.
/// Para ficheiros pessoais; não é uma imagem do sistema.
/// </summary>
public static class Backup
{
    static readonly HashSet<string> Junk = new(StringComparer.OrdinalIgnoreCase) { "Thumbs.db", "desktop.ini" };

    public static List<string> DefaultFolders() => new[]
    {
        Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.Desktop,
    }.Select(Environment.GetFolderPath).Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Uma cópia no mesmo disco não protege contra o disco avariar: a interface avisa.</summary>
    public static bool SameDrive(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    public static BackupResult Run(IEnumerable<string> sources, string destination, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var folders = sources.Where(Directory.Exists).Select(s => Path.GetFullPath(s).TrimEnd('\\')).ToList();
        var dest = Path.GetFullPath(destination).TrimEnd('\\');
        // copiar para dentro da própria origem copiaria a cópia para dentro de si mesma sem parar
        if (folders.Any(s => dest.Equals(s, StringComparison.OrdinalIgnoreCase) || dest.StartsWith(s + "\\", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(Loc.T("O destino não pode estar dentro de uma das pastas a copiar."));
        Simulation.Guard(Loc.T($"copiar {folders.Count} pastas para {destination}"));
        Directory.CreateDirectory(dest);

        int copied = 0, same = 0, failed = 0;
        long bytes = 0;
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline };
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var src in folders)
        {
            var target = Path.Combine(dest, TargetName(src, used));
            foreach (var file in new DirectoryInfo(src).EnumerateFiles("*", opts))
            {
                ct.ThrowIfCancellationRequested();
                if (Junk.Contains(file.Name) || file.Name.StartsWith("~$")) continue;
                var to = Path.Combine(target, Path.GetRelativePath(src, file.FullName));
                try
                {
                    var existing = new FileInfo(to);
                    if (existing.Exists && existing.Length == file.Length && Math.Abs((existing.LastWriteTimeUtc - file.LastWriteTimeUtc).TotalSeconds) < 3) { same++; continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    file.CopyTo(to, overwrite: true);
                    copied++;
                    bytes += file.Length;
                    if (copied % 25 == 0) progress?.Report(Loc.T($"A copiar… {copied} ficheiros"));
                }
                catch (OperationCanceledException) { throw; }
                catch { failed++; } // em uso ou sem permissão
            }
        }
        ChangeLog.Record(ChangeKind.Files, Loc.T("Cópia de segurança feita"), Loc.T($"{copied} ficheiros novos ou alterados ({SystemInfo.FormatBytes(bytes)}) para {destination}"));
        return new BackupResult(copied, same, failed, bytes);
    }

    /// <summary>Nome da pasta no destino. Duas origens com o mesmo nome (D:\Fotos e E:\Fotos) não se podem misturar:
    /// a segunda leva o nome da pasta-mãe ("Fotos (E)"), ou um número.</summary>
    static string TargetName(string src, HashSet<string> used)
    {
        var name = new DirectoryInfo(src).Name.TrimEnd(':', '\\');
        var parent = Path.GetFileName(Path.GetDirectoryName(src)?.TrimEnd('\\') ?? "");
        if (string.IsNullOrEmpty(parent)) parent = Path.GetPathRoot(src)?.TrimEnd(':', '\\') ?? "";
        foreach (var candidate in new[] { name, $"{name} ({parent})" }.Concat(Enumerable.Range(2, 98).Select(n => $"{name} ({n})")))
            if (used.Add(candidate)) return candidate;
        return name + " " + Guid.NewGuid().ToString("N")[..6];
    }
}
