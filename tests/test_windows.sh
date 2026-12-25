#!/usr/bin/env bash
# The app with Python for Windows in Wine, on an invisible screen and with its own Wine folder.    tests/test_windows.sh stub.exe [folder for pictures]
# Needs wine, kwin_wayland, xdotool, and the "amd64.zip" of Python from python.org, unpacked in $WINTEST/py.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"; W="${WINTEST:-$here/../local/tools/wintest}"; stub="$(realpath "$1")"
mkdir -p "$W/prefix"
case "$(realpath "$W/prefix")" in *compatdata/949230*|*"Cities Skylines II"*) echo "refused: $W/prefix is the game's own Wine folder"; exit 1;; esac
touch "$W/prefix/.subcontractor-test-prefix" # test_windows.py empties ModsData only in a Wine folder with this mark
export WINEPREFIX="$(realpath "$W")/prefix" WINEDEBUG="${WINEDEBUG:--all}" WINEDLLOVERRIDES="mscoree,mshtml=;winemenubuilder.exe=d" KWIN_COMPOSE=Q XWAYLAND_NO_GLAMOR=1 LIBGL_ALWAYS_SOFTWARE=1 QT_LOGGING_RULES="*=false"
out="$(mktemp)"; run="$(mktemp -d)"; trap 'rm -rf "$out" "$run"' EXIT
printf '#!/usr/bin/env bash\nunset WAYLAND_DISPLAY\npython3 %q %q %q %q > %q 2>&1; echo "exit $?" >> %q\n' "$here/test_windows.py" "$stub" "$W/py" "${2:-$run}" "$out" "$out" > "$run/go"; chmod +x "$run/go"
XDG_RUNTIME_DIR="$run" timeout 400 dbus-run-session -- kwin_wayland --virtual --width 1280 --height 900 --xwayland --no-lockscreen --no-global-shortcuts --exit-with-session "$run/go" > "$run/kwin" 2>&1 || true
cat "$out"; grep -q '^exit 0' "$out" || { tail -5 "$run/kwin"; exit 1; }
