#requires -Version 5.1
<#
  assemble.ps1 - собирает дерево репозитория из рабочих копий. Всё AS IS.

  Ничего не переименовывается: проекты, строки, ассеты и графика остаются такими,
  какими собраны. Скрипт делает только то, без чего репозиторий не соберётся сам по себе:

    1) копирует проекты из _stage в src/;
    2) раскладывает ассеты в assets/ (кассета, иконки, данные DSP) - вместо того чтобы
       лазить в ../_out и ../vendor/etc за пределами репозитория;
    3) правит пути к ресурсам в csproj на assets/ репозитория;
    4) кладёт документацию и скриншоты.

  Запуск:  powershell -ExecutionPolicy Bypass -File tools\assemble.ps1
#>
[CmdletBinding()]
param(
    [string]$Root  = 'D:\aiWorkFolder\WinDev\WALKMAN',
    [string]$Stage = 'D:\aiWorkFolder\WinDev\WALKMAN\_stage'
)

$ErrorActionPreference = 'Stop'
function Say($m) { Write-Host "  $m" }
$Utf8 = New-Object System.Text.UTF8Encoding($false)

$nwA100  = 'D:\aiWorkFolder\UIQuartz\sefw\nw_a100'
$portSrc = Join-Path $nwA100 'port'

# --- 1. исходники ------------------------------------------------------------
Write-Host '1/4 исходники -> src/'
$src = Join-Path $Root 'src'
if (Test-Path $src) { Remove-Item $src -Recurse -Force }
New-Item -ItemType Directory -Path $src -Force | Out-Null

$copies = @(
    @{ From = Join-Path $Stage 'pc\Walkman.Core';                To = 'Walkman.Core' },
    @{ From = Join-Path $Stage 'pc\Walkman.Core.SelfTest';       To = 'Walkman.Core.SelfTest' },
    @{ From = Join-Path $Stage 'pc\Walkman.Player.Win';          To = 'Walkman.Player.Win' },
    @{ From = Join-Path $Stage 'pc\Walkman.Tools';               To = 'Walkman.Tools' },
    @{ From = Join-Path $Stage 'android\Walkman.Player.Android'; To = 'Walkman.Player.Android' }
)
foreach ($c in $copies) {
    if (-not (Test-Path $c.From)) { throw ('нет исходников: ' + $c.From) }
    & robocopy $c.From (Join-Path $src $c.To) /E /NFL /NDL /NJH /NJS /XD obj bin .vs /XF '*.user' | Out-Null
    if ($LASTEXITCODE -ge 8) { throw ('robocopy failed: ' + $c.From) }
    Say $c.To
}
# демо-трек (11 МБ) нужен только отладке
Get-ChildItem $src -Recurse -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -eq 'demo.wav' -or $_.Extension -eq '.log' } |
    Remove-Item -Force -ErrorAction SilentlyContinue

# --- 2. ассеты ---------------------------------------------------------------
Write-Host '2/4 ассеты -> assets/'
$assets = Join-Path $Root 'assets'
if (Test-Path $assets) { Remove-Item $assets -Recurse -Force }
foreach ($sub in @('cassette\pictures', 'cassette\reels\chf', 'cassette\reels\metal_master',
                   'cassette\reels\other', 'firmware', 'ui', 'app')) {
    New-Item -ItemType Directory -Path (Join-Path $assets $sub) -Force | Out-Null
}

# кассета: 9 корпусов + 3 набора катушек по 57 кадров
& robocopy (Join-Path $nwA100 '_out\cassette\pictures') (Join-Path $assets 'cassette\pictures') /E /NFL /NDL /NJH /NJS | Out-Null
foreach ($style in @('chf', 'metal_master', 'other')) {
    & robocopy (Join-Path $nwA100 ('_out\cassette\reels\' + $style)) (Join-Path $assets ('cassette\reels\' + $style)) /E /NFL /NDL /NJH /NJS | Out-Null
}
Say ('кассета: {0} корпусов, {1} кадров катушек' -f `
     (Get-ChildItem (Join-Path $assets 'cassette\pictures') -File).Count, `
     (Get-ChildItem (Join-Path $assets 'cassette\reels') -Recurse -File).Count)

# иконки экрана и иконка приложения - как есть, из проекта
& robocopy (Join-Path $Stage 'pc\Walkman.Player.Win\assets\ui') (Join-Path $assets 'ui') /E /NFL /NDL /NJH /NJS | Out-Null
& robocopy (Join-Path $Stage 'pc\Walkman.Player.Win\assets\app') (Join-Path $assets 'app') /E /NFL /NDL /NJH /NJS | Out-Null
Say ('иконки: {0} экранных + {1} приложения' -f `
     (Get-ChildItem (Join-Path $assets 'ui') -File).Count, (Get-ChildItem (Join-Path $assets 'app') -File).Count)

# данные для DSP: коэффициенты, модель, отклики (откуда они - см. NOTICE.md)
$vendor = Join-Path $nwA100 'vendor\etc'
$fw = Join-Path $assets 'firmware'
foreach ($f in @('DseeAi_ICX1293.bin', 'DseeAi_ICX1293.dcfg', 'vinylcoeff.csv')) {
    $p = Join-Path $vendor $f
    if (Test-Path $p) { Copy-Item $p $fw -Force } else { Write-Warning ('нет ' + $p) }
}
$vpt = Join-Path $nwA100 '_out\vpt\vpt_ir.bin'
if (Test-Path $vpt) { Copy-Item $vpt $fw -Force } else { Write-Warning ('нет ' + $vpt) }
Get-ChildItem (Join-Path $vendor 'ClearPhase_HP_NW510N_*.lps') -ErrorAction SilentlyContinue | ForEach-Object {
    Copy-Item $_.FullName $fw -Force
}
Say ('данные DSP: {0} файлов' -f (Get-ChildItem $fw -File).Count)

# --- 3. csproj: пути к ресурсам ---------------------------------------------
Write-Host '3/4 csproj -> assets/'
$pcProj = Join-Path $src 'Walkman.Player.Win\Walkman.Player.Win.csproj'
$t   = [System.IO.File]::ReadAllText($pcProj, [System.Text.Encoding]::UTF8)
$old = '$(MSBuildThisFileDirectory)..\..\..\'
$new = '$(MSBuildThisFileDirectory)..\..\assets\'
$t = $t.Replace($old + '_out\cassette\pictures\*.jpg',        $new + 'cassette\pictures\*.jpg')
$t = $t.Replace($old + '_out\cassette\reels\chf\*.jpg',       $new + 'cassette\reels\chf\*.jpg')
$t = $t.Replace($old + '_out\cassette\reels\metal_master\*.jpg', $new + 'cassette\reels\metal_master\*.jpg')
$t = $t.Replace($old + '_out\cassette\reels\other\*.jpg',     $new + 'cassette\reels\other\*.jpg')
$t = $t.Replace($old + '_out\vpt\vpt_ir.bin',                 $new + 'firmware\vpt_ir.bin')
$t = $t.Replace($old + 'vendor\etc\',                         $new + 'firmware\')
$ver = "<UICulture>ru-RU</UICulture>`r`n" +
       "    <!-- версия alpha-релиза: меняется здесь -->`r`n" +
       "    <Version>0.1.0</Version>`r`n" +
       "    <AssemblyVersion>0.1.0.1</AssemblyVersion>`r`n" +
       "    <FileVersion>0.1.0.1</FileVersion>`r`n" +
       "    <InformationalVersion>0.1.0-alpha.1</InformationalVersion>`r`n" +
       "    <Product>WALKMAN port</Product>"
$t = $t.Replace('<UICulture>ru-RU</UICulture>', $ver)
[System.IO.File]::WriteAllText($pcProj, $t, $Utf8)
Say 'Walkman.Player.Win.csproj: ресурсы из assets\, версия 0.1.0-alpha.1'

$stProj = Join-Path $src 'Walkman.Core.SelfTest\Walkman.Core.SelfTest.csproj'
if (Test-Path $stProj) {
    $t = [System.IO.File]::ReadAllText($stProj, [System.Text.Encoding]::UTF8)
    $t = $t.Replace('..\..\..\vendor\etc\', '..\..\assets\firmware\')
    [System.IO.File]::WriteAllText($stProj, $t, $Utf8)
    Say 'Walkman.Core.SelfTest.csproj: данные из assets\firmware'
}

# --- 4. документация и скриншоты --------------------------------------------
Write-Host '4/4 документация'
$docs = Join-Path $Root 'docs'
if (Test-Path $docs) { Remove-Item $docs -Recurse -Force }
New-Item -ItemType Directory -Path (Join-Path $docs 'screens') -Force | Out-Null
& robocopy (Join-Path $portSrc 'docs') $docs /E /NFL /NDL /NJH /NJS | Out-Null
Say ('технических документов: {0}' -f (Get-ChildItem $docs -File -Filter *.md).Count)

$screens = Join-Path $Root 'Screens'
if (Test-Path $screens) {
    Copy-Item (Join-Path $screens '*.jpg') (Join-Path $docs 'screens') -Force
    Say ('скриншотов: {0}' -f (Get-ChildItem (Join-Path $docs 'screens') -File).Count)
}

Write-Host 'готово. Проекты:'
Get-ChildItem $src -Directory | ForEach-Object { Say ('src\' + $_.Name) }
