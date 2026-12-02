#!/bin/sh
# 新しい版を出す：package.json の version を書き換え → zip を releases/ に作る → index.json を作り直す
# 使い方（リポジトリの一番上で）: sh tools/release.sh 1.7.12
# そのあと CHANGELOG.md を書いて、git add -A && git commit && git push
# zip コマンドは使わない（Python だけで動く）。python3 が動かない Windows では py -3 を使う
set -e
VER="$1"
[ -n "$VER" ] || { echo "usage: sh tools/release.sh <version>"; exit 1; }
ROOT=$(cd "$(dirname "$0")/.." && pwd)
PKG="$ROOT/Packages/com.ys.kaihenkit"

# A python3 that really runs (on Windows "python3" may be the Microsoft Store stub)
if python3 -c "" >/dev/null 2>&1; then PY="python3"
elif py -3 -c "" >/dev/null 2>&1; then PY="py -3"
else echo "Python 3 が見つかりません"; exit 1; fi

$PY - "$PKG" "$VER" "$ROOT/releases/com.ys.kaihenkit-$VER.zip" <<'EOF'
import json, os, sys, zipfile
pkg, ver, out = sys.argv[1], sys.argv[2], sys.argv[3]
p = os.path.join(pkg, "package.json")
d = json.load(open(p, encoding="utf-8"))
d["version"] = ver
json.dump(d, open(p, "w", encoding="utf-8"), ensure_ascii=False, indent=2)
if os.path.exists(out):
    os.remove(out)
# Same layout as "zip -r" run inside the package folder (folder entries included)
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    for cur, dirs, files in os.walk(pkg):
        dirs.sort()
        rel = os.path.relpath(cur, pkg).replace("\\", "/")
        if rel != ".":
            z.writestr(zipfile.ZipInfo(rel + "/"), "")
        for f in sorted(files):
            z.write(os.path.join(cur, f), f if rel == "." else rel + "/" + f)
print("zip:", out)
EOF
$PY "$ROOT/tools/publish.py"
