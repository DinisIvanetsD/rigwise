using PCOptimizer.Core.History;
using PCOptimizer.Core.Storage;
using PCOptimizer.Core.Util;

namespace PCOptimizer.Core.Recovery;

public enum RecoveryChance { Good, Medium, Low }

/// <summary>O que procurar. Por omissão tudo o que é rápido; a procura profunda é mais lenta e fica à parte.</summary>
public sealed record ScanOptions(bool RecycleBin = true, bool ShadowCopies = true, bool Disk = true, bool Deep = false);

public sealed class RecoverySession(string drive)
{
    public string Drive { get; } = drive;
    public List<DeletedFile> Files { get; } = new();
    /// <summary>Apagados que a app não sabe ler (comprimidos, cifrados, com metadados em falta).</summary>
    public int Skipped { get; set; }
    public int ShadowCopies { get; set; }
    public List<string> Notes { get; } = new();
    /// <summary>Como o disco está organizado, para ler os ficheiros que vêm do disco em bruto. null se não foi lido.</summary>
    public VolumeInfo? Info { get; set; }
    public TimeSpan Took { get; set; }
}

public sealed record RecoveryReport(List<string> Recovered, int Failed, int Skipped, string Folder, int Verified = 0, int Damaged = 0);

/// <summary>Procurar, ordenar e copiar ficheiros apagados. O disco de origem só é lido.</summary>
public static class FileRecovery
{
    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
        { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "LPT1", "LPT2", "LPT3" };

    /// <summary>Sistemas de ficheiros que a app sabe ler em bruto.</summary>
    public static bool IsSupportedFileSystem(string driveLetter)
    {
        try { return new DriveInfo(driveLetter.TrimEnd(':', '\\')).DriveFormat.ToUpperInvariant() is "NTFS" or "FAT32" or "EXFAT" or "FAT"; }
        catch { return false; }
    }

    /// <summary>Avalia a hipótese de recuperar neste disco, sem prometer nada: SSD com TRIM limpa os dados pouco depois de apagar.</summary>
    public static (RecoveryChance Level, string Text) Chance(DriveSummary d, bool? trimOn)
    {
        if (StorageDrives.IsHdd(d))
            return (RecoveryChance.Good, Loc.T("Disco HDD: os dados apagados ficam lá até serem escritos por cima. Boa hipótese se não usaste muito o PC desde então."));
        if (StorageDrives.IsSsd(d))
            return trimOn == false
                ? (RecoveryChance.Medium, Loc.T("SSD com TRIM desligado: os dados podem ainda lá estar, mas o SSD pode limpá-los a qualquer momento."))
                : (RecoveryChance.Low, Loc.T("SSD com TRIM ligado: o Windows manda o SSD limpar o espaço pouco depois de apagares. Muitos ficheiros já não têm dados; só os recentes ou muito pequenos costumam sobreviver. A Reciclagem e as cópias de sombra não dependem disto."));
        return (RecoveryChance.Medium, Loc.T("Disco amovível ou de tipo desconhecido: normalmente não usa TRIM, por isso a hipótese é boa se não escreveste mais nada nele."));
    }

    /// <summary>
    /// Procura por ordem de fiabilidade: Reciclagem, cópias de sombra, registos do disco e (opcional) procura profunda.
    /// Se uma fonte falhar, as outras continuam e o motivo fica em <see cref="RecoverySession.Notes"/>.
    /// </summary>
    public static Task<RecoverySession> ScanAsync(string driveLetter, ScanOptions options, IProgress<string>? progress, CancellationToken ct) =>
        Task.Run(() =>
        {
            var started = DateTime.Now;
            var letter = char.ToUpperInvariant(driveLetter.TrimEnd(':', '\\')[0]).ToString();
            var session = new RecoverySession(letter);

            if (options.RecycleBin)
            {
                progress?.Report(Loc.T("A ver a Reciclagem…"));
                Try(session, () => session.Files.AddRange(FileSources.RecycleBinFiles(letter, ct)));
            }
            if (options.ShadowCopies)
            {
                progress?.Report(Loc.T("A ver as cópias de sombra do Windows…"));
                Try(session, () =>
                {
                    session.Files.AddRange(FileSources.ShadowCopyFiles(letter, out var copies, progress, ct));
                    session.ShadowCopies = copies;
                });
            }
            if (options.Disk || options.Deep)
                Try(session, () => ScanDisk(letter, options, session, progress, ct));

            Dedupe(session);
            foreach (var f in session.Files) f.Relevance = RecoveryRanker.Score(f);
            session.Files.Sort((a, b) => b.Relevance.CompareTo(a.Relevance));
            session.Took = DateTime.Now - started;
            return session;
        }, ct);

    static void Try(RecoverySession session, Action source)
    {
        try { source(); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { session.Notes.Add(ex.Message); }
    }

    static void ScanDisk(string letter, ScanOptions options, RecoverySession session, IProgress<string>? progress, CancellationToken ct)
    {
        using var v = RawVolume.Open(letter);
        ScanResult? r = null;
        try
        {
            if (options.Disk) r = ScanVolume(v, progress, ct);
        }
        catch (InvalidDataException ex) when (options.Deep) { session.Notes.Add(ex.Message); } // a procura profunda ainda funciona

        VolumeInfo info;
        ClusterMap map;
        if (r != null)
        {
            session.Files.AddRange(r.Files);
            session.Skipped = r.Skipped;
            session.Info = info = r.Info;
            map = r.Map;
        }
        else
        {
            // sem tabela de ficheiros legível: trata o disco todo como espaço livre, em blocos de 512 bytes
            session.Info = info = new VolumeInfo(512, 512, 0, 0, v.Length / 512, "?");
            map = Carver.EverythingFree(info.TotalClusters);
        }
        if (options.Deep)
        {
            var known = session.Files.Where(f => f.Runs.Count > 0 && f.Runs[0].Lcn >= 0).Select(f => f.Runs[0].Lcn).ToHashSet();
            session.Files.AddRange(Carver.Scan(v, info, map, known, progress, ct));
        }
        if (v.UnreadableBlocks > 0)
            session.Notes.Add(Loc.T($"O disco tem {v.UnreadableBlocks} zonas que não deu para ler (setores estragados). Os ficheiros nessas zonas podem vir incompletos."));
    }

    /// <summary>Escolhe o leitor pelo tipo de sistema de ficheiros do disco.</summary>
    public static ScanResult ScanVolume(IVolume v, IProgress<string>? progress, CancellationToken ct)
    {
        var boot = new byte[512];
        v.ReadAt(0, boot);
        var oem = System.Text.Encoding.ASCII.GetString(boot, 3, 8);
        if (oem == "EXFAT   ") return ExFatScanner.Scan(v, progress, ct);
        if (System.Text.Encoding.ASCII.GetString(boot, 0x52, 8) == "FAT32   ") return FatScanner.Scan(v, progress, ct);
        return NtfsScanner.Scan(v, progress, ct);
    }

    /// <summary>Se o mesmo caminho vem de duas fontes, fica a mais fiável (cópia de sombra), a não ser que a do disco seja mais recente e esteja inteira.</summary>
    static void Dedupe(RecoverySession s)
    {
        var shadow = s.Files.Where(f => f.Source == FileSource.ShadowCopy)
            .GroupBy(f => (f.Folder + "\\" + f.Name).ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First());
        s.Files.RemoveAll(f => f.Source == FileSource.Disk && shadow.TryGetValue((f.Folder + "\\" + f.Name).ToLowerInvariant(), out var sh)
                               && (f.State != RecoveryState.Intact || f.Modified <= sh.Modified));
    }

    // ---------------- pré-visualização e recuperação ----------------

    /// <summary>Os primeiros bytes do ficheiro (ou ele todo, se for pequeno), para pré-visualizar e verificar sem o copiar.</summary>
    public static Task<byte[]> ReadPreviewAsync(RecoverySession session, DeletedFile file, int maxBytes, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            var n = (int)Math.Min(file.Size, maxBytes);
            if (file.SourcePath != null)
            {
                using var fs = new FileStream(file.SourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var buf = new byte[n];
                fs.ReadExactly(buf);
                return buf;
            }
            if (file.Resident != null) return file.Resident[..n];
            using var v = RawVolume.Open(session.Drive);
            var data = new byte[n];
            NtfsScanner.ReadRuns(v, session.Info ?? throw new InvalidOperationException(), file.Runs, 0, data);
            return data;
        }, ct);

    public static Task<RecoveryReport> RecoverAsync(RecoverySession session, IReadOnlyList<DeletedFile> files, string destination,
        bool keepFolders, IProgress<string>? progress, CancellationToken ct) =>
        Task.Run(() =>
        {
            var letter = session.Drive[0];
            ValidateDestination(destination, letter, files);
            Simulation.Guard(Loc.T($"recuperar {files.Count} ficheiros apagados de {letter}: para {destination}"));
            var needsDisk = files.Any(f => f.SourcePath == null && f.Resident == null);
            using var v = needsDisk ? RawVolume.Open(session.Drive) : null;
            var report = Recover(v, session.Info, files, destination, keepFolders, progress, ct);
            ChangeLog.Record(ChangeKind.Files, Loc.T($"Recuperou {report.Recovered.Count} ficheiros apagados de {letter}:"), destination);
            return report;
        }, ct);

    /// <summary>
    /// Quando se lê o disco em bruto, o destino não pode ser o mesmo disco (escrever lá estraga o que se quer salvar).
    /// Reciclagem e cópias de sombra não têm esse problema. O destino tem de ter espaço.
    /// </summary>
    public static void ValidateDestination(string destination, char sourceLetter, IReadOnlyList<DeletedFile> files)
    {
        var full = Path.GetFullPath(destination);
        var root = Path.GetPathRoot(full) ?? "";
        var raw = files.Any(f => f.CanRecover && f.SourcePath == null);
        if (raw && root.Length >= 2 && root[1] == ':' && char.ToUpperInvariant(root[0]) == char.ToUpperInvariant(sourceLetter))
            throw new InvalidOperationException(Loc.T($"Escolhe uma pasta noutro disco (ou numa pen USB), não em {sourceLetter}:. Escrever no disco de onde recuperas pode apagar para sempre o que queres salvar."));
        var need = files.Where(f => f.CanRecover).Sum(f => f.Size);
        try
        {
            var free = new DriveInfo(root).AvailableFreeSpace;
            if (free < need + (64L << 20))
                throw new InvalidOperationException(Loc.T($"Não há espaço no destino: faltam {SystemInfo.FormatBytes(need - free)}."));
        }
        catch (ArgumentException) { }
    }

    public static RecoveryReport Recover(IVolume? v, VolumeInfo? info, IReadOnlyList<DeletedFile> files, string destination,
        bool keepFolders = false, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(destination);
        var ok = new List<string>();
        int failed = 0, skipped = 0, verified = 0, damaged = 0;
        for (var i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var f = files[i];
            if (!f.CanRecover) { skipped++; continue; }
            progress?.Report(Loc.T($"A recuperar {i + 1} de {files.Count}: {f.Name}"));
            try
            {
                var folder = keepFolders ? FolderFor(destination, f) : destination;
                Directory.CreateDirectory(folder);
                var path = UniquePath(folder, f.Name);
                CopyOut(v, info, f, path, ct);
                f.Integrity = FileIntegrityCheck.Check(path);
                if (f.Integrity == FileIntegrity.Ok) verified++;
                else if (f.Integrity == FileIntegrity.Damaged) damaged++;
                ok.Add(path);
            }
            catch (OperationCanceledException) { throw; }
            catch { failed++; }
        }
        return new RecoveryReport(ok, failed, skipped, destination, verified, damaged);
    }

    static string FolderFor(string destination, DeletedFile f)
    {
        if (f.Carved) return Path.Combine(destination, "Procura profunda");
        var parts = f.Folder.Split('\\', StringSplitOptions.RemoveEmptyEntries).Select(SafeName);
        return Path.Combine([destination, .. parts]);
    }

    static void CopyOut(IVolume? v, VolumeInfo? info, DeletedFile f, string path, CancellationToken ct)
    {
        try
        {
            if (f.SourcePath != null) File.Copy(f.SourcePath, path, overwrite: false);
            else
            {
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                if (f.Resident != null) output.Write(f.Resident);
                else
                {
                    if (v is null || info is null) throw new InvalidOperationException("sem leitura do disco");
                    var buf = new byte[4 << 20];
                    for (long done = 0; done < f.Size;)
                    {
                        ct.ThrowIfCancellationRequested();
                        var n = (int)Math.Min(buf.Length, f.Size - done);
                        NtfsScanner.ReadRuns(v, info, f.Runs, done, buf.AsSpan(0, n));
                        output.Write(buf, 0, n);
                        done += n;
                    }
                }
            }
            if (f.Modified > DateTime.MinValue) File.SetLastWriteTime(path, f.Modified);
        }
        catch
        {
            try { File.Delete(path); } catch { }
            throw;
        }
    }

    public static string SafeName(string name)
    {
        var clean = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim().TrimEnd('.');
        if (clean.Length == 0) clean = "ficheiro";
        if (Reserved.Contains(Path.GetFileNameWithoutExtension(clean))) clean = "_" + clean;
        if (clean.Length > 150) clean = Path.GetFileNameWithoutExtension(clean)[..Math.Max(1, 150 - Path.GetExtension(clean).Length)] + Path.GetExtension(clean);
        return clean;
    }

    static string UniquePath(string folder, string name)
    {
        var safe = SafeName(name);
        var stem = Path.GetFileNameWithoutExtension(safe);
        var ext = Path.GetExtension(safe);
        var path = Path.Combine(folder, safe);
        for (var n = 2; File.Exists(path); n++) path = Path.Combine(folder, $"{stem} ({n}){ext}");
        return path;
    }
}

/// <summary>
/// Dá a cada ficheiro apagado um valor de "provavelmente interessa-te": documentos, fotos e vídeos nas tuas pastas
/// sobem; temporários, caches e ficheiros do Windows descem. É uma regra simples, não aprende nada.
/// </summary>
public static class RecoveryRanker
{
    static readonly HashSet<string> Work = [".cs", ".py", ".js", ".ts", ".java", ".cpp", ".psd", ".ai", ".blend", ".kdbx", ".sln", ".fig", ".sketch"];
    static readonly HashSet<string> Junk = [".tmp", ".temp", ".log", ".etl", ".dmp", ".cache", ".pf", ".lnk", ".ini", ".dat", ".sys", ".dll", ".exe", ".msi", ".crdownload", ".part", ".regtrans-ms", ".blf", ".db", ".bak"];
    static readonly string[] Mine = [@"\Documents\", @"\Documentos\", @"\Desktop\", @"\Área de Trabalho\", @"\Ambiente de Trabalho\", @"\Pictures\", @"\Imagens\", @"\Videos\", @"\Vídeos\", @"\Music\", @"\Downloads\", @"\OneDrive", @"\DCIM\"];

    public static int Score(DeletedFile f)
    {
        var s = 0;
        var ext = f.Extension;
        s += f.Category switch
        {
            FileCategory.Documents => 50,
            FileCategory.Photos => 40,
            FileCategory.Videos => 35,
            FileCategory.Archives => 25,
            FileCategory.Audio => 25,
            _ => Work.Contains(ext) ? 30 : Junk.Contains(ext) ? -60 : 0,
        };

        var path = f.Folder + "\\";
        if (path.Contains(@"\Users\", StringComparison.OrdinalIgnoreCase)) s += 10;
        if (Mine.Any(m => path.Contains(m, StringComparison.OrdinalIgnoreCase))) s += 30;
        if (path.Contains(@"\AppData\", StringComparison.OrdinalIgnoreCase)) s -= 30;
        if (path.StartsWith(@"\Windows\", StringComparison.OrdinalIgnoreCase) || path.StartsWith(@"\ProgramData\", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(@"\Program Files", StringComparison.OrdinalIgnoreCase)) s -= 40;
        if (path.StartsWith(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase)) s += 20; // esvaziado da Reciclagem: costuma ser coisa do utilizador

        if (f.Name.StartsWith("~$") || f.Name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)) s -= 50;
        if (f.Size < 1024) s -= 15;
        else if (f.Size >= 100 * 1024) s += 5;
        s += f.Source switch { FileSource.RecycleBin => 40, FileSource.ShadowCopy => 30, _ => 0 };
        if (f.State == RecoveryState.Intact) s += 20;
        else if (f.State == RecoveryState.Partial) s -= 10;
        else s -= 100;
        return s;
    }
}
