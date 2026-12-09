using PCOptimizer.Core.Storage;
using PCOptimizer.Core.Util;

namespace PCOptimizer.App;

/// <summary>Uma linha da lista de duplicados: o título de um grupo ou um ficheiro (com caixa para escolher).</summary>
public sealed class DupeRowVm : Observable
{
    bool _selected;

    public string? Header { get; init; }
    public DuplicateGroup? Group { get; init; }
    public FoundFile? File { get; init; }

    public bool IsHeader => Header != null;
    public bool IsFile => File != null;
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }

    public string Path => File?.Path ?? "";
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string SizeText => File is null ? "" : SystemInfo.FormatBytes(File.Size);
    public string DateText => File?.Modified.ToString("d") ?? "";
}
