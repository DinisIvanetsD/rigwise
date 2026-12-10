using System.Runtime.CompilerServices;
using Rigwise.Core.Util;

namespace Rigwise.Tests;

static class TestSetup
{
    /// <summary>Os testes verificam os textos em português, seja qual for a língua do Windows (o GitHub Actions corre em inglês).</summary>
    [ModuleInitializer]
    internal static void Init() => Loc.Language = "pt";
}
