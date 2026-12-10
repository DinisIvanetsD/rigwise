# Gera a pasta da app e o ZIP que o atualizador descarrega das Releases do GitHub.
#   .\build\publish.ps1                 -> publish\Rigwise-win-x64.zip
#   .\build\publish.ps1 -Release        -> e cria a Release no GitHub (precisa do gh com login)
param([switch]$Release)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'publish'
# a pasta tem o nome que o utilizador vê quando extrai o ZIP
$app = Join-Path $out 'Rigwise'

# textos novos sem tradução em inglês apareceriam em português a quem usa a app em inglês
$missing = python (Join-Path $PSScriptRoot 'i18n.py') missing
if ("$missing" -notmatch '^0 sem') { throw "Há textos sem tradução em inglês ($missing). Vê a lista com: python build\i18n.py missing" }

dotnet test (Join-Path $root 'tests\Rigwise.Tests') -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Os testes falharam: não publico.' }

if (Test-Path $app) { Remove-Item $app -Recurse -Force }
# com o .NET incluído: abre em qualquer Windows 10/11 de 64 bits sem instalar nada
dotnet publish (Join-Path $root 'src\Rigwise.App') -c Release -r win-x64 --self-contained true -o $app --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'O publish falhou.' }
Get-ChildItem $app -Recurse -File -Exclude *.pdb | ForEach-Object { $_.FullName.Substring($app.Length + 1) } | Set-Content (Join-Path $app 'files.txt') -Encoding utf8
Get-ChildItem $app -Recurse -Filter *.pdb | Remove-Item

$zip = Join-Path $out 'Rigwise-win-x64.zip'
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $app -DestinationPath $zip  # a pasta inteira: o ZIP extrai para "Rigwise\"
# Ponte para quem ainda tem uma versão com o nome antigo: o atualizador dessas versões só descarrega
# PCOptimizer-win-x64.zip e só abre PCOptimizer.exe. Este ZIP é o mesmo, com uma cópia do Rigwise.exe com esse nome;
# ao abrir, a app muda-se para a pasta nova e apaga a cópia. shortcut: tirar quando já ninguém usar a 0.12.x ou anterior.
$bridgeDir = Join-Path $out 'bridge'
if (Test-Path $bridgeDir) { Remove-Item $bridgeDir -Recurse -Force }
Copy-Item $app $bridgeDir -Recurse
Copy-Item (Join-Path $bridgeDir 'Rigwise.exe') (Join-Path $bridgeDir 'PCOptimizer.exe')
$bridge = Join-Path $out 'PCOptimizer-win-x64.zip'
if (Test-Path $bridge) { Remove-Item $bridge -Force }
Compress-Archive -Path $bridgeDir -DestinationPath $bridge
$version = (Get-Item (Join-Path $app 'Rigwise.exe')).VersionInfo.ProductVersion -replace '\+.*$', ''
Write-Host "Versão $version -> $zip ($([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB)"

if ($Release) {
    # as versões vão para um repositório público à parte; o código fica no privado
    $notes = Join-Path $out 'notas.md'
    $log = Get-Content (Join-Path $root 'CHANGELOG.md') -Raw -Encoding UTF8
    $m = [regex]::Match($log, "(?ms)^## $([regex]::Escape($version))\b[^\r\n]*\r?\n(.*?)(?=^## |\z)")
    [IO.File]::WriteAllText($notes, $(if ($m.Success) { $m.Groups[1].Value.Trim() } else { "Rigwise $version" })) # sem BOM
    gh release create "v$version" $zip $bridge --repo DinisIvanetsD/rigwise --title "Rigwise $version" --notes-file $notes
    if ($LASTEXITCODE -ne 0) { throw 'Não foi possível criar a Release.' }
}
