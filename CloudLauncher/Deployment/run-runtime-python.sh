#!/usr/bin/env bash
# Run the existing Ubuntu Python on the host namespace without installing or
# mounting anything. Host systemctl/chroot/tar children retain the host loader.
set -euo pipefail
set +x
runtime=/opt/dnf100-cloud/runtime
loader="$runtime/lib/x86_64-linux-gnu/ld-linux-x86-64.so.2"
[[ -x "$loader" && -x "$runtime/usr/bin/python3" ]] || { echo 'Runtime loader/Python missing' >&2; exit 1; }
unset LD_PRELOAD LD_LIBRARY_PATH PYTHONPATH PYTHONSTARTUP
export PYTHONHOME="$runtime/usr"
exec "$loader" --library-path "$runtime/lib/x86_64-linux-gnu:$runtime/usr/lib/x86_64-linux-gnu:$runtime/usr/lib" \
    "$runtime/usr/bin/python3" "$@"
