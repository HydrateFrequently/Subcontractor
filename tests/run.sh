#!/usr/bin/env bash
# All tests that run outside the game. Needs mono (mcs) and the game's DLLs for the maths tests.
set -uo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"; out="$(mktemp -d)"; cd "$out"
game="${CS2_MANAGED:-$HOME/.local/share/Steam/steamapps/common/Cities Skylines II/Cities2_Data/Managed}"
cp "$game"/{Newtonsoft.Json,Unity.Mathematics,Unity.Entities,Unity.Collections,Unity.Burst,Colossal.Mathematics,netstandard,UnityEngine.CoreModule}.dll . 2>/dev/null
s="$here/src"; t="$here/tests"; build() { mcs -langversion:latest -unsafe -nowarn:0649,1701,1702 "$@" || echo "FAIL compile $*"; }
build -out:stub.exe -r:Newtonsoft.Json.dll -r:System.Numerics.dll -r:System.Net.Http.dll -r:/usr/lib/mono/4.8-api/Facades/netstandard.dll "$t/Stub.cs" "$s"/{HttpServer,Mcp,Chat,Plans,Direct,Wires,ChatLog,Pairing,Work,Fee,Jobs,Undo,Contract,Usage,Agents,Models,Rules,Guides,Batches,ConfigFile,MapMarks}.cs &
# The maths tests: a test, and the files of src that it needs. tests/Ground.cs holds the land of real runs.
maths() { local x=$1 y=$2; shift 2; set -- "${@/#/$s/}"; build -out:$x.exe -r:Newtonsoft.Json.dll -r:Unity.Mathematics.dll -r:Colossal.Mathematics.dll -r:/usr/lib/mono/4.8-api/Facades/netstandard.dll "$t/$y.cs" "$t/Ground.cs" "${@/%/.cs}" & }
line="Layout Dubins NetTypes"
maths shape ShapeTest Shape
maths split SplitTest Split Shape
maths gaps GapTest Gaps Shape
maths dubins DubinsTest $line
maths layout LayoutTest $line
maths routesearch RouteSearchTest RouteSearch $line
maths profile ProfileTest Profile
maths fit FitTest Fit Pillars Profile $line
maths land LandTest Fit Pillars Profile $line
maths gamerules GameRulesTest GameRules Fit Pillars Profile $line
maths netplan NetPlanTest NetPlan Ways RouteSearch GameRules Fit Pillars Profile Made Partway $line
maths survey SurveyTest SurveyMap EndPairs Shape $line
maths trees TreesTest TreeSpot
maths partway PartwayTest Partway $line
maths pillars PillarsTest Pillars Fit Profile $line ../tests/Island
maths made MadeTest Made Partway $line
maths blueprint BlueprintTest Blueprints $line
maths canvas CanvasTest Canvas $line
maths ways WaysTest Ways
build -out:bench.exe -r:Newtonsoft.Json.dll -r:/usr/lib/mono/4.8-api/Facades/netstandard.dll "$t/BenchTest.cs" "$s/BenchReport.cs" "$s/SaveName.cs" &
echo 'namespace CityMcp { public class L { public void Warn(object o) {} public void Info(object o) {} } public static class Mod { public static L log = new L(); public static bool Diagnostics => false; } }' > mod.cs
build -out:fmt.exe -r:Newtonsoft.Json.dll -r:Unity.Mathematics.dll -r:Unity.Entities.dll -r:Unity.Collections.dll -r:/usr/lib/mono/4.8-api/Facades/netstandard.dll "$t/FmtTest.cs" mod.cs "$s"/{Fmt,Work,Contract,ConfigFile}.cs &
build -out:heirs.exe "$t/HeirsTest.cs" "$s/Heirs.cs" &
build -out:geo.exe "$t/GeoTest.cs" "$s/Geo.cs" &
# A stand-in for the Instachange mod, which is only looked up by its name.
for v in good old; do mkdir -p $v; build -t:library -out:$v/Instachange.dll $([ $v = old ] && echo -d:OLD) "$t/InstachangeStandIn.cs"; done
build -out:instachange.exe -r:Newtonsoft.Json.dll -r:/usr/lib/mono/4.8-api/Facades/netstandard.dll "$t/InstachangeTest.cs" mod.cs "$s"/{Instachange,Work,BenchCases}.cs &
build -out:modshape.exe "$t/ModShapeTest.cs" "$s/ModShape.cs" &
wait; rm -f netstandard.dll
bad=0; for x in shape split gaps dubins layout routesearch profile fit land gamerules netplan survey trees partway made blueprint canvas ways bench fmt geo heirs instachange; do echo "== $x"; mono $x.exe || bad=1; done
echo "== other mods"; mapfile -d '' mods < <(find "${CS2_MODS:-$HOME/.local/share/Steam/steamapps/compatdata/949230/pfx/drive_c/users/steamuser/AppData/LocalLow/Colossal Order/Cities Skylines II/.cache/Mods/pdx_mods}" \( -name Traffic.dll -o -name TrafficManager.dll \) -print0 2>/dev/null)
mono modshape.exe "$game" "${mods[@]}" || bad=1
echo "== server, login, bridge"; python3 "$t/test_server.py" "$out/stub.exe" || bad=1
echo "== agent with an API key"; python3 "$t/test_direct.py" "$out/stub.exe" || bad=1
echo "== OpenAI and local models"; python3 "$t/test_providers.py" "$out/stub.exe" || bad=1
echo "== Codex"; python3 "$t/test_codex.py" "$out/stub.exe" || bad=1
exit $bad
