using PCOptimizer.Core.Util;
using Xunit;

namespace PCOptimizer.Tests;

public class PackagingTests
{
    [Fact]
    public void Testes_nao_correm_como_pacote()
    {
        // fora do MSIX o atualizador e o instalador têm de continuar ativos
        Assert.False(Packaging.IsPackaged);
    }

    [Fact]
    public void Alias_fica_na_pasta_WindowsApps_do_utilizador()
    {
        Assert.EndsWith(@"\Microsoft\WindowsApps\rigwise.exe", Packaging.ExecutionAlias);
    }
}
