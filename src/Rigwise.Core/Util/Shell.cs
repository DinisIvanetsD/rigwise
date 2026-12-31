using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Rigwise.Core.Util;

public sealed record ShellResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Ok => ExitCode == 0;
}

/// <summary>Executa programas e scripts PowerShell sem janela.</summary>
public static class Shell
{
    /// <summary>
    /// Corre um programa e espera que acabe. No tempo limite devolve código −1; se <paramref name="ct"/> for cancelado
    /// lança OperationCanceledException. Nos dois casos o processo (e os que ele abriu) é terminado antes de voltar.
    /// </summary>
    public static async Task<ShellResult> RunAsync(string file, string args, int timeoutMs = 60_000, Encoding? encoding = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo(file, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (encoding != null)
        {
            psi.StandardOutputEncoding = encoding;
            psi.StandardErrorEncoding = encoding;
        }

        using var p = Process.Start(psi) ?? throw new InvalidOperationException(Loc.T($"Não foi possível iniciar {file}"));
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(timeoutMs);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, ct);
        try
        {
            await p.WaitForExitAsync(both.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            // espera que morra mesmo (fecha o stdout/stderr) para não deixar o processo nem as leituras pendentes
            try { p.WaitForExit(5_000); } catch { }
            var stdout = await outTask;
            await errTask;
            ct.ThrowIfCancellationRequested();
            return new ShellResult(-1, stdout, Loc.T("Tempo limite excedido."));
        }
        return new ShellResult(p.ExitCode, await outTask, await errTask);
    }

    public static Task<ShellResult> PowerShellAsync(string script, int timeoutMs = 120_000, CancellationToken ct = default)
    {
        var full = "$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.Encoding]::UTF8;" + script;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
        return RunAsync("powershell.exe",
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}", timeoutMs, Encoding.UTF8, ct);
    }

    /// <summary>Coloca uma string entre aspas simples para PowerShell.</summary>
    // o PowerShell trata as aspas curvas (U+2018–U+201B) como aspas simples: dobradas, ficam escapadas
    public static string Quote(string s) => "'" + Regex.Replace(s, "['\u2018\u2019\u201A\u201B]", "$0$0") + "'";

    /// <summary>Extrai uma mensagem legível do stderr do PowerShell (que pode vir em CLIXML).</summary>
    public static string CleanError(ShellResult r)
    {
        var err = r.StdErr;
        if (err.Contains("#< CLIXML"))
        {
            var parts = Regex.Matches(err, "<S S=\"Error\">(.*?)</S>").Select(m => m.Groups[1].Value);
            err = string.Concat(parts).Replace("_x000D_", "").Replace("_x000A_", "\n");
        }
        err = err.Trim();
        if (err.Length == 0) err = r.StdOut.Trim();
        if (err.Length == 0) err = Loc.T($"Falhou (código {r.ExitCode}).");
        var firstLine = err.Split('\n')[0].Trim();
        return firstLine.Length > 300 ? firstLine[..300] + "…" : firstLine;
    }

    /// <summary>
    /// Abre um programa com os direitos normais do utilizador, mesmo que a app esteja como administrador: quem o abre é
    /// o explorador do Windows. Lança uma exceção se não der (nunca o abre como administrador). O processo não é nosso,
    /// por isso devolve sempre null.
    /// </summary>
    public static Process? OpenWithoutAdmin(string file, string args)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!)!;
        // 8 = SWC_DESKTOP, 1 = SWFO_NEEDDISPATCH: a janela do ambiente de trabalho, que corre sem administrador
        int hwnd = 0;
        dynamic desktop = shell.Windows().FindWindowSW(0, 0, 8, ref hwnd, 1) ?? throw new InvalidOperationException("explorer.exe");
        desktop.Document.Application.ShellExecute(file, args, "", "open", 1);
        return null;
    }

    /// <summary>Abre um programa/documento/URL. Devolve false se o utilizador cancelou o pedido de administrador.</summary>
    public static bool Open(string target, string args = "", bool elevated = false)
    {
        var psi = new ProcessStartInfo(target, args) { UseShellExecute = true };
        if (elevated) psi.Verb = "runas";
        try
        {
            Process.Start(psi);
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }
}
