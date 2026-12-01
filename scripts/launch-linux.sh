#!/usr/bin/env bash
set -euo pipefail
cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
if [[ $(id -u) == 0 ]]; then
    printf '%s\n' 'Run RAMCA as your ordinary desktop user, not root.' >&2
    exit 1
fi
if [[ ! -x ./LocalIdeBridge || ! -x ./ramca-supervise ]]; then
    printf '%s\n' 'Missing executable permission or incomplete archive. Extract into a user-writable Linux filesystem and run chmod +x LocalIdeBridge ramca-supervise launch.sh.' >&2
    exit 1
fi
exec ./LocalIdeBridge "$@"
