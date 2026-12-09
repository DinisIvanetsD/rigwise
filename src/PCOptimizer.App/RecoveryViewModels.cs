using System.Windows.Media;
using PCOptimizer.Core.Recovery;
using PCOptimizer.Core.Util;

namespace PCOptimizer.App;

/// <summary>Uma linha da lista de ficheiros apagados que se podem recuperar.</summary>
public sealed class RecoverFileVm : Observable
{
    bool _isSelected;

    public RecoverFileVm(DeletedFile file) => File = file;

    public DeletedFile File { get; }
    public string Name => File.Name;
    public bool CanSelect => File.CanRecover;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value && CanSelect); }
    public string SizeText => SystemInfo.FormatBytes(File.Size);

    public string Where => File.Carved
        ? Loc.T("Procura profunda · o nome e a pasta originais perderam-se")
        : File.Folder;

    public string DeletedText => File.Deleted > DateTime.MinValue ? File.Deleted.ToString("g") : "";

    public string SourceText => File.Source switch
    {
        FileSource.RecycleBin => Loc.T("🗑 Reciclagem"),
        FileSource.ShadowCopy => Loc.T("🕘 Cópia de sombra"),
        FileSource.DeepScan => Loc.T("🔬 Procura profunda"),
        _ => Loc.T("💽 Disco"),
    };

    public string StateText => File.State switch
    {
        RecoveryState.Intact => Loc.T("✓ Recuperável"),
        RecoveryState.Partial => Loc.T($"⚠ Parcial ({File.Intact:P0})"),
        RecoveryState.Trimmed => Loc.T("✗ Limpo pelo TRIM"),
        _ => Loc.T("✗ Escrito por cima"),
    };

    public SolidColorBrush StateBrush => File.State switch
    {
        RecoveryState.Intact => Palette.Ok,
        RecoveryState.Partial => Palette.Warning,
        _ => Palette.Critical,
    };

    public string StateTip => File.State switch
    {
        RecoveryState.Intact => Loc.T("Os dados deste ficheiro ainda estão no disco."),
        RecoveryState.Partial => Loc.T("Parte do espaço já foi usada por outros ficheiros: o ficheiro pode vir com partes estragadas."),
        RecoveryState.Trimmed => Loc.T("O SSD já limpou este espaço (TRIM): o ficheiro existe mas está vazio."),
        _ => Loc.T("O espaço deste ficheiro foi reutilizado: o conteúdo original já não existe."),
    };

    /// <summary>Preenchido quando se vê a pré-visualização ou depois de recuperar.</summary>
    public void RefreshIntegrity()
    {
        Raise(nameof(IntegrityText));
        Raise(nameof(IntegrityBrush));
    }

    public string IntegrityText => File.Integrity switch
    {
        FileIntegrity.Ok => Loc.T("estrutura completa"),
        FileIntegrity.Damaged => Loc.T("parece estragado"),
        _ => "",
    };

    public SolidColorBrush IntegrityBrush => File.Integrity == FileIntegrity.Ok ? Palette.Ok : Palette.Warning;

    /// <summary>Texto de detalhes para a pré-visualização.</summary>
    public string Details =>
        $"{File.Name}\n{SizeText}" +
        (File.Folder.Length > 0 && !File.Carved ? $"\n{File.Folder}" : "") +
        (File.Modified > DateTime.MinValue ? Loc.T($"\nÚltima alteração: {File.Modified:g}") : "") +
        $"\n{SourceText} · {StateText}";
}
