#!/usr/bin/env bash
set -euo pipefail
root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)
# Keep Desktop Entry Exec quoting simple and reject paths requiring nested escaping.
if [[ $root == *'\'* || $root == *'"'* || $root == *'
    printf '%s\n' 'Move RAMCA to a normal user-owned directory before installing its menu shortcut.' >&2
    exit 1
fi
if [[ $(id -u) == 0 || ! -x $root/launch.sh ]]; then
    printf '%s\n' 'Run as your desktop user from the complete extracted RAMCA folder.' >&2
    exit 1
fi
apps="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
mkdir -p -- "$apps"
temp=$(mktemp -- "$apps/.ramca-XXXXXX")
trap 'rm -f -- "$temp"' EXIT
cat > "$temp" <<EOF
[Desktop Entry]
Type=Application
Name=RAMCA
Comment=Portable AI coding workbench
Exec="$root/launch.sh"
Terminal=true
Icon=utilities-terminal
Categories=Development;Utility;
EOF
chmod 0644 "$temp"
mv -f -- "$temp" "$apps/ramca.desktop"
printf '%s\n' "Installed $apps/ramca.desktop"
* || $root == *'`'* || $root == *'%'* || $root == *
    printf '%s\n' 'Move RAMCA to a normal user-owned directory before installing its menu shortcut.' >&2
    exit 1
fi
if [[ $(id -u) == 0 || ! -x $root/launch.sh ]]; then
    printf '%s\n' 'Run as your desktop user from the complete extracted RAMCA folder.' >&2
    exit 1
fi
apps="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
mkdir -p -- "$apps"
temp=$(mktemp -- "$apps/.ramca-XXXXXX")
trap 'rm -f -- "$temp"' EXIT
cat > "$temp" <<EOF
[Desktop Entry]
Type=Application
Name=RAMCA
Comment=Portable AI coding workbench
Exec="$root/launch.sh"
Terminal=true
Icon=utilities-terminal
Categories=Development;Utility;
EOF
chmod 0644 "$temp"
mv -f -- "$temp" "$apps/ramca.desktop"
printf '%s\n' "Installed $apps/ramca.desktop"
\n'* || $root == *
    printf '%s\n' 'Move RAMCA to a normal user-owned directory before installing its menu shortcut.' >&2
    exit 1
fi
if [[ $(id -u) == 0 || ! -x $root/launch.sh ]]; then
    printf '%s\n' 'Run as your desktop user from the complete extracted RAMCA folder.' >&2
    exit 1
fi
apps="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
mkdir -p -- "$apps"
temp=$(mktemp -- "$apps/.ramca-XXXXXX")
trap 'rm -f -- "$temp"' EXIT
cat > "$temp" <<EOF
[Desktop Entry]
Type=Application
Name=RAMCA
Comment=Portable AI coding workbench
Exec="$root/launch.sh"
Terminal=true
Icon=utilities-terminal
Categories=Development;Utility;
EOF
chmod 0644 "$temp"
mv -f -- "$temp" "$apps/ramca.desktop"
printf '%s\n' "Installed $apps/ramca.desktop"
\r'* ]]; then
    printf '%s\n' 'Move RAMCA to a normal user-owned directory before installing its menu shortcut.' >&2
    exit 1
fi
if [[ $(id -u) == 0 || ! -x $root/launch.sh ]]; then
    printf '%s\n' 'Run as your desktop user from the complete extracted RAMCA folder.' >&2
    exit 1
fi
apps="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
mkdir -p -- "$apps"
temp=$(mktemp -- "$apps/.ramca-XXXXXX")
trap 'rm -f -- "$temp"' EXIT
cat > "$temp" <<EOF
[Desktop Entry]
Type=Application
Name=RAMCA
Comment=Portable AI coding workbench
Exec="$root/launch.sh"
Terminal=true
Icon=utilities-terminal
Categories=Development;Utility;
EOF
chmod 0644 "$temp"
mv -f -- "$temp" "$apps/ramca.desktop"
printf '%s\n' "Installed $apps/ramca.desktop"
