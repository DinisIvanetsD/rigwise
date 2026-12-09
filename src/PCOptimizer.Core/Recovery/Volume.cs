using System.Buffers;
using Microsoft.Win32.SafeHandles;
using PCOptimizer.Core.Util;

namespace PCOptimizer.Core.Recovery;

/// <summary>Um disco lido em bruto, só leitura. Nada aqui escreve no volume.</summary>
public interface IVolume : IDisposable
{
    long Length { get; }

    /// <summary>Quantos blocos de 4 KB o disco não deixou ler (setores estragados). Sempre 0 numa imagem.</summary>
    int UnreadableBlocks => 0;

    /// <summary>Lê <c>buffer.Length</c> bytes a partir de <paramref name="offset"/>; o que passa do fim vem a zeros.</summary>
    void ReadAt(long offset, Span<byte> buffer);
}

public static class VolumeExtensions
{
    /// <summary>Lê um bloco grande (a tabela FAT, o mapa de espaço livre) aos pedaços de 4 MB.</summary>
    public static void ReadLarge(this IVolume v, long offset, Span<byte> dest)
    {
        for (var done = 0; done < dest.Length; done += 4 << 20)
            v.ReadAt(offset + done, dest.Slice(done, Math.Min(4 << 20, dest.Length - done)));
    }
}

/// <summary>Uma imagem em memória ou em ficheiro (usada nos testes).</summary>
public sealed class StreamVolume(Stream stream) : IVolume
{
    public long Length => stream.Length;

    public void ReadAt(long offset, Span<byte> buffer)
    {
        buffer.Clear();
        if (offset >= stream.Length) return;
        stream.Position = offset;
        var got = 0;
        while (got < buffer.Length)
        {
            var n = stream.Read(buffer[got..]);
            if (n <= 0) break;
            got += n;
        }
    }

    public void Dispose() => stream.Dispose();
}

/// <summary>O volume do Windows (\\.\C:) aberto só para leitura. Precisa de administrador.</summary>
public sealed class RawVolume : IVolume
{
    // os volumes só aceitam leituras alinhadas ao setor: lemos blocos de 4 KB e devolvemos a parte pedida
    const int Align = 4096;
    readonly SafeFileHandle _handle;
    int _unreadable;

    /// <summary>Quantos blocos de 4 KB o disco não deixou ler (setores estragados).</summary>
    public int UnreadableBlocks => _unreadable;  // implementa IVolume

    RawVolume(SafeFileHandle handle, long length)
    {
        _handle = handle;
        Length = length;
    }

    public long Length { get; }

    public static RawVolume Open(string driveLetter)
    {
        Admin.Require();
        var letter = char.ToUpperInvariant(driveLetter.TrimEnd(':', '\\')[0]);
        if (!char.IsAsciiLetterUpper(letter)) throw new InvalidOperationException(Loc.T("Disco inválido."));
        var handle = File.OpenHandle($@"\\.\{letter}:", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new RawVolume(handle, new DriveInfo(letter.ToString()).TotalSize);
    }

    public void ReadAt(long offset, Span<byte> buffer)
    {
        if (buffer.IsEmpty) return;
        var start = offset / Align * Align;
        var end = (offset + buffer.Length + Align - 1) / Align * Align;
        var size = (int)(end - start);
        var tmp = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            var span = tmp.AsSpan(0, size);
            var got = 0;
            try
            {
                while (got < size)
                {
                    var n = RandomAccess.Read(_handle, span[got..], start + got);
                    if (n <= 0) break;
                    got += n;
                }
            }
            catch (IOException)
            {
                // setor estragado: repete bloco a bloco e deixa os ilegíveis a zeros, para o resto do disco continuar a ser lido
                for (got = 0; got < size; got += Align)
                {
                    try { RandomAccess.Read(_handle, span.Slice(got, Align), start + got); }
                    catch (IOException) { span.Slice(got, Align).Clear(); Interlocked.Increment(ref _unreadable); }
                }
            }
            span[got..].Clear();
            span.Slice((int)(offset - start), buffer.Length).CopyTo(buffer);
        }
        finally { ArrayPool<byte>.Shared.Return(tmp); }
    }

    public void Dispose() => _handle.Dispose();
}
