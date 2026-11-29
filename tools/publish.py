#!/usr/bin/env python3
"""releases/*.zip から VCC 用の index.json を作り直す。
使い方: Packages/com.ys.kaihenkit の version を上げる → zip を releases/ に置く → このスクリプト → commit & push"""
import hashlib, json, os, zipfile
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
BASE = "https://raw.githubusercontent.com/raiceynd-eng/kaihenkit/main/"
listing = {
    "name": "YS の改変キット",
    "id": "io.github.raiceynd-eng.kaihenkit",
    "url": BASE + "index.json",
    "author": "YS",
    "packages": {},
}
for f in sorted(os.listdir(os.path.join(ROOT, "releases"))):
    if not f.endswith(".zip"):
        continue
    path = os.path.join(ROOT, "releases", f)
    with zipfile.ZipFile(path) as z:
        pkg = json.loads(z.read("package.json").decode("utf-8"))
    pkg["url"] = BASE + "releases/" + f
    pkg["zipSHA256"] = hashlib.sha256(open(path, "rb").read()).hexdigest()
    listing["packages"].setdefault(pkg["name"], {"versions": {}})["versions"][pkg["version"]] = pkg
with open(os.path.join(ROOT, "index.json"), "w", encoding="utf-8") as fp:
    json.dump(listing, fp, ensure_ascii=False, indent=2)
print("versions:", {k: list(v["versions"]) for k, v in listing["packages"].items()})
