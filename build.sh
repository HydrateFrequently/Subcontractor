#!/usr/bin/env bash
# Compile and assemble dist/CityMcp. Pass --install to copy it to the game's local Mods folder.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
[ -f "$here/../.tools/env.sh" ] && . "$here/../.tools/env.sh"
systemd-run --user --scope -q -p MemoryMax=8G -p MemorySwapMax=0 -p CPUQuota=800% nice -n 10 \
  dotnet build "$here/CityMcp.csproj" -c Release -v q -nologo -clp:NoSummary
out="$here/dist/CityMcp"
mkdir -p "$out"
cp "$here/bin/Release/CityMcp.dll" "$here/ui/CityMcp.mjs" "$here/ui/CityMcp.css" "$here/ui/SubcontractorOffice.svg" "$here/ui/CityMcpMono.ttf" "$here/ui/CityMcpMono-LICENSE.txt" "$here/LICENSE" "$out/"
# The pictures of the mod's own signs (Signs.cs): one colour picture per protest sign, one normal map for all, the office's boards.
rm -rf "$out/signs"; mkdir -p "$out/signs"
cp "$here"/art/ProtestSign/*/*_BaseColor.png "$here/art/OfficeSigns/RoofBoard.png" "$here/art/OfficeSigns/RoundSign.png" "$out/signs/"
cp "$here/art/ProtestSign/ProtestSign01a/ProtestSign01a_Normal.png" "$out/signs/Normal.png"
mkdir -p "$out/app"
cp "$here"/bridge/{citymcp_bridge.py,codex.py,conversations.py,join.py,window.py,Subcontractor.pyw,subcontractor.svg} "$out/app/"
if [ "${1:-}" = --install ]; then
  user="${CSII_USERDATAPATH:-$HOME/.local/share/Steam/steamapps/compatdata/949230/pfx/drive_c/users/steamuser/AppData/LocalLow/Colossal Order/Cities Skylines II}"
  mkdir -p "$user/Mods/CityMcp"
  cp -r "$out"/* "$user/Mods/CityMcp/"
  echo "installed to $user/Mods/CityMcp"
fi
