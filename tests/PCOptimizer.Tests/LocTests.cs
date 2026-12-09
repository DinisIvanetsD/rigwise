using System.Text.RegularExpressions;
using PCOptimizer.Core.Util;
using Xunit;

namespace PCOptimizer.Tests;

[CollectionDefinition("loc", DisableParallelization = true)]
public class LocCollection { }

[Collection("loc")] // mexe na língua global: corre sozinho, sem outros testes ao mesmo tempo
public class LocTests : IDisposable
{
    readonly string _before = Loc.Language;
    public void Dispose() => Loc.Language = _before;

    // o número e o alinhamento de cada valor têm de ser iguais; o formato pode ter texto traduzido ('às' → 'at')
    static IEnumerable<string> Holes(string s) =>
        Regex.Matches(s.Replace("{{", "").Replace("}}", ""), @"\{(\d+)(,-?\d+)?(:[^}]*)?\}").Select(m => m.Groups[1].Value + m.Groups[2].Value).OrderBy(x => x);

    [Fact]
    public void Cada_traducao_tem_os_mesmos_valores_que_o_original()
    {
        var bad = Loc.EnglishTable.Where(kv => !Holes(kv.Key).SequenceEqual(Holes(kv.Value))).Select(kv => kv.Key).ToList();
        Assert.True(bad.Count == 0, "Traduções com {n} diferentes:\n" + string.Join("\n", bad));
    }

    [Fact]
    public void Nenhuma_traducao_esta_vazia() =>
        Assert.DoesNotContain(Loc.EnglishTable, kv => string.IsNullOrWhiteSpace(kv.Value));

    [Fact]
    public void Modelo_do_texto_com_valores()
    {
        Loc.Language = "pt";
        var n = 1234.5;
        Assert.Equal($"Tens {n:N0} ficheiros em {"C:"}", Loc.T($"Tens {n:N0} ficheiros em {"C:"}"));
    }

    [Fact]
    public void Em_ingles_usa_a_traducao_e_sem_ela_fica_o_original()
    {
        Loc.Language = "en";
        var first = Loc.EnglishTable.FirstOrDefault(kv => !kv.Key.Contains('{'));
        if (first.Key != null) Assert.Equal(first.Value, Loc.T(first.Key));
        Assert.Equal("texto sem tradução nenhuma 123", Loc.T("texto sem tradução nenhuma 123"));
    }

    [Theory]
    [InlineData("Ainda sem diagnóstico", "No scan yet")]
    [InlineData("A leitura da placa falhou", "Reading the card failed")]
    [InlineData("temp.: falta administrador", "temp.: needs administrator")]
    public void Textos_do_inicio_em_portugues_e_em_ingles(string pt, string en)
    {
        Loc.Language = "pt";
        Assert.Equal(pt, Loc.T(pt));
        Loc.Language = "en";
        Assert.Equal(en, Loc.T(pt));
    }

    [Fact]
    public void Texto_com_valores_traduzido_em_ingles()
    {
        Loc.Language = "en";
        var done = 7;
        var total = 9;
        Assert.StartsWith("Partial score: 7 of 9 checks done.",
            Loc.T($"Pontuação parcial: {done} de {total} verificações feitas. As que falharam não contam como problema nem como \"está bem\"."));
    }

    /// <summary>
    /// Todos os textos do código têm tradução em inglês: corre o build/i18n.py (o mesmo que o publish.ps1 e o CI usam).
    /// Sem Python no PC o teste falha com uma explicação, em vez de passar sem verificar.
    /// </summary>
    [Fact]
    public void Nenhum_texto_sem_traducao() => CheckNoMissingTranslations();

    // a raiz do repositório a partir deste ficheiro (o teste pode correr compilado noutra pasta)
    static void CheckNoMissingTranslations([System.Runtime.CompilerServices.CallerFilePath] string self = "")
    {
        var root = Path.GetDirectoryName(self);
        while (root is not null && !File.Exists(Path.Combine(root, "PCOptimizer.sln"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        var psi = new System.Diagnostics.ProcessStartInfo("python", $"\"{Path.Combine(root!, "build", "i18n.py")}\" missing")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root,
        };
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        System.Diagnostics.Process p;
        try { p = System.Diagnostics.Process.Start(psi)!; }
        catch (System.ComponentModel.Win32Exception) { Assert.Fail("Este teste precisa do Python (python no PATH) para correr o build/i18n.py."); return; }
        using (p)
        {
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(60_000);
            Assert.True(output.TrimStart().StartsWith("0 sem "), "Textos sem tradução em inglês (python build/i18n.py missing):" + Environment.NewLine + output);
        }
    }
}
