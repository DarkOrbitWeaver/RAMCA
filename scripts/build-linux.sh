#!/usr/bin/env bash
# Optional source build for a Linux development environment (not needed by release users).
set -euo pipefail
cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.."
for tool in dotnet cc python3 git; do
    command -v "$tool" >/dev/null || { printf 'Missing build prerequisite: %s\n' "$tool" >&2; exit 1; }
done
if [[ $(id -u) == 0 ]]; then
    printf '%s\n' 'Build as an ordinary Linux user; never run RAMCA as root.' >&2
    exit 1
fi
dest=dist/RAMCA
if [[ -e "$dest" || -e dist/RAMCA-linux-x64.tar.gz ]]; then
    printf '%s\n' 'An earlier build exists in dist/. Move it aside before building.' >&2
    exit 1
fi
temporary=$(mktemp -d)
trap 'rm -rf -- "$temporary"' EXIT
dotnet restore LocalIdeBridge.sln --nologo
dotnet build LocalIdeBridge.sln -c Release --no-restore --nologo -warnaserror
dotnet test LocalIdeBridge.sln -c Release --no-build --nologo --logger 'trx;LogFilePrefix=ramca'
cc -O2 -Wall -Wextra -Werror -o "$temporary/ramca-supervise" src/LocalIdeBridge/Native/ramca-supervise.c
python3 tests/linux-native-supervisor.py "$temporary/ramca-supervise"
dotnet publish src/LocalIdeBridge/LocalIdeBridge.csproj -c Release -r linux-x64 --self-contained true -o "$dest"
cp scripts/launch-linux.sh "$dest/launch.sh"
cp scripts/install-desktop.sh "$dest/install-desktop.sh"
cp -r docs "$dest/"
cp config.example.json "$dest/"
chmod +x "$dest/LocalIdeBridge" "$dest/ramca-supervise" "$dest/launch.sh" "$dest/install-desktop.sh"
"$dest/LocalIdeBridge" gendocs --output "$dest/docs/TOOLS.md"
python3 tests/linux-package-smoke.py "$dest"
"$dest/LocalIdeBridge" benchmark --quick --output dist/linux-benchmark.json
tar -C dist -czf dist/RAMCA-linux-x64.tar.gz RAMCA
(cd dist && sha256sum RAMCA-linux-x64.tar.gz > RAMCA-linux-x64.tar.gz.sha256)
printf '%s\n' 'Linux-qualified archive: dist/RAMCA-linux-x64.tar.gz (Windows and Bazzite desktop validation separate).'
