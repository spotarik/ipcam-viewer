# Встановлення переглядача камер для поточного користувача (права адміністратора не потрібні).
# Запускається з інсталятора CctvViewer-Setup.exe поруч із payload.zip.
# -Update: оновлення з самої програми — без запитань (помилки показуються), після встановлення програма запускається знову.
# -WaitPid: дочекатися, поки закриється стара програма.
param([switch]$Quiet, [switch]$Update, [int]$WaitPid = 0)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$title = 'Мої камери: встановлення'
function Show-Msg([string]$text, [string]$buttons = 'OK', [string]$icon = 'Information') {
    if ($Quiet -or ($Update -and $buttons -ne 'OK')) { return 'Yes' }
    return [System.Windows.Forms.MessageBox]::Show($text, $title, $buttons, $icon).ToString()
}

try {
    $src = Split-Path -Parent $MyInvocation.MyCommand.Path
    $dest = Join-Path $env:LOCALAPPDATA 'Programs\CctvViewer'
    $exe = Join-Path $dest 'CctvViewer.exe'

    if (-not [Environment]::Is64BitOperatingSystem) { Show-Msg 'Потрібна 64-бітна Windows 10 або 11.' 'OK' 'Error' | Out-Null; exit 1 }
    $net = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -ErrorAction SilentlyContinue
    if (-not $net -or $net.Release -lt 378389) { Show-Msg 'Потрібен .NET Framework 4.5 або новіший (є у Windows 10 і 11).' 'OK' 'Error' | Out-Null; exit 1 }

    if ((Show-Msg "Встановити програму «Мої камери» в`n$dest ?" 'YesNo' 'Question') -ne 'Yes') { exit 0 }

    if ($WaitPid -gt 0) { try { Wait-Process -Id $WaitPid -Timeout 60 -ErrorAction Stop } catch { } }

    # Програма, запущена зі старої версії, тримає файли.
    $running = Get-Process CctvViewer -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path -like "$dest*" }
    if ($running) {
        if ((Show-Msg 'Програма «Мої камери» зараз відкрита. Закрити її, щоб оновити?' 'YesNo' 'Question') -ne 'Yes') { exit 0 }
        $running | ForEach-Object { $_.CloseMainWindow() | Out-Null }
        Start-Sleep -Seconds 3
        Get-Process CctvViewer -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dest*" } | Stop-Process -Force
        Start-Sleep -Seconds 1
    }

    New-Item -ItemType Directory -Force $dest | Out-Null
    # Стара бібліотека VLC видаляється цілком, cameras.ini (налаштування камер) лишається.
    if (Test-Path (Join-Path $dest 'vlc')) { Remove-Item -Recurse -Force (Join-Path $dest 'vlc') }
    Expand-Archive -Path (Join-Path $src 'payload.zip') -DestinationPath $dest -Force
    Copy-Item (Join-Path $src 'uninstall.ps1') $dest -Force

    # Ярлики в меню «Пуск» і на робочому столі.
    $shell = New-Object -ComObject WScript.Shell
    # Ярлики попередніх версій звалися «Камери».
    foreach ($old in @((Join-Path ([Environment]::GetFolderPath('Programs')) 'Камери.lnk'), (Join-Path ([Environment]::GetFolderPath('Desktop')) 'Камери.lnk'))) { if (Test-Path $old) { Remove-Item -Force $old } }
    $links = @((Join-Path ([Environment]::GetFolderPath('Programs')) 'Мої камери.lnk'), (Join-Path ([Environment]::GetFolderPath('Desktop')) 'Мої камери.lnk'))
    foreach ($l in $links) {
        $s = $shell.CreateShortcut($l)
        $s.TargetPath = $exe; $s.WorkingDirectory = $dest; $s.IconLocation = "$exe,0"; $s.Description = 'Перегляд камер відеоспостереження'
        $s.Save()
    }

    # Запис у «Програми та компоненти» для видалення.
    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\CctvViewer'
    New-Item -Force $key | Out-Null
    $version = (Get-Content (Join-Path $src 'version.txt') -ErrorAction SilentlyContinue | Select-Object -First 1)
    $size = [int]((Get-ChildItem $dest -Recurse -File | Measure-Object Length -Sum).Sum / 1KB)
    $ps = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $values = @{
        DisplayName = 'Мої камери (CctvViewer)'; DisplayIcon = "$exe,0"; DisplayVersion = "$version"; Publisher = 'CctvViewer'
        InstallLocation = $dest; UninstallString = "`"$ps`" -NoProfile -ExecutionPolicy Bypass -File `"$dest\uninstall.ps1`""
    }
    foreach ($k in $values.Keys) { Set-ItemProperty $key -Name $k -Value $values[$k] }
    Set-ItemProperty $key -Name EstimatedSize -Value $size -Type DWord
    Set-ItemProperty $key -Name NoModify -Value 1 -Type DWord
    Set-ItemProperty $key -Name NoRepair -Value 1 -Type DWord

    if ($Update) { Start-Process $exe -WorkingDirectory $dest; exit 0 }
    if ((Show-Msg "Готово. Ярлик «Мої камери» є на робочому столі та в меню «Пуск».`n`nПершого запуску відкриється вікно налаштувань: додайте камери кнопкою «Діапазон…» або «Додати».`n`nЗапустити зараз?" 'YesNo' 'Information') -eq 'Yes' -and -not $Quiet) {
        Start-Process $exe -WorkingDirectory $dest
    }
    exit 0
}
catch {
    Show-Msg ("Не вдалося встановити:`n" + $_.Exception.Message) 'OK' 'Error' | Out-Null
    exit 1
}
