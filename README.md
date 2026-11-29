# 改変キット (KaihenKit)

VRChat アバター改変用のツール集です（Unity 2022.3 / VRChat SDK Avatars / Modular Avatar）。

アセットカタログ（BOOTH Library Manager 連携）、試着室、衣装セットアップ、マテリアル・MatCap、体型・位置調整、表情ワークベンチ、メニュープレビュー（非破壊で隠す）、負荷チェック、バウンズ・明るさ統一、Hierarchy の EO・表示ボタン、最近のインポートの色分け。

## VCC への追加（最初の1回だけ）

1. VCC の **Settings → Packages → Add Repository** を開く
2. 次の URL を貼り付けて追加する

```
https://raw.githubusercontent.com/raiceynd-eng/kaihenkit/main/index.json
```

3. プロジェクトの **Manage Project** で「改変キット (KaihenKit)」の ＋ を押す
4. Unity のメニュー **Tools → 改変キット → ホーム** から使う

更新があると VCC の Manage Project に更新ボタンが出ます。

### ワンクリックで追加

VCC（または vcc:// リンクに対応した ALCOM）が入っていれば、次のリンクを開くだけで追加画面が出ます。

`vcc://vpm/addRepo?url=https://raw.githubusercontent.com/raiceynd-eng/kaihenkit/main/index.json`

### ALCOM の場合

左のメニューの「パッケージ」（Packages）を開き、リポジトリの管理画面で「リポジトリを追加」から上の URL を貼り付けます。あとは VCC と同じく、プロジェクトの管理画面で「改変キット (KaihenKit)」を追加します。

以前 zip で受け取って User Packages に登録していた場合は、その登録を外してから上の手順で追加してください。

## 必要なもの

- Unity 2022.3 / VRChat SDK Avatars
- Modular Avatar（無くても一部のツールは動きます）

## 更新の出し方（作者用）

1. `Packages/com.ys.kaihenkit/package.json` の version を上げる
2. `Packages/com.ys.kaihenkit` の中身を zip にして `releases/com.ys.kaihenkit-<version>.zip` に置く
3. `python3 tools/publish.py` で `index.json` を作り直す
4. commit して push

詳しい使い方は [Packages/com.ys.kaihenkit/README.md](Packages/com.ys.kaihenkit/README.md) を見てください。
