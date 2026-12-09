namespace PCOptimizer.Core.Recovery;

/// <summary>
/// Como o disco está organizado. Um endereço de cluster (<see cref="Run.Lcn"/>) está em bytes em
/// <c>DataOffset + Lcn * ClusterSize</c>; no NTFS DataOffset é 0.
/// </summary>
public sealed record VolumeInfo(int BytesPerSector, int ClusterSize, int RecordSize, long MftLcn, long TotalClusters,
    string FileSystem = "NTFS", long DataOffset = 0)
{
    public long ByteOffset(long lcn) => DataOffset + lcn * ClusterSize;
}

/// <summary>Um pedaço contínuo do ficheiro no disco. Lcn = -1 é uma zona vazia (sparse).</summary>
public sealed record Run(long Lcn, long Count);

public enum RecoveryState
{
    /// <summary>Os clusters ainda estão livres e têm dados: dá para recuperar.</summary>
    Intact,
    /// <summary>Parte dos clusters já foi usada por outros ficheiros.</summary>
    Partial,
    /// <summary>Tudo foi reutilizado: o conteúdo original já não existe.</summary>
    Overwritten,
    /// <summary>Os clusters estão livres mas a zeros (o SSD limpou-os com TRIM).</summary>
    Trimmed,
}

/// <summary>De onde vem o ficheiro. Por ordem de fiabilidade: Reciclagem e cópias de sombra são ficheiros inteiros; as outras leem o disco em bruto.</summary>
public enum FileSource { RecycleBin, ShadowCopy, Disk, DeepScan }

public enum FileCategory { Photos, Documents, Videos, Audio, Archives, Other }

public enum FileIntegrity
{
    /// <summary>Ainda não verificado.</summary>
    Unknown,
    /// <summary>A estrutura do ficheiro está completa (ex.: JPEG termina bem, ZIP tem a lista final).</summary>
    Ok,
    /// <summary>O ficheiro está cortado ou estragado.</summary>
    Damaged,
    /// <summary>Formato que a app não sabe verificar.</summary>
    NotChecked,
}

public sealed class DeletedFile
{
    /// <summary>Número do registo na MFT (-1 = não vem da MFT).</summary>
    public long Record { get; init; } = -1;
    public string Name { get; init; } = "";
    /// <summary>Pasta onde estava, sem a letra do disco (ex.: \Users\Ana\Documents).</summary>
    public string Folder { get; set; } = "";
    public long Size { get; init; }
    public DateTime Modified { get; init; }
    public DateTime Deleted { get; init; }
    public List<Run> Runs { get; init; } = new();
    /// <summary>Ficheiros pequenos ficam dentro do próprio registo da MFT.</summary>
    public byte[]? Resident { get; init; }
    public RecoveryState State { get; set; }
    /// <summary>Parte dos clusters que ainda está livre e só nossa (0 a 1).</summary>
    public double Intact { get; set; }
    public int Relevance { get; set; }
    public FileSource Source { get; init; } = FileSource.Disk;
    /// <summary>Caminho real do ficheiro quando vem da Reciclagem ou de uma cópia de sombra (copia-se como um ficheiro normal).</summary>
    public string? SourcePath { get; init; }
    public FileIntegrity Integrity { get; set; }

    public bool Carved => Source == FileSource.DeepScan;
    public string Extension => Path.GetExtension(Name).ToLowerInvariant();
    public FileCategory Category => FileKinds.Of(Extension);
    public bool CanRecover => State is RecoveryState.Intact or RecoveryState.Partial;
}

public static class FileKinds
{
    public static readonly HashSet<string> Documents = [".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".pdf", ".txt", ".odt", ".ods", ".odp", ".rtf", ".csv", ".md", ".pages", ".numbers", ".epub"];
    public static readonly HashSet<string> Photos = [".jpg", ".jpeg", ".png", ".heic", ".gif", ".bmp", ".webp", ".raw", ".cr2", ".nef", ".arw", ".dng", ".tif", ".tiff", ".psd"];
    public static readonly HashSet<string> Videos = [".mp4", ".mov", ".mkv", ".avi", ".wmv", ".webm", ".m4v", ".3gp"];
    public static readonly HashSet<string> Audio = [".mp3", ".wav", ".flac", ".m4a", ".ogg", ".aac", ".wma"];
    public static readonly HashSet<string> Archives = [".zip", ".rar", ".7z", ".tar", ".gz"];

    public static FileCategory Of(string ext) =>
        Photos.Contains(ext) ? FileCategory.Photos
        : Documents.Contains(ext) ? FileCategory.Documents
        : Videos.Contains(ext) ? FileCategory.Videos
        : Audio.Contains(ext) ? FileCategory.Audio
        : Archives.Contains(ext) ? FileCategory.Archives
        : FileCategory.Other;
}

/// <summary>Que clusters estão livres ($Bitmap do NTFS, tabela FAT, bitmap do exFAT).</summary>
public sealed class ClusterMap(byte[] bits, long total)
{
    public long Total => total;

    public bool IsFree(long lcn)
    {
        var i = lcn >> 3;
        return lcn >= 0 && lcn < total && i < bits.Length && (bits[i] & (1 << (int)(lcn & 7))) == 0;
    }
}

public sealed class ScanResult(VolumeInfo info, List<DeletedFile> files, ClusterMap map, int skipped)
{
    public VolumeInfo Info { get; } = info;
    public List<DeletedFile> Files { get; } = files;
    public ClusterMap Map { get; } = map;
    /// <summary>Apagados que a app não sabe ler (comprimidos, cifrados, metadados incompletos).</summary>
    public int Skipped { get; set; } = skipped;
    /// <summary>Avisos para mostrar ao utilizador (ex.: setores ilegíveis).</summary>
    public List<string> Notes { get; } = new();
}
