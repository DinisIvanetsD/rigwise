<#
.SYNOPSIS
  Corre tudo o que dá para verificar antes de publicar: traduções em falta e testes. Com -Disk (como administrador),
  testa também a recuperação de ficheiros em discos virtuais verdadeiros (NTFS, exFAT e FAT32).

.EXAMPLE
  .\build\Test-All.ps1
  .\build\Test-All.ps1 -Disk
#>
param([switch]$Disk)

$root = Split-Path -Parent $PSScriptRoot
$failed = [System.Collections.Generic.List[string]]::new()

function Step([string]$name, [scriptblock]$run) {
    Write-Host "`n== $name" -ForegroundColor Cyan
    $global:LASTEXITCODE = 0
    & $run
    if ($LASTEXITCODE -ne 0) { $failed.Add($name); Write-Host "FALHOU: $name" -ForegroundColor Red }
}

Step 'Traduções em falta' {
    $out = python (Join-Path $PSScriptRoot 'i18n.py') missing
    $out
    $global:LASTEXITCODE = if ("$out" -match '^0 sem') { 0 } else { 1 }
}
Step 'Testes' { dotnet test (Join-Path $root 'tests\PCOptimizer.Tests') --nologo -v q }

if ($Disk) {
    foreach ($fs in 'NTFS', 'exFAT', 'FAT32') {
        Step "Recuperação em $fs" { & (Join-Path $PSScriptRoot 'Test-Recovery.ps1') -FileSystem $fs }
    }
}

if ($failed.Count -gt 0) {
    Write-Host "`nFalharam: $($failed -join ', ')" -ForegroundColor Red
    exit 1
}
Write-Host "`nTudo certo." -ForegroundColor Green
