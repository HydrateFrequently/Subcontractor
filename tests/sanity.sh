#!/bin/bash
# Before an install: is the built package whole and of one version? Run after ./build.sh (and tests/run.sh, test_ui.py).
# Checks dist/CityMcp only; touches no game, no app, no config.
here="$(cd "$(dirname "$0")/.." && pwd)"; d="$here/dist/CityMcp"; bad=0
ok() { if (eval "$2"); then echo "ok   $1"; else echo "FAIL $1"; bad=1; fi; }
v=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$here/CityMcp.csproj")
ok "one CityMcp.dll" '[ "$(find "$d" -name "CityMcp*.dll" | wc -l)" = 1 ]'
ok "the window's files" '[ -s "$d/CityMcp.mjs" ] && [ -s "$d/CityMcp.css" ] && [ -s "$d/CityMcpMono.ttf" ]'
want=$(ls "$here"/ui/sc-*.svg | wc -l)
ok "every icon of ui/ is there ($want)" '[ "$(ls "$d"/sc-*.svg | wc -l)" = "$want" ] && [ "$want" -ge 17 ]'
used=$(grep -o "sc-[a-z-]*\.svg" "$d/CityMcp.mjs" | sort -u)
ok "every icon the window uses is in the package" 'for i in $used; do [ -s "$d/$i" ] || exit 1; done'
ok "the office icon, signs, licences" '[ -s "$d/SubcontractorOffice.svg" ] && [ "$(ls "$d"/signs/*.png | wc -l)" -ge 21 ] && [ -s "$d/LICENSE" ] && [ -s "$d/NOTICE.md" ]'
ok "the app's files" 'for f in citymcp_bridge.py codex.py conversations.py join.py Subcontractor.pyw window.py subcontractor.svg; do [ -s "$d/app/$f" ] || exit 1; done'
ok "the app's Python compiles" 'python3 -m py_compile "$d"/app/*.py "$d/app/Subcontractor.pyw" 2>/dev/null; r=$?; find "$d/app" -name __pycache__ -exec rm -rf {} + ; exit $r'
ok "every guide is inside the dll" 'for g in "$here"/guides/*.md; do grep -qa "guide/$(basename "$g")" "$d/CityMcp.dll" || exit 1; done'
ok "one version everywhere ($v)" 'grep -q "\"version\"\] = \"$v\"" "$here/src/Mcp.cs" && grep -q "Subcontractor (CityMcp) $v loaded" "$here/src/Mod.cs" && grep -q "<ModVersion Value=\"$v\"" "$here/Properties/PublishConfiguration.xml" && head -1 "$here/README.md" | grep -q " $v$" && grep -q "^ \* Version: $v$" "$here/ui/CityMcp.mjs" && grep -q "^ \* Version: $v$" "$here/dist/CityMcp/CityMcp.mjs"'
ok "the office is required by default" 'grep -q "public bool officeRequired = true;" "$here/src/Mod.cs"'
ok "no private paths or links in the package" '! grep -rIlaE "/home/[a-z]|claude\.ai/code|session_01|[A-Za-z0-9._-]+@[A-Za-z0-9-]+\.(com|net|org|me)" "$d" >/dev/null'
exit $bad
