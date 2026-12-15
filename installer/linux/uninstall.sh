#!/bin/bash
# Видалення програми «Мої камери». Налаштування камер (~/.config/CctvViewer) можна залишити.
DATA="${XDG_DATA_HOME:-$HOME/.local/share}"
CONF="${XDG_CONFIG_HOME:-$HOME/.config}/CctvViewer"
read -r -p "Видалити програму «Мої камери»? [т/Н] " a
case "$a" in [yYтТ]*) ;; *) exit 0;; esac
pkill -f "$DATA/CctvViewer/app/CctvViewer" 2>/dev/null
rm -f "$HOME/.local/bin/cctv-viewer" "$DATA/applications/cctv-viewer.desktop" "$DATA/icons/hicolor/256x256/apps/cctv-viewer.png"
rm -rf "$DATA/CctvViewer"
read -r -p "Залишити налаштування камер ($CONF) на випадок повторного встановлення? [Т/н] " a
case "$a" in [nNнН]*) rm -rf "$CONF"; echo "Налаштування видалено.";; esac
echo "Програму видалено. Записи й знімки лишилися в ~/Videos/CctvViewer і ~/Pictures/CctvViewer."