#!/usr/bin/env bash
# All tests that run outside the game. Needs mono (mcs) and the game's DLLs for the maths tests.
set -uo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"; out="$(mktemp -d)"; cd "$out"
game="${CS2_MANAGED:-$HOME/.local/share/Steam/steamapps/common/Cities Skylines II/Cities2_Data/Managed}"
cp "$game"/{Newtonsoft.Json,Unity.Mathematics,Unity.Entities,Unity.Collections,Unity.Burst,Colossal.Mathematics,netstandard,UnityEngine.CoreModule}.dll . 2>/dev/null
s="$here/src"; t="$here/tests"; build() { mcs -langversion:latest -unsafe -nowarn:0649,1701,1702 "$@" || echo "FAIL compile $*"; }
build -out:stub.exe -r:Newtonsoft.Json.dll -r:System.Numerics.dll -r:System.Net.Http.dll -r:/usr/lib/mono/4.8-api/Facades/netstandard.dll "$t/Stub.cs" "$s"/{HttpServer,Mcp,Chat,Plans,Direct,Wires,ChatLog,Pairing,Work,Fee,Jobs,Undo,Contract,Usage,Agents,Models,Rules,Guides,Batches,ConfigFile,MapMarks}.cs &
build -out:shape.exe -r:Unity.Mathematics.dll -r:Colossal.Mathematics.dll -r:/usr/lib/mono/4.8-api/Facades/netstandard.dll "$t/ShapeTest.cs" "$s/Shape.cs" &
build -out:split.exe -r:Unity.Mathematics.dll -r:Colossal.Mathematics.dll -r:/usr/lib/mono/4.8-api/Facades/netstandard.dll "$t/SplitTest.cs" "$s/Split.cs" "$s/Shape.cs" &
build -out:gaps.exe -r:Unity.Mathematics.dll -r:Colossal.Mathematics.dll -r:/usr/lib/mono/4.8-api/Facades/netstandard.dll "$t/GapTest.cs" "$s/Gaps.cs" "$s/Shape.cs" &
build -out:layout.exe -r:Unity.Mathematics.dll -r:Colossal.Mathematics.dll -r:/usr/lib/mono/4.8-api/Facades/netstandard.dll "$t/LayoutTest.cs" "$s/Layout.cs" "$s/NetTypes.cs" &
build -out:fit.exe -r:Unity.Mathematics.dll -r:Colossal.Mathematics.dll -r:/usr/lib/mono/4.8-api/Facades/netstandard.dll "$t/FitTest.cs" "$s/Fit.cs" "$s/Profile.cs" "$s/Layout.cs" "$s/NetTypes.cs" &
build -out:profile.exe -r:Unity.Mathematics.dll -r:Colossal.Mathematics.dll -r:/usr/lib/mono/4.8-api/Facades/netstandard.dll "$t/ProfileTest.cs" "$s/Profile.cs" &
build -out:land.exe -r:Unity.Mathematics.dll -r:Colossal.Mathematics.dll -r:/usr/lib/mono/4.8-api/Facades/netstandard.dll "$t/LandTest.cs" "$t/Ground.cs" "$s"/{Fit,Profile,Layout,NetTypes}.cs &
build -out:gamerules.exe -r:Unity.Mathematics.dll -r:Colossal.Mathematics.dll -r:/usr/lib/mono/4.8-api/Facades/netstandard.dll "$t/GameRulesTest.cs" "$t/Ground.cs" "$s"/{GameRules,Fit,Profile,Layout,NetTypes}.cs &
build -out:trees.exe -r:Unity.Mathematics.dll -r:Colossal.Mathematics.dll -r:/usr/lib/mono/4.8-api/Facades/netstandard.dll "$t/TreesTest.cs" "$s/TreeSpot.cs" &
build -out:partway.exe -r:Unity.Mathematics.dll -r:Colossal.Mathematics.dll -r:/usr/lib/mono/4.8-api/Facades/netstandard.dll "$t/PartwayTest.cs" "$s/Partway.cs" "$s/Layout.cs" "$s/NetTypes.cs" &
build -out:bench.exe -r:Newtonsoft.Json.dll -r:/usr/lib/mono/4.8-api/Facades/netstandard.dll "$t/BenchTest.cs" "$s/BenchReport.cs" "$s/SaveName.cs" &
build -out:canvas.exe -r:Unity.Mathematics.dll -r:/usr/lib/mono/4.8-api/Facades/netstandard.dll "$t/CanvasTest.cs" "$s/Canvas.cs" &
echo 'namespace CityMcp { public class L { public void Warn(object o) {} public void Info(object o) {} } public static class Mod { public static L log = new L(); public static bool Diagnostics => false; } }' > mod.cs
build -out:fmt.exe -r:Newtonsoft.Json.dll -r:Unity.Mathematics.dll -r:Unity.Entities.dll -r:Unity.Collections.dll -r:/usr/lib/mono/4.8-api/Facades/netstandard.dll "$t/FmtTest.cs" mod.cs "$s"/{Fmt,Work,Contract,ConfigFile}.cs &
build -out:geo.exe "$t/GeoTest.cs" "$s/Geo.cs" &
build -out:modshape.exe "$t/ModShapeTest.cs" "$s/ModShape.cs" &
wait; rm -f netstandard.dll
bad=0; for x in shape split gaps layout fit profile land gamerules trees partway bench canvas fmt geo; do echo "== $x"; mono $x.exe || bad=1; done
echo "== other mods"; mapfile -d '' mods < <(find "${CS2_MODS:-$HOME/.local/share/Steam/steamapps/compatdata/949230/pfx/drive_c/users/steamuser/AppData/LocalLow/Colossal Order/Cities Skylines II/.cache/Mods/pdx_mods}" \( -name Traffic.dll -o -name TrafficManager.dll \) -print0 2>/dev/null)
mono modshape.exe "$game" "${mods[@]}" || bad=1
echo "== server, login, bridge"; python3 "$t/test_server.py" "$out/stub.exe" || bad=1
echo "== agent with an API key"; python3 "$t/test_direct.py" "$out/stub.exe" || bad=1
echo "== OpenAI and local models"; python3 "$t/test_providers.py" "$out/stub.exe" || bad=1
echo "== Codex"; python3 "$t/test_codex.py" "$out/stub.exe" || bad=1
exit $bad
