using System.Text.Json;

namespace PCOptimizer.Core.Util;

/// <summary>Como correu a leitura de um JSON (ver <see cref="JsonFile.Read{T}"/>).</summary>
public enum JsonReadKind { Ok, Missing, Corrupt, Unreadable }

/// <param name="Value">O conteúdo lido, ou <c>default</c> se não deu.</param>
public readonly record struct JsonReadResult<T>(JsonReadKind Kind, T? Value);

/// <summary>
/// Leitura e escrita de ficheiros JSON de forma segura: escrita atómica (.tmp + Move) e, ao ler,
/// distingue "não existe", "estragado" (vai para .bad) e "não deu para ler" (bloqueado/sem permissão).
/// Assim um ficheiro estragado nunca faz a app gravar por cima e perder o que lá estava.
/// </summary>
public static class JsonFile
{
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>Escreve de forma atómica: no NTFS, um corte de luz deixa o ficheiro antigo ou o novo, nunca meio.</summary>
    public static void Write<T>(string path, T value, JsonSerializerOptions? options = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, options ?? Indented));
        File.Move(tmp, path, true);
    }

    /// <summary>
    /// Lê o ficheiro. Não existe → Missing. Estragado → renomeia para .bad e devolve Corrupt.
    /// Bloqueado/sem permissão → Unreadable (quem chama NÃO deve gravar por cima).
    /// </summary>
    public static JsonReadResult<T> Read<T>(string path)
    {
        if (!File.Exists(path)) return new(JsonReadKind.Missing, default);
        string text;
        try { text = File.ReadAllText(path); }
        catch { return new(JsonReadKind.Unreadable, default); }
        try
        {
            return new(JsonReadKind.Ok, JsonSerializer.Deserialize<T>(text));
        }
        catch (JsonException)
        {
            try { File.Move(path, path + ".bad", true); } catch { }
            return new(JsonReadKind.Corrupt, default);
        }
    }
}
