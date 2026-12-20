#!/usr/bin/env bash
# Uploads dist/CityMcp to Paradox Mods with the game's own publishing tool. Run it yourself.
# It first uses the login of the game (log in to Paradox in the game before). Only if that fails, it asks for your email and password.
#   ./publish.sh                 builds and shows what would be uploaded. Uploads nothing.
#   ./publish.sh Publish         first upload. Then put the id that it shows in Properties/PublishConfiguration.xml.
#   ./publish.sh NewVersion      new files for a mod that is already there
#   ./publish.sh Update          only new texts and pictures
set -euo pipefail
cd "$(dirname "$0")"
[ -f ../.tools/env.sh ] && . ../.tools/env.sh
tool="${CSII_MODPUBLISHER:-$HOME/.local/share/Steam/steamapps/common/Cities Skylines II/Cities2_Data/Content/Game/.ModdingToolchain/ModPublisher/ModPublisher.dll}"
config=Properties/PublishConfiguration.xml content=dist/CityMcp
./build.sh
id="$(sed -n 's/.*<ModId Value="\([0-9]*\)".*/\1/p' "$config")"
echo; echo "Files:"; (cd "$content" && find . -type f | sort)
echo; sed -n 's/^ *<\(DisplayName\|ModVersion\|GameVersion\|Tag\|AiTag\|Dependency\|Screenshot\)\( .*\) \/>/\1\2/p' "$config"
case "${1:-}" in
  "") echo; echo "Nothing was uploaded."; exit 0;;
  Publish) [ -z "$id" ] || { echo "It has an id already ($id). Use NewVersion." >&2; exit 1; };;
  NewVersion|Update) [ -n "$id" ] || { echo "Put the mod's id in $config first." >&2; exit 1; };;
  *) echo "Unknown command: $1" >&2; exit 1;;
esac
echo; read -rp "This puts Subcontractor on Paradox Mods. Type yes to go on: " sure; [ "$sure" = yes ] || exit 1
args=("$1" "$config"); [ "$1" = Update ] || args+=(-c "$PWD/$content")
# Without -v: that option prints the login.

# 1. The game's login. The game runs in Proton, so its login is in the Proton folder, not in the Linux home.
#    The tool finds it at <LocalApplicationData>/../LocalLow/Colossal Order/Cities Skylines II/.pdxsdk.
appdata="${CSII_PROTON_APPDATA:-$HOME/.local/share/Steam/steamapps/compatdata/949230/pfx/drive_c/users/steamuser/AppData}"
if [ -d "$appdata/LocalLow/Colossal Order/Cities Skylines II/.pdxsdk" ]; then
  out="$(mktemp -p "${XDG_RUNTIME_DIR:?}" subcontractor-publish.XXXXXX)"; trap 'rm -f "$out"' EXIT INT TERM
  set +e; XDG_DATA_HOME="$appdata/Local" dotnet "$tool" "${args[@]}" 2>&1 | tee "$out"; rc=${PIPESTATUS[0]}; set -e
  [ "$rc" -eq 0 ] && exit 0
  # The login comes before the upload. Try the password only when the login failed, never after a failed upload.
  grep -q -e "Could not auto log in" -e "Getting account details failed" -e "Context is not created" "$out" || exit "$rc"
  echo; echo "The game's login did not work."
else
  echo; echo "No game login found in $appdata."
fi

# 2. Email and password.
read -rp "Paradox account email: " email; read -rsp "Password (not shown): " password; echo
# In memory only and readable by you only, and gone when the tool ends.
login="$(mktemp -p "${XDG_RUNTIME_DIR:?}" subcontractor-login.XXXXXX)"; trap 'rm -f "$login" "${out:-}"' EXIT INT TERM
printf '%s\n%s\n' "$email" "$password" > "$login"; unset password
dotnet "$tool" "${args[@]}" --noAutoLogin -l "$login"
