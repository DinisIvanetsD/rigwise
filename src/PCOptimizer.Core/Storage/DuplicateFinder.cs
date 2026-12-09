using System.Security.Cryptography;
using PCOptimizer.Core.History;
using PCOptimizer.Core.Util;

namespace PCOptimizer.Core.Storage;

public sealed record FoundFile(string Path, long Size, DateTime Modified);

/// <summary>Ficheiros com exatamente o mesmo conteúdo. <see cref="Files"/> vem do mais antigo para o mais recente.</summary>
public sealed record DuplicateGroup(long Size, List<FoundFile> Files)
{
    /// <summary>Espaço que se liberta ficando só com uma cópia.</summary>
    public long Wasted => Size * (Files.Count - 1);
}

/// <summary>Procura ficheiros repetidos e ficheiros grandes que já ninguém mexe. Só lê; apagar vai sempre para a Reciclagem.</summary>
public static class DuplicateFinder
{
    // pastas do sistema e dos programas: apagar aqui pode estragar o Windows ou programas
    static readonly string[] SkipFolders =
        ["Windows", "Program Files", "Program Files (x86)", "ProgramData", "AppData", "$Recycle.Bin", "System Volume Information", "node_modules", ".git"];

    public static IEnumerable<FoundFile> Enumerate(IEnumerable<string> roots, long minSize, CancellationToken ct = default)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline };
        var pending = new Stack<string>(roots.Where(Directory.Exists));
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            FileSystemInfo[] entries;
            try { entries = new DirectoryInfo(dir).GetFileSystemInfos("*", opts); }
            catch { continue; }
            foreach (var e in entries)
            {
                if (e is DirectoryInfo)
                {
                    if (!SkipFolders.Contains(e.Name, StringComparer.OrdinalIgnoreCase)) pending.Push(e.FullName);
                }
                else if (e is FileInfo f && f.Length >= minSize && seen.Add(f.FullName))
                    yield return new FoundFile(f.FullName, f.Length, f.LastWriteTime);
            }
        }
    }

    /// <summary>Agrupa por tamanho, depois pelo início do ficheiro (64 KB) e só no fim compara tudo: assim quase nada é lido por inteiro.</summary>
    public static List<DuplicateGroup> FindDuplicates(IEnumerable<string> roots, long minSize, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var sameSize = Enumerate(roots, minSize, ct).GroupBy(f => f.Size).Where(g => g.Count() > 1).ToList();
        var groups = new List<DuplicateGroup>();
        var done = 0;
        foreach (var size in sameSize)
        {
            foreach (var head in size.GroupBy(f => Hash(f.Path, 64 << 10, ct)).Where(g => g.Key != null && g.Count() > 1))
            foreach (var full in head.GroupBy(f => Hash(f.Path, long.MaxValue, ct)).Where(g => g.Key != null && g.Count() > 1))
                groups.Add(new DuplicateGroup(size.Key, full.OrderBy(f => f.Modified).ToList()));
            progress?.Report(Loc.T($"A comparar ficheiros… {++done} de {sameSize.Count} tamanhos"));
        }
        return groups.OrderByDescending(g => g.Wasted).ToList();
    }

    /// <summary>Os maiores ficheiros que não são alterados há mais de <paramref name="olderThanDays"/> dias.</summary>
    public static List<FoundFile> LargeOldFiles(IEnumerable<string> roots, long minSize, int olderThanDays, int take, CancellationToken ct = default)
    {
        var limit = DateTime.Now.AddDays(-olderThanDays);
        return Enumerate(roots, minSize, ct).Where(f => f.Modified < limit).OrderByDescending(f => f.Size).Take(take).ToList();
    }

    static string? Hash(string path, long limit, CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
            using var sha = SHA256.Create();
            var buf = new byte[1 << 16];
            for (long left = limit; left > 0;)
            {
                ct.ThrowIfCancellationRequested();
                var n = fs.Read(buf, 0, (int)Math.Min(buf.Length, left));
                if (n <= 0) break;
                sha.TransformBlock(buf, 0, n, null, 0);
                left -= n;
            }
            sha.TransformFinalBlock([], 0, 0);
            return Convert.ToHexString(sha.Hash!);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; } // em uso ou sem permissão
    }

    /// <summary>
    /// Envia cópias para a Reciclagem. Nunca apaga a última: se, ao apagar, já não houver outra cópia inteira no disco
    /// (ou se escolheram todas), o grupo é ignorado.
    /// </summary>
    public static (long Bytes, int Items, int Failed) RecycleDuplicates(IEnumerable<(DuplicateGroup Group, IReadOnlyList<FoundFile> Remove)> picks)
    {
        Simulation.Guard(Loc.T("enviar ficheiros repetidos para a Reciclagem"));
        long bytes = 0;
        int items = 0, failed = 0;
        foreach (var (group, remove) in picks)
        {
            var kept = group.Files.Where(f => !remove.Contains(f) && File.Exists(f.Path) && new FileInfo(f.Path).Length == group.Size);
            if (!kept.Any()) { failed += remove.Count; continue; }
            foreach (var f in remove)
            {
                if (IsProtected(f.Path)) { failed++; continue; }
                if (FolderAdvisor.SendToRecycleBin(f.Path) && !File.Exists(f.Path)) { bytes += f.Size; items++; }
                else failed++;
            }
        }
        Record(Loc.T("Ficheiros repetidos enviados para a Reciclagem"), items, bytes);
        return (bytes, items, failed);
    }

    public static (long Bytes, int Items, int Failed) RecycleFiles(IEnumerable<FoundFile> files)
    {
        Simulation.Guard(Loc.T("enviar ficheiros para a Reciclagem"));
        long bytes = 0;
        int items = 0, failed = 0;
        foreach (var f in files)
        {
            if (IsProtected(f.Path)) { failed++; continue; }
            if (FolderAdvisor.SendToRecycleBin(f.Path) && !File.Exists(f.Path)) { bytes += f.Size; items++; }
            else failed++;
        }
        Record(Loc.T("Ficheiros grandes enviados para a Reciclagem"), items, bytes);
        return (bytes, items, failed);
    }

    static void Record(string title, int items, long bytes)
    {
        if (items > 0) ChangeLog.Record(ChangeKind.Files, title, Loc.T($"{items} ficheiros · {SystemInfo.FormatBytes(bytes)} · estão na Reciclagem, dá para os repor de lá"));
    }

    /// <summary>Nunca mexe no Windows nem nos programas, mesmo que a lista os mostrasse.</summary>
    public static bool IsProtected(string path)
    {
        var parts = path.Split('\\', StringSplitOptions.RemoveEmptyEntries).Skip(1); // sem a letra do disco
        return parts.Take(1).Any(p => p.Equals("Windows", StringComparison.OrdinalIgnoreCase) || p.StartsWith("Program Files", StringComparison.OrdinalIgnoreCase)
                                       || p.Equals("ProgramData", StringComparison.OrdinalIgnoreCase));
    }
}
