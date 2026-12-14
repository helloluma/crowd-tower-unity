#!/bin/sh
# Checks the crowd's walking rules without building the page: compiles Sim.cs with this small program using the compiler and runtime that
# come inside Unity, and runs it. A few seconds to compile, about ten seconds a simulated minute.
# usage: tools/sim_check/run.sh [minutes, default 10] [seed, to play a run again]
here="$(cd "$(dirname "$0")" && pwd)"; root="$here/../.."
U="/Applications/Unity/Hub/Editor/6000.3.30f1/Unity.app/Contents/Resources/Scripting"
net="$(ls -d "$U"/NetCoreRuntime/shared/Microsoft.NETCore.App/* | tail -1)"
[ -x "$U/NetCoreRuntime/dotnet" ] && [ -d "$net" ] || { echo "Unity 6000.3.30f1 is not installed"; exit 1; }
out="$(mktemp -d)"; trap 'rm -rf "$out"' EXIT
for f in "$net"/*.dll; do echo "-r:\"$f\""; done > "$out/refs.rsp"
echo "{ \"runtimeOptions\": { \"tfm\": \"net6.0\", \"framework\": { \"name\": \"Microsoft.NETCore.App\", \"version\": \"$(basename "$net")\" } } }" > "$out/sim.runtimeconfig.json"
"$U/NetCoreRuntime/dotnet" "$U/DotNetSdkRoslyn/csc.dll" -nologo -optimize+ -nowarn:CS1701,CS1702 -out:"$out/sim.dll" "@$out/refs.rsp" "$root/Assets/Scripts/Sim.cs" "$here/SimCheck.cs" || exit 1
"$U/NetCoreRuntime/dotnet" "$out/sim.dll" "$root/Assets/Resources/World/layout.json" "${1:-10}" $2
