#Requires -RunAsAdministrator
<#
.SYNOPSIS
  Testa a recuperação de ficheiros apagados num disco verdadeiro, sem tocar nos teus discos.

.DESCRIPTION
  Cria um disco virtual (VHD) temporário, formata-o, escreve ficheiros com conteúdo aleatório, apaga-os e corre
  "recover" da linha de comandos do Rigwise. Depois compara os ficheiros recuperados com os originais (SHA-256).
  No fim apaga o disco virtual. Só o VHD é alterado.

  Corre numa janela do PowerShell aberta como administrador:
      .\build\Test-Recovery.ps1                  # NTFS
      .\build\Test-Recovery.ps1 -FileSystem exFAT
      .\build\Test-Recovery.ps1 -FileSystem FAT32

  Nota: se o Windows enviar TRIM ao VHD, os dados apagados desaparecem e os testes falham sem ser culpa da app.
#>
param(
    [ValidateSet('NTFS', 'FAT32', 'exFAT')][string]$FileSystem = 'NTFS',
    # por omissão o TRIM fica desligado durante o teste (e é reposto no fim), senão o Windows limpa os dados apagados do VHD
    [switch]$KeepTrim,
    # mostra o que a app vê em cada pasta do disco (para diagnosticar)
    [switch]$Trace
)

$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot -Parent
$work = Join-Path $env:TEMP ("rigwise-rectest-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
$vhd = Join-Path $work 'disco.vhd'
$out = Join-Path $work 'recuperados'
New-Item -ItemType Directory -Path $work, $out | Out-Null

$letter = [string](68..90 | ForEach-Object { [char]$_ } | Where-Object { -not (Test-Path "$($_):\") } | Select-Object -Last 1)
if (-not $letter) { throw 'Não há letras de disco livres.' }
$sizeMb = if ($FileSystem -eq 'FAT32') { 512 } else { 128 }

function Invoke-DiskPart([string]$script) {
    $file = Join-Path $work ('dp-' + [guid]::NewGuid().ToString('N').Substring(0, 6) + '.txt')
    Set-Content -Path $file -Value $script -Encoding ascii
    $result = diskpart /s $file
    if ($LASTEXITCODE -ne 0) { throw "diskpart falhou:`n$($result -join "`n")" }
}

$attached = $false
$trimBefore = $null
if (-not $KeepTrim) {
    $m = [regex]::Match((fsutil behavior query DisableDeleteNotify | Out-String), 'NTFS\s+DisableDeleteNotify\s*=\s*(\d)')
    if ($m.Success) {
        $trimBefore = $m.Groups[1].Value
        fsutil behavior set DisableDeleteNotify NTFS 1 | Out-Null
        Write-Host 'TRIM desligado durante o teste (volta ao valor original no fim).'
    }
}
try {
    Write-Host "A criar disco virtual $FileSystem de $sizeMb MB em $($letter): ..."
    Invoke-DiskPart @"
create vdisk file="$vhd" maximum=$sizeMb type=fixed
select vdisk file="$vhd"
attach vdisk
create partition primary
format fs=$FileSystem quick label=RWTEST
assign letter=$letter
"@
    $attached = $true

    # ficheiros de teste: conteúdo aleatório, um deles pequeno (cabe dentro do registo da MFT no NTFS)
    $files = @{
        'pequeno.txt'                 = 300
        'foto.jpg'                    = 400KB
        'relatorio.pdf'               = 3MB
        'video.mp4'                   = 20MB
        'pasta\interior\notas.txt'    = 50KB
    }
    $rng = [System.Random]::new(42)
    $hashes = @{}
    foreach ($rel in $files.Keys) {
        $path = Join-Path "$($letter):\" $rel
        $dir = Split-Path $path
        if ($dir.TrimEnd('\').Length -gt 2) { New-Item -ItemType Directory -Force -Path $dir | Out-Null } # a raiz (Z:\) já existe
        $bytes = New-Object byte[] $files[$rel]
        $rng.NextBytes($bytes)
        [IO.File]::WriteAllBytes($path, $bytes)
        $hashes[(Split-Path $rel -Leaf)] = (Get-FileHash $path -Algorithm SHA256).Hash
    }
    # o Windows guarda o que escreves em cache e descarta-o se apagares o ficheiro antes de o gravar no disco:
    # sem isto o disco fica a zeros e não há nada para recuperar
    Write-VolumeCache -DriveLetter $letter
    Start-Sleep -Seconds 3
    Write-Host 'Onde ficou o conteúdo (fsutil):'
    if ($FileSystem -eq 'NTFS') { fsutil file queryextents "$($letter):\foto.jpg" }
    foreach ($rel in $files.Keys) { Remove-Item -LiteralPath (Join-Path "$($letter):\" $rel) -Force }
    Remove-Item -LiteralPath "$($letter):\pasta" -Recurse -Force
    Write-Host 'Ficheiros apagados. A recuperar...'

    dotnet run --project (Join-Path $project 'src\PCOptimizer.Cli') --configuration Debug -- recover "$($letter):" --out $out --keep-folders --limit 50 $(if ($Trace) { '--trace' })
    if ($LASTEXITCODE -ne 0) { throw 'O comando recover falhou.' }

    # em FAT/exFAT a primeira letra do nome de um apagado perde-se (vira "_"), por isso compara-se pelo conteúdo (SHA-256), não pelo nome
    $recovered = @{}
    Get-ChildItem -Path $out -Recurse -File | ForEach-Object { $recovered[(Get-FileHash $_.FullName -Algorithm SHA256).Hash] = $_.FullName.Substring($out.Length) }
    $failed = 0
    foreach ($name in $hashes.Keys | Sort-Object) {
        if ($recovered.ContainsKey($hashes[$name])) { Write-Host "OK      $name  (recuperado como $($recovered[$hashes[$name]]))" -ForegroundColor Green }
        else { Write-Host "FALHOU  $name  (nao foi recuperado)" -ForegroundColor Red; $failed++ }
    }
    if ($failed -gt 0) { Write-Host "`n$failed de $($hashes.Count) falharam." -ForegroundColor Red; exit 1 }
    Write-Host "`nTodos os $($hashes.Count) ficheiros foram recuperados iguais aos originais." -ForegroundColor Green
}
finally {
    if ($null -ne $trimBefore) { fsutil behavior set DisableDeleteNotify NTFS $trimBefore | Out-Null }
    if ($attached) {
        try { Invoke-DiskPart "select vdisk file=`"$vhd`"`ndetach vdisk" } catch { Write-Warning "Não deu para desligar o disco virtual: $vhd" }
    }
    Start-Sleep -Seconds 1
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
