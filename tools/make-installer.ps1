# Збирає інсталятор dist\CctvViewer-Setup.exe і переносну версію dist\CctvViewer-portable.zip.
# Усе вбудоване у Windows: csc.exe (build.cmd), PowerShell, IExpress. Бібліотеки VLC беруться зі встановленого VLC 3.x (64-біт).
# cameras.ini (з паролями) у комплект не потрапляє.
param([string]$Version = '', [string]$Vlc = 'C:\Program Files\VideoLAN\VLC', [switch]$NoBuild)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
# Номер версії — один на Windows і Mac: AppInfo.Version у src\Updater.cs.
if (-not $Version) { $Version = [regex]::Match((Get-Content (Join-Path $root 'src\Updater.cs') -Raw -Encoding UTF8), 'Version = "([^"]+)"').Groups[1].Value }
if (-not $Version) { throw 'не знайдено AppInfo.Version у src\Updater.cs' }
$dist = Join-Path $root 'dist'
$stage = Join-Path $dist 'stage'
$app = Join-Path $stage 'app'

if (-not $NoBuild) { & cmd /c "`"$root\build.cmd`"" }
if (-not $NoBuild -and $LASTEXITCODE -ne 0) { throw 'build.cmd завершився з помилкою' }
if (-not (Test-Path "$Vlc\libvlc.dll")) { throw "Не знайдено VLC у $Vlc" }

if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
New-Item -ItemType Directory -Force "$app\vlc\plugins" | Out-Null
Copy-Item "$root\bin\CctvViewer.exe" $app
Copy-Item "$root\README.md" "$app\README.md"
Copy-Item "$Vlc\libvlc.dll", "$Vlc\libvlccore.dll" "$app\vlc"
Copy-Item "$Vlc\COPYING.txt" "$app\vlc\LICENSE-VLC.txt"   # VLC/libvlc розповсюджується за LGPL/GPL, ліцензія йде разом з бібліотеками

# Модулі VLC, які програмі не потрібні (інтерфейси, візуалізації), не беремо. stream_out, mux і access_output потрібні для запису.
$skip = 'gui', 'visualization', 'video_splitter', 'services_discovery', 'control', 'lua', 'meta_engine'
Get-ChildItem "$Vlc\plugins" -Directory | Where-Object { $skip -notcontains $_.Name } | ForEach-Object { Copy-Item $_.FullName "$app\vlc\plugins" -Recurse }
# Кеш модулів, щоб VLC не сканував їх під час кожного запуску.
& "$Vlc\vlc-cache-gen.exe" "$app\vlc\plugins"

Compress-Archive -Path "$app\*" -DestinationPath "$stage\payload.zip" -CompressionLevel Optimal
Copy-Item "$stage\payload.zip" "$dist\CctvViewer-portable.zip" -Force

# Скрипти з кирилицею: PowerShell 5.1 читає UTF-8 лише з BOM.
$utf8bom = New-Object System.Text.UTF8Encoding $true
foreach ($f in 'install.ps1', 'uninstall.ps1') {
    [IO.File]::WriteAllText("$stage\$f", [IO.File]::ReadAllText("$root\installer\$f"), $utf8bom)
}
Set-Content "$stage\version.txt" $Version -Encoding ASCII
Set-Content "$stage\install.cmd" '@"%WINDIR%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1"' -Encoding ASCII
$files = 'payload.zip', 'install.ps1', 'uninstall.ps1', 'install.cmd', 'version.txt'
# IExpress не працює зі шляхами, де є крапки в назвах папок (як my.projects), тому пакуємо в тимчасовій папці.
$work = Join-Path $env:TEMP 'cctv-installer'
if (Test-Path $work) { Remove-Item -Recurse -Force $work }
New-Item -ItemType Directory -Force $work | Out-Null
foreach ($f in $files) { Copy-Item "$stage\$f" $work }
$target = "$work\CctvViewer-Setup.exe"
$sed = @"
[Version]
Class=IEXPRESS
SEDVersion=3
[Options]
PackagePurpose=InstallApp
ShowInstallProgramWindow=1
HideExtractAnimation=0
UseLongFileName=1
InsideCompressed=0
CAB_FixedSize=0
CAB_ResvCodeSigning=0
RebootMode=N
InstallPrompt=%InstallPrompt%
DisplayLicense=%DisplayLicense%
FinishMessage=%FinishMessage%
TargetName=%TargetName%
FriendlyName=%FriendlyName%
AppLaunched=%AppLaunched%
PostInstallCmd=%PostInstallCmd%
AdminQuietInstCmd=%AdminQuietInstCmd%
UserQuietInstCmd=%UserQuietInstCmd%
SourceFiles=SourceFiles
[Strings]
InstallPrompt=
DisplayLicense=
FinishMessage=
TargetName=$target
FriendlyName=CctvViewer $Version
AppLaunched=cmd /c install.cmd
PostInstallCmd=<None>
AdminQuietInstCmd=
UserQuietInstCmd=
$((0..($files.Count - 1) | ForEach-Object { "FILE$_=`"$($files[$_])`"" }) -join "`r`n")
[SourceFiles]
SourceFiles0=$work\
[SourceFiles0]
$((0..($files.Count - 1) | ForEach-Object { "%FILE$_%=" }) -join "`r`n")
"@
Set-Content "$work\setup.sed" $sed -Encoding ASCII
# /Q без вікон; шлях без лапок, з лапками IExpress не відкриває файл.
Start-Process "$env:WINDIR\System32\iexpress.exe" -ArgumentList '/N', '/Q', "$work\setup.sed" -Wait -WindowStyle Hidden
if (-not (Test-Path $target)) { throw 'IExpress не створив інсталятор' }
Copy-Item $target "$dist\CctvViewer-Setup.exe" -Force
Remove-Item -Recurse -Force $work
"OK: $dist\CctvViewer-Setup.exe ({0:N1} MB)" -f ((Get-Item "$dist\CctvViewer-Setup.exe").Length / 1MB)
"OK: $dist\CctvViewer-portable.zip"
