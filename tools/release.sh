#!/bin/sh
# 新しい版を出す：package.json の version を書き換え → zip を releases/ に作る → index.json を作り直す
# 使い方（リポジトリの一番上で）: sh tools/release.sh 1.7.12
# そのあと CHANGELOG.md を書いて、git add -A && git commit && git push
set -e
VER="$1"
[ -n "$VER" ] || { echo "usage: sh tools/release.sh <version>"; exit 1; }
ROOT=$(cd "$(dirname "$0")/.." && pwd)
PKG="$ROOT/Packages/com.ys.kaihenkit"
python3 - "$PKG/package.json" "$VER" <<'EOF'
import json, sys
p = sys.argv[1]; d = json.load(open(p, encoding="utf-8")); d["version"] = sys.argv[2]
json.dump(d, open(p, "w", encoding="utf-8"), ensure_ascii=False, indent=2)
EOF
rm -f "$ROOT/releases/com.ys.kaihenkit-$VER.zip"
(cd "$PKG" && zip -qrX "$ROOT/releases/com.ys.kaihenkit-$VER.zip" .)
python3 "$ROOT/tools/publish.py"
