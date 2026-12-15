# Збірка «Мої камери.app» для macOS (Apple Silicon) з Windows і zip-архів для перенесення на Mac.
# Пароль і cameras.ini в архів не потрапляють: у Mac налаштування лежать у ~/Library/Application Support/CctvViewer.
param([string]$Rid = 'osx-arm64', [switch]$NoBuild)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$dotnet = Join-Path $root '.dotnet\dotnet.exe'
$pub = Join-Path $root "dist\mac\publish-$Rid"
$app = Join-Path $root 'dist\mac\Мої камери.app'
# Номер версії — один на Windows і Mac: AppInfo.Version у src\Updater.cs.
$ver = [regex]::Match((Get-Content (Join-Path $root 'src\Updater.cs') -Raw -Encoding UTF8), 'Version = "([^"]+)"').Groups[1].Value
if (-not $ver) { throw 'не знайдено AppInfo.Version у src\Updater.cs' }
$zip = Join-Path $root "dist\CctvViewer-$ver-mac-$($Rid -replace 'osx-','').zip"

if (-not $NoBuild) {
    if (Test-Path $pub) { Remove-Item $pub -Recurse -Force }
    & $dotnet publish (Join-Path $root 'app\CctvViewer.App.csproj') -c Release -r $Rid --self-contained true -o $pub -nologo -v q -p:Version=$ver
    if ($LASTEXITCODE -ne 0) { throw 'publish failed' }
}
if (Get-ChildItem $pub -Recurse -Filter 'cameras.ini') { throw 'cameras.ini у збірці — не пакую' }

if (Test-Path $app) { Remove-Item $app -Recurse -Force }
$macos = Join-Path $app 'Contents\MacOS'; $res = Join-Path $app 'Contents\Resources'
New-Item -ItemType Directory -Force $macos, $res | Out-Null
Copy-Item (Join-Path $pub '*') $macos -Recurse
Get-ChildItem $macos -Recurse -Filter '*.pdb' | Remove-Item -Force

# Значок: найбільше зображення з app.ico -> PNG 128/256/512 усередині .icns.
Add-Type -AssemblyName System.Drawing
# Найбільший запис ICO (256×256 зазвичай записано як PNG).
$ib = [IO.File]::ReadAllBytes((Join-Path $root 'src\app.ico'))
$best = -1; $bestW = 0
for ($k = 0; $k -lt [BitConverter]::ToUInt16($ib, 4); $k++) { $w = $ib[6 + 16 * $k]; if ($w -eq 0) { $w = 256 }; if ($w -gt $bestW) { $bestW = $w; $best = $k } }
$len = [BitConverter]::ToInt32($ib, 6 + 16 * $best + 8); $off = [BitConverter]::ToInt32($ib, 6 + 16 * $best + 12)
if ($ib[$off] -eq 0x89) { $src = [System.Drawing.Image]::FromStream((New-Object IO.MemoryStream(, $ib[$off..($off + $len - 1)]))) }
else { $src = (New-Object System.Drawing.Icon((Join-Path $root 'src\app.ico'), $bestW, $bestW)).ToBitmap() }
function Png([int]$s) {
    $b = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($b)
    $g.InterpolationMode = 'HighQualityBicubic'; $g.DrawImage($src, 0, 0, $s, $s); $g.Dispose()
    $ms = New-Object IO.MemoryStream; $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
    return ,$ms.ToArray()
}
function BE([int]$v) { $a = [BitConverter]::GetBytes($v); [Array]::Reverse($a); return ,$a }
$chunks = New-Object IO.MemoryStream
foreach ($p in @(@('ic07', 128), @('ic08', 256), @('ic09', 512))) {
    $data = Png $p[1]
    $t = [Text.Encoding]::ASCII.GetBytes($p[0]); $chunks.Write($t, 0, 4)
    $l = BE ($data.Length + 8); $chunks.Write($l, 0, 4); $chunks.Write($data, 0, $data.Length)
}
$body = $chunks.ToArray()
$icns = New-Object IO.MemoryStream
$icns.Write([Text.Encoding]::ASCII.GetBytes('icns'), 0, 4); $l = BE ($body.Length + 8); $icns.Write($l, 0, 4); $icns.Write($body, 0, $body.Length)
[IO.File]::WriteAllBytes((Join-Path $res 'app.icns'), $icns.ToArray())

$plist = @"
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>Мої камери</string>
  <key>CFBundleDisplayName</key><string>Мої камери</string>
  <key>CFBundleIdentifier</key><string>io.github.spotarik.ipcamviewer</string>
  <key>CFBundleExecutable</key><string>CctvViewer</string>
  <key>CFBundleIconFile</key><string>app.icns</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$ver</string>
  <key>CFBundleVersion</key><string>$ver</string>
  <key>CFBundleDevelopmentRegion</key><string>uk</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.utilities</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSLocalNetworkUsageDescription</key><string>Програма показує відео з камер у вашій локальній мережі.</string>
</dict>
</plist>
"@
[IO.File]::WriteAllText((Join-Path $app 'Contents\Info.plist'), $plist, (New-Object Text.UTF8Encoding $false))

# Zip з unix-правами (виконуваний файл і бібліотеки — 755), інакше macOS не запустить програму.
if (Test-Path $zip) { Remove-Item $zip -Force }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$fs = [IO.File]::Open($zip, 'CreateNew')
$za = New-Object IO.Compression.ZipArchive($fs, [IO.Compression.ZipArchiveMode]::Create, $false, [Text.Encoding]::UTF8)
$base = Split-Path $app -Parent
foreach ($f in Get-ChildItem $app -Recurse -File) {
    $rel = $f.FullName.Substring($base.Length + 1).Replace('\', '/')
    $e = $za.CreateEntry($rel, [IO.Compression.CompressionLevel]::Optimal)
    $exec = $f.Name -eq 'CctvViewer' -or $f.Extension -eq '.dylib'
    $mode = if ($exec) { 0x81ED } else { 0x81A4 } # 100755 / 100644
    $e.ExternalAttributes = $mode -shl 16
    $s = $e.Open(); $in = [IO.File]::OpenRead($f.FullName); $in.CopyTo($s); $in.Dispose(); $s.Dispose()
}
$za.Dispose(); $fs.Dispose()

# «Створено в Unix» у центральному каталозі, щоб macOS врахувала права файлів.
$b = [IO.File]::ReadAllBytes($zip)
for ($i = 0; $i -lt $b.Length - 46; $i++) {
    if ($b[$i] -eq 0x50 -and $b[$i + 1] -eq 0x4B -and $b[$i + 2] -eq 0x01 -and $b[$i + 3] -eq 0x02) {
        $b[$i + 5] = 3
        $n = [BitConverter]::ToUInt16($b, $i + 28) + [BitConverter]::ToUInt16($b, $i + 30) + [BitConverter]::ToUInt16($b, $i + 32)
        $i += 45 + $n
    }
}
[IO.File]::WriteAllBytes($zip, $b)
Write-Host "Готово: $zip ($([math]::Round((Get-Item $zip).Length / 1MB, 1)) МБ)"
