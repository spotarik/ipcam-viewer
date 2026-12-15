# Видалення переглядача камер (запускається з «Програми та компоненти»).
Add-Type -AssemblyName System.Windows.Forms
$title = 'Мої камери: видалення'
$dest = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $env:TEMP

if ([System.Windows.Forms.MessageBox]::Show("Видалити програму «Мої камери»?", $title, 'YesNo', 'Question') -ne 'Yes') { exit 0 }
$keep = [System.Windows.Forms.MessageBox]::Show("Залишити налаштування камер (cameras.ini) на випадок повторного встановлення?", $title, 'YesNo', 'Question') -eq 'Yes'

Get-Process CctvViewer -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dest*" } | Stop-Process -Force
Start-Sleep -Seconds 1

foreach ($l in @('Мої камери.lnk', 'Камери.lnk' | ForEach-Object { (Join-Path ([Environment]::GetFolderPath('Programs')) $_), (Join-Path ([Environment]::GetFolderPath('Desktop')) $_) })) {
    if (Test-Path $l) { Remove-Item -Force $l }
}
Remove-Item -Force -Recurse 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\CctvViewer' -ErrorAction SilentlyContinue

Get-ChildItem $dest -Force | Where-Object { -not ($keep -and $_.Name -eq 'cameras.ini') } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
if (-not $keep) { Remove-Item -Force -Recurse $dest -ErrorAction SilentlyContinue }

[System.Windows.Forms.MessageBox]::Show("Програму видалено." + $(if ($keep) { "`nНалаштування камер лишилися в $dest" } else { "" }), $title) | Out-Null
