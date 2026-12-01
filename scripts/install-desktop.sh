#!/usr/bin/env bash
set -euo pipefail
root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)
if [[ $root == *'\'* || $root == *'"'* || $root == *'$'* || $root == *'`'* || $root == *'%'* || $root == *$'\n'* || $root == *$'\r'* ]]; then
    printf '%s\n' "Move RAMCA to a normal user-owned directory before installing its shortcut." >&2
    exit 1
fi
if [[ $(id -u) == 0 || ! -x $root/launch.sh ]]; then
    printf '%s\n' "Run as your desktop user from the complete extracted RAMCA folder." >&2
    exit 1
fi
command -v konsole >/dev/null || { echo "Konsole is required for this KDE shortcut." >&2; exit 1; }
if [[ $# -gt 1 ]]; then echo "Usage: $0 [icon.png]" >&2; exit 2; fi
if [[ $# -eq 1 ]]; then
    [[ -f $1 ]] || { echo "Icon file not found: $1" >&2; exit 1; }
    if [[ ! $1 -ef $root/ramca.png ]]; then install -m 0644 -- "$1" "$root/ramca.png"; fi
fi
icon=utilities-terminal
if [[ -f $root/ramca.png ]]; then icon="$root/ramca.png"; fi
apps="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
desktop=$(xdg-user-dir DESKTOP 2>/dev/null || printf '%s/Desktop\n' "$HOME")
if [[ -z $desktop || $desktop == "$HOME" ]]; then desktop="$HOME/Desktop"; fi
mkdir -p -- "$apps" "$desktop"
temp=$(mktemp -- "$apps/.ramca-XXXXXX")
trap 'rm -f -- "$temp"' EXIT
cat > "$temp" <<EOF
[Desktop Entry]
Type=Application
Name=RAMCA
Comment=Portable AI coding workbench
Exec=konsole --separate --hide-menubar --hide-tabbar -p tabtitle=RAMCA -e "$root/launch.sh"
Path=$root
Terminal=false
Icon=$icon
Categories=Development;Utility;
EOF
chmod 0644 "$temp"
mv -f -- "$temp" "$apps/ramca.desktop"
install -m 0755 -- "$apps/ramca.desktop" "$desktop/RAMCA.desktop"
printf '%s\n' "Installed $apps/ramca.desktop" "Installed $desktop/RAMCA.desktop"
