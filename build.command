#!/bin/sh
# Double-click to build the page into Build/web (about ten minutes the first time). Needs Unity 6000.3.30f1 with Web Build Support,
# signed in with a licence: `~/.unity/bin/unity auth login`, then `~/.unity/bin/unity license activate --personal`.
cd "$(dirname "$0")" || exit 1
UNITY="/Applications/Unity/Hub/Editor/6000.3.30f1/Unity.app/Contents/MacOS/Unity"
[ -x "$UNITY" ] || { echo "Unity 6000.3.30f1 is not installed at $UNITY"; exit 1; }
mkdir -p Logs
"$UNITY" -batchmode -quit -nographics -projectPath "$PWD" -buildTarget WebGL -executeMethod Build.Web -logFile Logs/build.log
status=$?
grep -E "Crowd Tower:|error CS|Shader error|No valid Unity Editor license|Build Finished, Result" Logs/build.log | sort -u | tail -30
[ $status -eq 0 ] && [ -f Build/web/index.html ] && echo "Built. Open it with start.command." || { echo "The build did not finish. The full log is Logs/build.log."; exit 1; }
