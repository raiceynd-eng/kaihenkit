#!/bin/sh
# Unity を開かずに、全部の .cs がコンパイルできるか確かめる（エラーと警告だけ出す）
# 使い方（リポジトリの一番上で）: REFS=/path/to/refs FX=/path/to/net471 sh tools/check_build.sh
#   REFS : Unity と SDK の DLL を集めたフォルダ（下の HANDOFF.md「コンパイル確認」参照）
#   FX   : .NET Framework 4.7.1 の参照アセンブリのフォルダ（mscorlib.dll などがある所）
#   CSC  : csc.dll の場所（省略時は dotnet SDK の中を探す）
set -e
ROOT=$(cd "$(dirname "$0")/.." && pwd)
: "${REFS:?REFS を指定してください}"
: "${FX:?FX を指定してください}"
if [ -z "$CSC" ]; then CSC=$(find / -path "*Roslyn/bincore/csc.dll" 2>/dev/null | head -1); fi
R=""
for d in "$REFS"/*.dll; do R="$R -r:$d"; done
cd "$ROOT/Packages/com.ys.kaihenkit"
DOTNET_CLI_TELEMETRY_OPTOUT=1 dotnet "$CSC" -nologo -nowarn:1701,1702 -target:library -out:/tmp/kaihenkit_check.dll \
  -define:UNITY_EDITOR -define:KAIHEN_MA -define:KAIHEN_NDMF -define:KAIHEN_VRCBASE -langversion:9 -nostdlib -noconfig \
  -r:"$FX/mscorlib.dll" -r:"$FX/System.dll" -r:"$FX/System.Core.dll" -r:"$FX/Facades/netstandard.dll" $R \
  $(find . -name "*.cs") 2>&1 | grep -E "error|warning CS" || echo "OK（エラーなし）"
