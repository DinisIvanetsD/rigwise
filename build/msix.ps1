# Gera o pacote MSIX para a Microsoft Store.
#   .\build\msix.ps1 -Name <Package/Identity/Name> -Publisher "CN=..."   -> publish\Rigwise-<versão>-x64.msix
# O nome e o publisher vêm do Partner Center (Produto › Identidade do produto). A Store assina o pacote.
# Para instalar no teu PC antes de enviar: -CertThumbprint <certificado de teste em CurrentUser\My com o mesmo CN>.
# Precisa do makeappx.exe: pacote NuGet Microsoft.Windows.SDK.BuildTools (ou o Windows SDK).
param(
    [string]$Name = 'Rigwise',
    [string]$Publisher = 'CN=Rigwise',
    [string]$CertThumbprint,
    [string]$SdkBin
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'publish'
$app = Join-Path $out 'msix-app'

if (-not $SdkBin) {
    $SdkBin = Get-ChildItem "$env:USERPROFILE\.nuget\packages\microsoft.windows.sdk.buildtools", 'C:\Program Files (x86)\Windows Kits\10\bin' `
        -Recurse -Filter makeappx.exe -ErrorAction SilentlyContinue | Where-Object FullName -match '\\x64\\' |
        Sort-Object FullName | Select-Object -Last 1 | ForEach-Object DirectoryName
}
if (-not $SdkBin) { throw 'Falta o makeappx.exe: instala o Windows SDK ou passa -SdkBin <pasta com makeappx.exe>.' }

dotnet test (Join-Path $root 'tests\PCOptimizer.Tests') -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Os testes falharam: não publico.' }

if (Test-Path $app) { Remove-Item $app -Recurse -Force }
dotnet publish (Join-Path $root 'src\PCOptimizer.App') -c Release -r win-x64 --self-contained true -o $app --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'O publish falhou.' }
Get-ChildItem $app -Recurse -Filter *.pdb | Remove-Item

# a Store quer 4 números (0.12.2.0); o último fica a 0, a Store usa-o
$version = (Get-Item (Join-Path $app 'PCOptimizer.exe')).VersionInfo.ProductVersion -replace '\+.*$', ''
(Get-Content (Join-Path $PSScriptRoot 'msix\AppxManifest.xml') -Raw).
    Replace('{VERSION}', "$version.0").Replace('{NAME}', $Name).Replace('{PUBLISHER}', [Security.SecurityElement]::Escape($Publisher)) |
    Set-Content (Join-Path $app 'AppxManifest.xml') -Encoding utf8

# ícones a partir do logótipo da app
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force (Join-Path $app 'Assets') | Out-Null
$logo = [Drawing.Image]::FromFile((Join-Path $root 'src\PCOptimizer.App\logo.png'))
try {
    foreach ($a in @{ Square44x44Logo = 44; Square150x150Logo = 150; StoreLogo = 50 }.GetEnumerator()) {
        $bmp = [Drawing.Bitmap]::new($a.Value, $a.Value)
        $g = [Drawing.Graphics]::FromImage($bmp)
        $g.InterpolationMode = 'HighQualityBicubic'
        $g.DrawImage($logo, 0, 0, $a.Value, $a.Value)
        $g.Dispose()
        $bmp.Save((Join-Path $app "Assets\$($a.Key).png"), [Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
    }
} finally { $logo.Dispose() }

$msix = Join-Path $out "Rigwise-$version-x64.msix"
& (Join-Path $SdkBin 'makeappx.exe') pack /o /d $app /p $msix | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'O makeappx falhou.' }
if ($CertThumbprint) {
    & (Join-Path $SdkBin 'signtool.exe') sign /fd SHA256 /sha1 $CertThumbprint $msix | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'O signtool falhou.' }
}
Write-Host "Versão $version -> $msix ($([math]::Round((Get-Item $msix).Length / 1MB, 1)) MB)"
