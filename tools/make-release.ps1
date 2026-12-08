#requires -Version 5.1
<#
  make-release.ps1 - собирает Windows-релиз в Build/.

  Результат: Build\WALKMAN-<версия>-win-x64.zip
    внутри один самодостаточный WalkmanPlayer.exe + README/NOTICE/LICENSE.

  Публикация self-contained: машине нужны runtime-паки win-x64 для .NET 8 в кэше NuGet
  (они приходят с SDK или после первого restore). В NuGet.config список источников
  очищен - сборка идёт офлайн и падает громко, если чего-то не хватает.

  Запуск:  powershell -ExecutionPolicy Bypass -File tools\make-release.ps1
#>
[CmdletBinding()]
param(
    [string]$Root       = 'D:\aiWorkFolder\WinDev\WALKMAN',
    [string]$Version    = '0.1.0-alpha.1',
    [string]$RuntimeVer = '8.0.22'
)

$ErrorActionPreference = 'Stop'
function Say($m) { Write-Host "  $m" }

$Root     = (Resolve-Path $Root).Path
$publish  = Join-Path $Root '_stage\publish\win-x64'
$buildDir = Join-Path $Root 'Build'
$zipPath  = Join-Path $buildDir ("WALKMAN-$Version-win-x64.zip")

if (-not (Test-Path $buildDir)) { New-Item -ItemType Directory -Path $buildDir -Force | Out-Null }
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }

$env:MSBUILDDISABLENODEREUSE = '1'
$env:DOTNET_CLI_USE_MSBUILD_SERVER = '0'

Write-Host "1/3 publish $Version (self-contained, один файл)"
& dotnet publish (Join-Path $Root 'src\Walkman.Player.Win\Walkman.Player.Win.csproj') `
    -c Release -r win-x64 --self-contained true -m:1 -nodeReuse:false `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:NuGetAudit=false `
    -p:RuntimeFrameworkVersion=$RuntimeVer -o $publish
if ($LASTEXITCODE -ne 0) { throw "publish failed ($LASTEXITCODE)" }
Say (((Get-Item (Join-Path $publish 'WalkmanPlayer.exe')).Length / 1MB).ToString('0.0') + ' MB exe')

Write-Host '2/3 документация рядом с exe'
foreach ($f in @('README.md', 'README.ru.md', 'README.kk.md', 'NOTICE.md', 'LICENSE')) {
    $s = Join-Path $Root $f
    if (Test-Path $s) { Copy-Item $s $publish -Force }
}

Write-Host "3/3 zip -> Build\WALKMAN-$Version-win-x64.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($publish, $zipPath,
    [System.IO.Compression.CompressionLevel]::Optimal, $true)
Say (((Get-Item $zipPath).Length / 1MB).ToString('0.0') + ' MB')
