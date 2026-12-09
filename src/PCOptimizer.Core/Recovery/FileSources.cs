using System.Management;
using PCOptimizer.Core.History;
using PCOptimizer.Core.Util;

namespace PCOptimizer.Core.Recovery;

/// <summary>
/// As fontes mais fiáveis: ficheiros inteiros que o Windows ainda guarda (Reciclagem e cópias de sombra).
/// Funcionam mesmo em SSD com TRIM, onde a leitura em bruto do disco quase nunca acha nada.
/// </summary>
public static class FileSources
{
    /// <summary>O que está na Reciclagem do disco (de todos os utilizadores, se for administrador).</summary>
    public static List<DeletedFile> RecycleBinFiles(string letter, CancellationToken ct = default)
    {
        var found = new List<DeletedFile>();
        foreach (var item in RecycleBin.ItemsOnDrive(letter + @":\", Admin.IsElevated))
        {
            ct.ThrowIfCancellationRequested();
            var origin = item.OriginalPath.Length > 2 ? item.OriginalPath[2..] : item.OriginalPath;
            try
            {
                if (File.Exists(item.DataPath))
                    Add(found, item.DataPath, Path.GetFileName(item.OriginalPath), Path.GetDirectoryName(origin) ?? "\\", item.Deleted, FileSource.RecycleBin);
                else if (Directory.Exists(item.DataPath))
                    foreach (var f in Directory.EnumerateFiles(item.DataPath, "*", new System.IO.EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                    {
                        var rel = Path.GetRelativePath(item.DataPath, f);
                        var sub = Path.GetDirectoryName(rel);
                        Add(found, f, Path.GetFileName(f), string.IsNullOrEmpty(sub) ? origin : origin + "\\" + sub, item.Deleted, FileSource.RecycleBin);
                    }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }
        return found;
    }

    /// <summary>
    /// Ficheiros que existem numa cópia de sombra do disco (pontos de restauro, "Versões anteriores") mas já não existem no disco.
    /// Só vê as pastas dos utilizadores (\Users): é onde estão os ficheiros pessoais e é muito mais rápido do que o disco todo.
    /// </summary>
    public static List<DeletedFile> ShadowCopyFiles(string letter, out int copies, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        string? volumeId = null;
        Wmi.Each("SELECT DeviceID, DriveLetter FROM Win32_Volume", o =>
        {
            if (string.Equals(o["DriveLetter"] as string, letter + ":", StringComparison.OrdinalIgnoreCase)) volumeId = o["DeviceID"] as string;
        });
        var shadows = new List<(string Device, DateTime When)>();
        if (volumeId != null)
            Wmi.Each("SELECT DeviceObject, InstallDate, VolumeName FROM Win32_ShadowCopy", o =>
            {
                if (!string.Equals(o["VolumeName"] as string, volumeId, StringComparison.OrdinalIgnoreCase) || o["DeviceObject"] is not string dev) return;
                var when = o["InstallDate"] is string s ? ManagementDateTimeConverter.ToDateTime(s) : DateTime.MinValue;
                shadows.Add((dev, when));
            });
        copies = shadows.Count;

        var found = new List<DeletedFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var opts = new System.IO.EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline };
        foreach (var (device, when) in shadows.OrderByDescending(s => s.When)) // a mais recente primeiro: é a versão mais atual de cada ficheiro
        {
            var root = device.TrimEnd('\\') + @"\"; // \\?\GLOBALROOT\Device\HarddiskVolumeShadowCopyN\
            progress?.Report(Loc.T($"A ver a cópia de sombra de {when:g}…"));
            var pending = new Stack<string>();
            pending.Push(root + "Users");
            while (pending.Count > 0 && found.Count < 200_000)
            {
                ct.ThrowIfCancellationRequested();
                var dir = pending.Pop();
                IEnumerable<FileSystemInfo> entries;
                try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", opts).ToList(); }
                catch { continue; }
                foreach (var e in entries)
                {
                    if (e is DirectoryInfo)
                    {
                        if (!e.Name.Equals("AppData", StringComparison.OrdinalIgnoreCase)) pending.Push(e.FullName);
                        continue;
                    }
                    if (!e.FullName.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                    var rel = e.FullName[root.Length..];
                    if (!seen.Add(rel) || File.Exists(letter + @":\" + rel)) continue;
                    var file = (FileInfo)e;
                    if (file.Length == 0) continue;
                    found.Add(new DeletedFile
                    {
                        Name = file.Name, Folder = "\\" + (Path.GetDirectoryName(rel) ?? ""), Size = file.Length,
                        Modified = file.LastWriteTime, Deleted = when, Source = FileSource.ShadowCopy, SourcePath = file.FullName,
                        State = RecoveryState.Intact, Intact = 1,
                    });
                }
            }
        }
        return found;
    }

    static void Add(List<DeletedFile> found, string dataPath, string name, string folder, DateTime deleted, FileSource source)
    {
        var info = new FileInfo(dataPath);
        if (!info.Exists || info.Length == 0) return;
        found.Add(new DeletedFile
        {
            Name = name, Folder = folder, Size = info.Length, Modified = info.LastWriteTime, Deleted = deleted,
            Source = source, SourcePath = dataPath, State = RecoveryState.Intact, Intact = 1,
        });
    }
}
