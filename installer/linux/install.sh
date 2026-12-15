#!/bin/bash
# Встановлення програми «Мої камери» для поточного користувача (права адміністратора не потрібні,
# лише для встановлення VLC, якщо його ще немає).
#   bash install.sh             — встановити
#   bash install.sh --update PID — оновлення з самої програми: дочекатися її виходу, замінити файли, запустити знову
set -e
UPDATE=0; WAITPID=""
if [ "$1" = "--update" ]; then UPDATE=1; WAITPID="$2"; fi

SRC="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DATA="${XDG_DATA_HOME:-$HOME/.local/share}"
DEST="$DATA/CctvViewer"
BIN="$HOME/.local/bin"
APPS="$DATA/applications"
ICONS="$DATA/icons/hicolor/256x256/apps"

have_vlc() {
    ldconfig -p 2>/dev/null | grep -q 'libvlc\.so\.5' && return 0
    for d in /usr/lib/x86_64-linux-gnu /usr/lib/aarch64-linux-gnu /usr/lib64 /usr/lib /usr/local/lib; do
        [ -e "$d/libvlc.so.5" ] && return 0
    done
    return 1
}

if [ $UPDATE = 0 ] && ! have_vlc; then
    echo "Для відео програмі потрібен VLC (бібліотека libvlc), його ще не встановлено."
    CMD=""
    if command -v apt-get >/dev/null; then CMD="sudo apt-get install -y vlc"
    elif command -v dnf >/dev/null; then CMD="sudo dnf install -y vlc"
    elif command -v pacman >/dev/null; then CMD="sudo pacman -S --needed vlc"
    elif command -v zypper >/dev/null; then CMD="sudo zypper install -y vlc"
    fi
    if [ -n "$CMD" ]; then
        read -r -p "Встановити VLC зараз командою «$CMD»? [Т/н] " a
        case "$a" in [nNнН]*) echo "Пропущено. Встановіть VLC пізніше, інакше програма не покаже відео.";; *) $CMD || echo "VLC не встановився. Встановіть його вручну: $CMD";; esac
        command -v dnf >/dev/null && ! have_vlc && echo "У Fedora VLC є в репозиторії RPM Fusion: https://rpmfusion.org/Configuration"
    else
        echo "Встановіть VLC з пакетів вашого дистрибутива (не Snap і не Flatpak) і запустіть програму."
    fi
fi

if [ -n "$WAITPID" ]; then
    for i in $(seq 1 120); do kill -0 "$WAITPID" 2>/dev/null || break; sleep 0.5; done
fi

mkdir -p "$DEST" "$BIN" "$APPS" "$ICONS"
rm -rf "$DEST/app.new"
cp -a "$SRC/app" "$DEST/app.new"
rm -rf "$DEST/app"
mv "$DEST/app.new" "$DEST/app"
chmod +x "$DEST/app/CctvViewer"
cp "$SRC/uninstall.sh" "$DEST/uninstall.sh"; chmod +x "$DEST/uninstall.sh"
cp "$SRC/cctv-viewer.png" "$ICONS/cctv-viewer.png"
ln -sf "$DEST/app/CctvViewer" "$BIN/cctv-viewer"

cat > "$APPS/cctv-viewer.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Мої камери
GenericName=Відеоспостереження
Comment=Перегляд IP-камер відеоспостереження
Exec="$DEST/app/CctvViewer"
Icon=cctv-viewer
Terminal=false
Categories=AudioVideo;Video;Player;
StartupWMClass=CctvViewer
EOF
command -v update-desktop-database >/dev/null && update-desktop-database "$APPS" 2>/dev/null || true
command -v gtk-update-icon-cache >/dev/null && gtk-update-icon-cache -q "$DATA/icons/hicolor" 2>/dev/null || true

if [ $UPDATE = 1 ]; then
    (cd "$HOME" && setsid "$DEST/app/CctvViewer" >/dev/null 2>&1 < /dev/null &)
    exit 0
fi

echo
echo "Готово. «Мої камери» є в меню програм; з терміналу: cctv-viewer"
echo "Налаштування камер: ~/.config/CctvViewer. Видалити: bash \"$DEST/uninstall.sh\""
read -r -p "Запустити зараз? [Т/н] " a
case "$a" in [nNнН]*) ;; *) (cd "$HOME" && setsid "$DEST/app/CctvViewer" >/dev/null 2>&1 < /dev/null &) ;; esac