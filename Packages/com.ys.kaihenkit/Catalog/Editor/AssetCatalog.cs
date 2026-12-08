// AssetCatalog.cs  ―  アセットカタログ v5（改変キット版）
// 改変キットの一部です（Catalog）
// 開き方 : メニュー  Tools > 改変キット > アセットカタログ
//
//  左  : カテゴリ / BLM 未導入 / アセット検索 / アバター参照 / 棚
//  中央: 商品カード（境目ドラッグで幅変更）
//  右  : 中身（Prefab / マテリアル / テクスチャ / モデル / アニメ / その他）
//
//  ・unitypackage をインポートすると自動登録＆自動仕分け
//  ・登録するのは「ショップ名フォルダ」か「その1つ下の商品名フォルダ」だけ（それより深い階層は登録しない）
//  ・BOOTH Library Manager(BLM) の保存フォルダと照合して、BOOTHの商品名とサムネを自動で付ける
//  ・「BLM 未導入」: 購入済みでまだこのプロジェクトに入れていない商品を一覧し、その場でインポート
//  ・BLM 側に新しい unitypackage が増えた商品には「更新」印、シーンで使用中の商品には緑の印
//  ・カテゴリフォルダ（@服 / @髪 / @アクセ / @改変素材 など）へフォルダごと移動（元に戻せます）
// 登録情報: ProjectSettings/AssetCatalog.json   棚: ProjectSettings/AvatarShelf.json
// 全プロジェクト共通（BOOTH のサムネ・商品情報・BLM の索引・仕分け結果）: %LOCALAPPDATA%/AssetCatalogTool/
//   → 別のプロジェクトにこのファイルを入れても、取得済みのサムネと仕分け結果がそのまま使われます
// ※BLM のフォルダは読み取りのみで、書き込みません
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;

namespace KaihenKit.Catalog
{
    /// <summary>ほかのツール（試着室など）がカタログに機能を足すための口</summary>
    public static class CatalogHooks
    {
        /// <summary>商品カードの右クリックメニューに項目を足す（menu, 商品フォルダのパス, 表示名）</summary>
        public static event Action<GenericMenu, string, string> ProductMenu;

        internal static void InvokeProductMenu(GenericMenu menu, string folderPath, string label)
        {
            if (ProductMenu == null) return;
            foreach (Action<GenericMenu, string, string> h in ProductMenu.GetInvocationList())
            {
                try
                {
                    h(menu, folderPath, label);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[アセットカタログ] メニュー拡張でエラー: " + ex.Message);
                }
            }
        }

        /// <summary>アバター名に対応する別表記（ルミナ ↔ LUMINA など）</summary>
        public static List<string> AvatarKeys(string avatarName)
        {
            return Avatars.KeysFor(avatarName);
        }
    }

    internal static class Cats
    {
        public const int Unsorted = 0, Outfit = 1, Hair = 2, Accessory = 3, AvatarBase = 4,
            Material = 5, Gimmick = 6, Animation = 7, Shader = 8, Tool = 9, World = 10;

        public static readonly string[] Names =
        {
            "未分類", "衣装", "髪", "アクセサリー", "アバター本体",
            "テクスチャ・素材", "ギミック", "アニメーション", "シェーダー", "ツール", "ワールド"
        };

        // 移動先フォルダの候補（既にあるものを優先。無ければ先頭の名前で作る）。null は移動しないカテゴリ
        static readonly string[][] FolderCandidates =
        {
            null,
            new[] { "@服", "_Outfits" },
            new[] { "@髪", "_Hair" },
            new[] { "@アクセ", "_Accessories" },
            new[] { "@アバター", "_Avatars" },
            new[] { "@改変素材", "_Materials" },
            new[] { "@ギミック", "_Gimmicks" },
            new[] { "@アニメーション", "_Animations" },
            null, null,
            new[] { "@ワールド", "_Worlds" }
        };

        public static readonly Color[] Colors =
        {
            new Color(0.60f, 0.60f, 0.60f), new Color(1.00f, 0.55f, 0.65f),
            new Color(1.00f, 0.80f, 0.35f), new Color(0.40f, 0.90f, 0.85f),
            new Color(0.36f, 0.71f, 1.00f), new Color(0.55f, 0.88f, 0.55f),
            new Color(0.75f, 0.60f, 1.00f), new Color(1.00f, 0.62f, 0.35f),
            new Color(0.85f, 0.85f, 0.45f), new Color(0.75f, 0.75f, 0.80f),
            new Color(0.50f, 0.65f, 0.95f),
        };

        public static int IndexOf(string name)
        {
            int i = Array.IndexOf(Names, name);
            return i < 0 ? 0 : i;
        }

        public static string FolderFor(int ci)
        {
            var c = FolderCandidates[ci];
            if (c == null) return null;
            foreach (var n in c)
                if (AssetDatabase.IsValidFolder("Assets/" + n)) return n;
            return c[0];
        }

        /// <summary>Assets直下のフォルダ名がカテゴリフォルダなら、そのカテゴリ番号。違えば -1。</summary>
        public static int RootCategory(string folderName)
        {
            for (int i = 0; i < FolderCandidates.Length; i++)
            {
                if (FolderCandidates[i] == null) continue;
                if (Array.IndexOf(FolderCandidates[i], folderName) >= 0) return i;
            }
            return -1;
        }
    }

    [Serializable]
    internal class Entry
    {
        public string guid;          // フォルダの GUID
        public string alias = "";    // 表示名
        public string category = "未分類";
        public string avatar = "";   // 対応アバター
        public string shop = "";     // ショップ名（ショップフォルダから分けたとき）
        public string package = "";  // 最後に入れた unitypackage 名
        public string importedAt = "";
        public string thumbGuid = "";    // 代表Prefab
        public string originalPath = ""; // 移動前の場所
        public string boothUrl = "";
        public List<string> blmSeen = new List<string>(); // 確認済みの BLM 側 unitypackage 名
        public bool manual;          // 手動で登録した（自動の整理でまとめ直さない）
        public string boothTitle = ""; // BOOTH の正式な商品名（表示名は短くしたもの）
        public bool catAuto;         // カテゴリが自動推定のまま（BOOTH のカテゴリで上書きしてよい）
        public bool fav;             // お気に入り
        public bool boothManual;     // BOOTH の紐付けを手で決めた（自動で上書きしない）
        public int boothConf;        // 紐付けの確かさ 0:なし 1:推定 2:確認済み
        public bool thumbManual;     // サムネを手で設定した
        public bool noMerge;         // 同じ商品のほかのフォルダとまとめない
        public string sharedIds = ""; // 複数の商品で共有しているフォルダなら、その商品ID（カンマ区切り）
    }

    [Serializable]
    internal class CatalogData
    {
        public List<Entry> entries = new List<Entry>();
        public int version;
    }

    // ───────────────────────── カタログ本体 ─────────────────────────
    internal static class Catalog
    {
        const string FilePath = "ProjectSettings/AssetCatalog.json";
        static CatalogData _data;
        static Dictionary<string, Entry> _byGuid;

        static readonly string[] HairKeys = { "hair", "髪", "ヘア", "wig", "ウィッグ" };
        static readonly string[] AccKeys =
        {
            "accessor", "アクセ", "リング", "pierce", "ピアス", "earring", "イヤリング", "necklace", "ネックレス",
            "choker", "チョーカー", "glasses", "眼鏡", "メガネ", "めがね", "nail", "ネイル", "tattoo", "タトゥー"
        };
        static readonly string[] ShaderKeys = { "shader", "poiyomi", "liltoon", "シェーダー" };

        // 商品フォルダの中によくある「種類別フォルダ」の名前。これがあればショップではなく商品とみなす
        static readonly HashSet<string> GenericNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "prefab", "prefabs", "material", "materials", "mat", "mats", "texture", "textures", "tex", "fbx",
            "model", "models", "mesh", "meshes", "animation", "animations", "anim", "anims", "animator",
            "shader", "shaders", "script", "scripts", "editor", "scene", "scenes", "icon", "icons",
            "menu", "menus", "psd", "expression", "expressions", "runtime", "resources", "doc", "docs",
            "document", "documents", "readme", "license", "sample", "samples", "plugins", "source", "src",
            "common", "shared", "base", "controller", "controllers", "parameter", "parameters", "params",
            "fx", "gesture", "physbone", "physbones", "sound", "sounds", "audio", "font", "fonts",
            "unitypackage", "blend", "blender", "image", "images", "png", "thumbnail", "mask", "masks",
            "normal", "matcap", "matcaps", "setting", "settings", "layer", "layers", "bone", "bones",
            "armature", "body", "face", "head", "hair", "costume", "cloth", "clothes", "outfit",
            "accessory", "accessories", "avatar", "data", "asset", "assets", "ma", "modularavatar"
        };

        // Folders that many packages put files into (Unity, VRChat SDK, TextMesh Pro...). Never a product of their own:
        // a world asset that brings TextMesh Pro files must not turn "Assets/TextMesh Pro" into that product
        static readonly HashSet<string> SharedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "TextMesh Pro", "SerializedUdonPrograms", "Plugins", "Editor", "Editor Default Resources", "Resources",
            "StreamingAssets", "Gizmos", "Standard Assets", "Scenes", "Settings", "XR", "Samples", "AddressableAssetsData",
            "VRChat Examples", "VRCSDK", "Udon", "UdonSharp", "ClientSim", "KaihenKit_Generated"
        };

        // Free shaders and tools that avatar / outfit packages often bundle. They stay their own product (named by the folder),
        // and are not linked to the BOOTH item of the package that happened to bring them
        static readonly HashSet<string> BundledProducts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "_PoiyomiShaders", "lilToon", "VRCQuestTools", "AvatarOptimizer", "Modular Avatar", "VRLabs", "GestureManager"
        };

        /// <summary>Is this a shared top-level folder such as "Assets/TextMesh Pro" (not a product)</summary>
        public static bool IsSharedFolder(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string[] parts = path.Split('/');
            return parts.Length == 2 && parts[0] == "Assets" && SharedFolders.Contains(parts[1]);
        }

        static bool IsBundledProduct(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string[] parts = path.Split('/');
            return parts.Length == 2 && parts[0] == "Assets" && BundledProducts.Contains(parts[1]);
        }

        /// <summary>Remove entries that were registered for shared folders (left by older versions). Returns how many</summary>
        public static int DropShared()
        {
            int n = Data.entries.RemoveAll(e => !e.manual && IsSharedFolder(PathOf(e)));
            if (n > 0) _byGuid = null;
            return n;
        }

        // Outfits converted by other tools. Mochifitter writes each result to Assets/OutfitRetargetingSystem/Outputs/<run>/
        static readonly string[] ConvertedRoots = { "Assets/OutfitRetargetingSystem/Outputs" };

        /// <summary>True if the path is inside a converter's output folder</summary>
        public static bool InConvertedRoot(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            foreach (var r in ConvertedRoots)
                if (path.StartsWith(r + "/", StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>"finalized_20261208_173530_Black2" → "Black2（変換 12/08 17:35）"</summary>
        public static string ConvertedName(string folder)
        {
            string name = Path.GetFileName(folder);
            var m = System.Text.RegularExpressions.Regex.Match(name, @"^(?:[A-Za-z]+_)?\d{4}(\d{2})(\d{2})_(\d{2})(\d{2})\d{2}_(.+)$");
            if (!m.Success) return name;
            return m.Groups[5].Value + "（変換 " + m.Groups[1].Value + "/" + m.Groups[2].Value + " " + m.Groups[3].Value + ":" + m.Groups[4].Value + "）";
        }

        /// <summary>Register each converted outfit as its own outfit entry. Returns how many were added (saving is up to the caller)</summary>
        public static int SyncConverted()
        {
            int n = 0;
            foreach (var root in ConvertedRoots)
            {
                if (!AssetDatabase.IsValidFolder(root)) continue;
                foreach (var sub in AssetDatabase.GetSubFolders(root))
                {
                    string guid = AssetDatabase.AssetPathToGUID(sub);
                    if (string.IsNullOrEmpty(guid) || Find(guid) != null) continue;
                    if (!AnyFile(sub, "*.prefab")) continue;
                    var e = Register(sub, null, ConvertedName(sub));
                    if (e == null) continue;
                    e.manual = true; // its own entry: never merged into the tool's folder
                    e.noMerge = true;
                    e.category = Cats.Names[Cats.Outfit];
                    e.catAuto = false;
                    if (string.IsNullOrEmpty(e.shop)) e.shop = "もちふぃったー";
                    if (string.IsNullOrEmpty(e.avatar)) e.avatar = Avatars.Detect(Path.GetFileName(sub));
                    n++;
                }
            }
            return n;
        }

        public static CatalogData Data
        {
            get
            {
                if (_data == null) Load();
                return _data;
            }
        }

        static void Load()
        {
            _data = null;
            try
            {
                if (File.Exists(FilePath))
                    _data = JsonUtility.FromJson<CatalogData>(File.ReadAllText(FilePath));
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] 読み込みに失敗しました: " + ex.Message);
            }
            if (_data == null) _data = new CatalogData();
            if (_data.entries == null) _data.entries = new List<Entry>();
            _data.entries.RemoveAll(e => e == null);
            foreach (var e in _data.entries)
                if (e.blmSeen == null) e.blmSeen = new List<string>();
            _byGuid = null;
            // Older versions could register "Assets/TextMesh Pro" etc. as a product: drop those, and forget them in the shared file
            if (DropShared() > 0)
            {
                Save();
                Known.MarkDirty();
                Known.Flush();
            }
        }

        /// <summary>保存のたびに増える番号（表示のまとめ直しに使う）</summary>
        public static int Revision;

        public static void Save()
        {
            _byGuid = null;
            Revision++;
            try
            {
                File.WriteAllText(FilePath, JsonUtility.ToJson(Data, true));
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] 保存に失敗しました: " + ex.Message);
            }
            Avatars.Invalidate();
            Known.MarkDirty();
            EditorApplication.RepaintProjectWindow();
        }

        public static Entry Find(string guid)
        {
            if (string.IsNullOrEmpty(guid)) return null;
            if (_byGuid == null)
            {
                // 先にデータを読み込む（Data の読み込みが索引を消すので、索引はその後に作る）
                var entries = Data.entries;
                var map = new Dictionary<string, Entry>();
                foreach (var e in entries)
                    if (e != null && !string.IsNullOrEmpty(e.guid) && !map.ContainsKey(e.guid))
                        map[e.guid] = e;
                _byGuid = map;
            }
            Entry hit;
            return _byGuid.TryGetValue(guid, out hit) ? hit : null;
        }

        public static string PathOf(Entry en)
        {
            return en == null ? "" : AssetDatabase.GUIDToAssetPath(en.guid);
        }

        /// <summary>フォルダを1つ登録（保存は呼び出し側で）。登録済みならそれを返す。</summary>
        public static Entry Register(string folderPath, string package, string aliasOverride)
        {
            if (string.IsNullOrEmpty(folderPath) || !AssetDatabase.IsValidFolder(folderPath)) return null;
            string guid = AssetDatabase.AssetPathToGUID(folderPath);
            if (string.IsNullOrEmpty(guid)) return null;
            var existing = Find(guid);
            if (existing != null) return existing;

            string alias = aliasOverride;
            if (string.IsNullOrEmpty(alias))
                alias = string.IsNullOrEmpty(package) ? Path.GetFileName(folderPath) : package;

            string[] parts = folderPath.Split('/');
            bool inCategoryRoot = parts.Length >= 3 && Cats.RootCategory(parts[1]) >= 0;
            var e = new Entry
            {
                guid = guid,
                alias = alias,
                category = Guess(folderPath, package),
                catAuto = !inCategoryRoot,
                package = package ?? "",
                importedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm")
            };
            // 別のプロジェクトで同じフォルダを仕分け済みなら、その名前・カテゴリ・BOOTH情報を引き継ぐ
            Known.Apply(e);
            Data.entries.Add(e);
            _byGuid = null;
            return e;
        }

        public static bool IsGenericName(string name)
        {
            return GenericNames.Contains(name);
        }

        // 登録するのは「ショップ名フォルダ」か「その1つ下の商品名フォルダ」だけ。
        //   Assets/<ショップ>            …ショップ名フォルダでなければ、これを1商品として登録
        //   Assets/<ショップ>/<商品>     …ショップ名フォルダなら、1つ下を商品として登録
        //   Assets/@服/<ショップ>/<商品> …カテゴリフォルダの中は、1階層ずれるだけで同じ
        // それより深いフォルダは登録しない。
        static int BaseIndex(string[] parts)
        {
            return parts.Length > 1 && Cats.RootCategory(parts[1]) >= 0 ? 2 : 1;
        }

        /// <summary>そのパスに対して登録すべきフォルダ。null なら「ショップ名フォルダなので1つ下を商品にする」。</summary>
        public static string TargetPathOf(string path, Dictionary<string, bool> shopCache)
        {
            string[] parts = path.Split('/');
            int b = BaseIndex(parts);
            if (parts.Length <= b) return path;
            string shop = string.Join("/", parts, 0, b + 1);
            bool isShop = false;
            if (shopCache == null || !shopCache.TryGetValue(shop, out isShop))
            {
                isShop = IsShopLike(shop);
                if (shopCache != null) shopCache[shop] = isShop;
            }
            if (!isShop) return shop;
            if (parts.Length == b + 1) return null;
            return string.Join("/", parts, 0, b + 2);
        }

        /// <summary>ショップ名フォルダなら1つ下の商品ごとに、そうでなければそのフォルダを登録。新しく登録されたものを返す。</summary>
        public static List<Entry> RegisterSmart(string folderPath, string package)
        {
            var result = new List<Entry>();
            if (string.IsNullOrEmpty(folderPath) || !AssetDatabase.IsValidFolder(folderPath)) return result;

            string[] parts = folderPath.Split('/');
            int b = BaseIndex(parts);
            if (parts.Length <= b)
            {
                // カテゴリフォルダそのもの → 中のフォルダをそれぞれ処理
                foreach (var sub in AssetDatabase.GetSubFolders(folderPath))
                    result.AddRange(RegisterSmart(sub, package));
                return result;
            }

            string shopPath = string.Join("/", parts, 0, b + 1);
            string target = TargetPathOf(folderPath, null);
            if (target == null)
            {
                foreach (var sub in AssetDatabase.GetSubFolders(folderPath))
                    RegisterOne(sub, package, Path.GetFileName(sub), Path.GetFileName(shopPath), result);
                return result;
            }
            RegisterOne(target, package,
                target == folderPath ? null : Path.GetFileName(target),
                target == shopPath ? null : Path.GetFileName(shopPath), result);
            return result;
        }

        static void RegisterOne(string path, string package, string alias, string shop, List<Entry> result)
        {
            if (IsSharedFolder(path)) return;
            if (IsBundledProduct(path))
            {
                // Register under its own name, and keep it out of the result so it is not linked to this package's BOOTH item
                Register(path, null, Path.GetFileName(path));
                return;
            }
            bool existed = Find(AssetDatabase.AssetPathToGUID(path)) != null;
            var e = Register(path, package, alias);
            if (e == null || existed) return;
            if (!string.IsNullOrEmpty(shop)) e.shop = shop;
            result.Add(e);
        }

        /// <summary>深すぎる階層の登録を、ショップ／商品の階層にまとめ直す。変更した数を返す。</summary>
        public static int Normalize()
        {
            int changed = 0;
            var cache = new Dictionary<string, bool>();
            foreach (var en in Data.entries.ToList())
            {
                if (en.manual) continue;
                string path = PathOf(en);
                if (string.IsNullOrEmpty(path)) continue;
                string target = TargetPathOf(path, cache);
                if (target == path) continue;

                Data.entries.Remove(en);
                _byGuid = null;
                changed++;

                if (target == null)
                {
                    // ショップ名フォルダが1商品として登録されていた → 1つ下の商品に分ける
                    foreach (var sub in AssetDatabase.GetSubFolders(path))
                    {
                        var c = Register(sub, null, Path.GetFileName(sub));
                        if (c != null) Inherit(c, en, Path.GetFileName(path), false);
                    }
                }
                else
                {
                    // 深いフォルダが登録されていた → 上の商品フォルダにまとめる
                    var t = Register(target, null, Path.GetFileName(target));
                    if (t != null)
                    {
                        string[] tp = target.Split('/');
                        string shop = tp.Length > BaseIndex(tp) + 1 ? Path.GetFileName(Parent(target)) : null;
                        Inherit(t, en, shop, true);
                    }
                }
                Thumbs.Clear(en.guid);
            }
            _byGuid = null;
            return changed;
        }

        static void Inherit(Entry t, Entry from, string shop, bool takeBooth)
        {
            if (!string.IsNullOrEmpty(shop) && string.IsNullOrEmpty(t.shop)) t.shop = shop;
            if (Cats.IndexOf(t.category) == Cats.Unsorted && Cats.IndexOf(from.category) != Cats.Unsorted)
                t.category = from.category;
            if (string.IsNullOrEmpty(t.avatar)) t.avatar = from.avatar;
            if (!takeBooth || !string.IsNullOrEmpty(t.boothUrl) || string.IsNullOrEmpty(from.boothUrl)) return;

            // 深いフォルダに付いていた BOOTH の情報は、商品フォルダへ引き継ぐ
            t.boothUrl = from.boothUrl;
            t.blmSeen = from.blmSeen ?? new List<string>();
            string tpath = PathOf(t);
            if (!string.IsNullOrEmpty(from.alias) && (string.IsNullOrEmpty(t.alias) || t.alias == Path.GetFileName(tpath)))
                t.alias = from.alias;
            Thumbs.Copy(from.guid, t.guid);
        }

        /// <summary>直下にアセットが無く、商品名らしいサブフォルダだけが並ぶフォルダ＝ショップ名フォルダ</summary>
        public static bool IsShopLike(string path)
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(path))
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext == ".meta" || ext == ".txt" || ext == ".pdf" || ext == ".url" || ext == ".md") continue;
                    return false;
                }
                var subs = AssetDatabase.GetSubFolders(path);
                if (subs.Length == 0) return false;
                foreach (var s in subs)
                    if (GenericNames.Contains(Path.GetFileName(s))) return false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>BOOTH の商品情報（名前・カテゴリ・タグ・ショップ）を商品に反映する。手で付けた値は上書きしない。</summary>
        public static void ApplyBooth(Entry en, string id)
        {
            if (en == null || string.IsNullOrEmpty(id)) return;
            var info = BlmMeta.GetInfo(id);
            if (info == null) return;

            if (!string.IsNullOrEmpty(info.name))
            {
                string path = PathOf(en);
                string folderName = string.IsNullOrEmpty(path) ? "" : Path.GetFileName(path);
                bool auto = string.IsNullOrEmpty(en.alias) || en.alias == folderName ||
                            en.alias == en.package || en.alias == en.boothTitle || en.alias == info.name ||
                            (!string.IsNullOrEmpty(en.boothTitle) && en.alias == Titles.Clean(en.boothTitle));
                en.boothTitle = info.name;
                if (auto) en.alias = Titles.Clean(info.name);
            }

            string text = info.name + " " + info.tags;
            int cur = Cats.IndexOf(en.category);
            if (cur == Cats.Unsorted || en.catAuto)
            {
                int bc = MapBoothCategory(info.category, info.name, cur);
                if (bc >= 0)
                {
                    en.category = Cats.Names[bc];
                    en.catAuto = true;
                }
            }
            if (string.IsNullOrEmpty(en.shop) && !string.IsNullOrEmpty(info.shop)) en.shop = info.shop;
            if (string.IsNullOrEmpty(en.avatar)) en.avatar = Avatars.Detect(text);
        }

        static readonly string[] HairAccKeys = { "ヘアアクセ", "ヘアピン", "髪飾り", "hair acc", "hairpin", "hair pin", "ヘアゴム", "カチューシャ" };

        /// <summary>BOOTH のカテゴリ名 → このツールのカテゴリ番号（対応なしは -1）</summary>
        public static int MapBoothCategory(string boothCategory, string title, int current)
        {
            if (string.IsNullOrEmpty(boothCategory)) return -1;
            string c = boothCategory;
            title = title ?? "";
            bool hair = ContainsAny(title, HairKeys) && !ContainsAny(title, HairAccKeys);

            if (c.Contains("キャラクター")) return Cats.AvatarBase;
            if (c.Contains("衣装")) return Cats.Outfit;
            if (c.Contains("装飾品")) return hair ? Cats.Hair : Cats.Accessory;
            if (c.Contains("小道具")) return Cats.Gimmick;
            if (c.Contains("テクスチャ")) return Cats.Material;
            if (c.Contains("モーション") || c.Contains("アニメーション")) return Cats.Animation;
            if (c.Contains("環境") || c.Contains("ワールド")) return Cats.World;
            if (c.Contains("ツール") || c.Contains("システム"))
                return current == Cats.Shader || current == Cats.Tool ? -1 : Cats.Gimmick;
            if (c.Contains("3Dモデル") && hair) return Cats.Hair;
            return -1;
        }

        // ───── 自動仕分け ─────
        static bool AnyFile(string folder, string pattern)
        {
            try
            {
                return Directory.EnumerateFiles(folder, pattern, SearchOption.AllDirectories).Any();
            }
            catch
            {
                return false;
            }
        }

        static bool ContainsAny(string text, string[] keys)
        {
            foreach (var k in keys)
                if (text.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        static List<GameObject> SamplePrefabs(string folder, int max)
        {
            var result = new List<GameObject>();
            try
            {
                var paths = AssetDatabase.FindAssets("t:Prefab", new[] { folder })
                    .Concat(AssetDatabase.FindAssets("t:Model", new[] { folder }))
                    .Select(AssetDatabase.GUIDToAssetPath)
                    .Distinct()
                    .OrderBy(p => p.Length)
                    .Take(max);
                foreach (var p in paths)
                {
                    var go = AssetDatabase.LoadAssetAtPath<GameObject>(p);
                    if (go != null) result.Add(go);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] Prefabの確認に失敗: " + ex.Message);
            }
            return result;
        }

        public static string Guess(string folder, string extraName)
        {
            // カテゴリフォルダ（@服 など）の中にあるなら、そのカテゴリ
            string[] parts = folder.Split('/');
            if (parts.Length >= 3)
            {
                int rc = Cats.RootCategory(parts[1]);
                if (rc >= 0) return Cats.Names[rc];
            }

            string text = Path.GetFileName(folder) + " " + (extraName ?? "");
            bool prefab = AnyFile(folder, "*.prefab");
            bool model = AnyFile(folder, "*.fbx");
            bool cs = AnyFile(folder, "*.cs");
            bool shader = AnyFile(folder, "*.shader");

            if (!model && ContainsAny(text, ShaderKeys)) return Cats.Names[Cats.Shader];

            if (!prefab && !model)
            {
                if (shader) return Cats.Names[Cats.Shader];
                if (cs) return Cats.Names[Cats.Tool];
                if (AnyFile(folder, "*.png") || AnyFile(folder, "*.psd") || AnyFile(folder, "*.jpg") ||
                    AnyFile(folder, "*.tga") || AnyFile(folder, "*.mat"))
                    return Cats.Names[Cats.Material];
                if (AnyFile(folder, "*.anim") || AnyFile(folder, "*.controller"))
                    return Cats.Names[Cats.Animation];
                return Cats.Names[Cats.Unsorted];
            }

            var samples = SamplePrefabs(folder, 6);
            foreach (var go in samples)
                if (go.GetComponent("VRCAvatarDescriptor") != null)
                    return Cats.Names[Cats.AvatarBase];

            if (ContainsAny(text, HairKeys)) return Cats.Names[Cats.Hair];
            if (ContainsAny(text, AccKeys)) return Cats.Names[Cats.Accessory];

            foreach (var go in samples)
                if (go.GetComponentInChildren<SkinnedMeshRenderer>(true) != null)
                    return Cats.Names[Cats.Outfit];

            return Cats.Names[Cats.Unsorted];
        }

        // ───── 移動 ─────
        public static string Parent(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            int i = path.LastIndexOf('/');
            return i <= 0 ? "" : path.Substring(0, i);
        }

        static void EnsureFolder(string path)
        {
            if (string.IsNullOrEmpty(path) || AssetDatabase.IsValidFolder(path)) return;
            string parent = Parent(path);
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }

        public static bool CanMove(Entry en)
        {
            string cf = Cats.FolderFor(Cats.IndexOf(en.category));
            if (cf == null) return false;
            string src = PathOf(en);
            // Converted outfits stay where the converter put them
            if (string.IsNullOrEmpty(src) || InConvertedRoot(src)) return false;
            string root = "Assets/" + cf;
            if (src == root || src.StartsWith(root + "/", StringComparison.Ordinal)) return false;
            if (Parent(src) == "Assets")
            {
                string name = Path.GetFileName(src);
                if (name.StartsWith("@", StringComparison.Ordinal) || Cats.RootCategory(name) >= 0) return false;
            }
            return true;
        }

        public static bool MoveToCategory(Entry en)
        {
            if (!CanMove(en)) return false;
            string cf = Cats.FolderFor(Cats.IndexOf(en.category));
            string src = PathOf(en);
            string root = "Assets/" + cf;
            EnsureFolder(root);
            string dest = root + "/" + Path.GetFileName(src);
            if (AssetDatabase.IsValidFolder(dest) || File.Exists(dest))
                dest = AssetDatabase.GenerateUniqueAssetPath(dest);
            string err = AssetDatabase.MoveAsset(src, dest);
            if (!string.IsNullOrEmpty(err))
            {
                Debug.LogWarning("[アセットカタログ] 移動できませんでした: " + src + " → " + dest + "\n" + err);
                return false;
            }
            if (string.IsNullOrEmpty(en.originalPath)) en.originalPath = src;
            return true;
        }

        /// <summary>カードにまとめたフォルダを一緒に移動する（同じカテゴリのフォルダへ）</summary>
        public static int MoveGroup(Entry primary)
        {
            int n = 0;
            foreach (var m in Groups.Members(primary))
            {
                if (m != primary) m.category = primary.category;
                if (MoveToCategory(m)) n++;
            }
            return n;
        }

        public static void RestoreGroup(Entry primary)
        {
            foreach (var m in Groups.Members(primary)) Restore(m);
        }

        public static bool Restore(Entry en)
        {
            if (string.IsNullOrEmpty(en.originalPath)) return false;
            string cur = PathOf(en);
            if (string.IsNullOrEmpty(cur)) return false;
            string dest = en.originalPath;
            if (cur == dest)
            {
                en.originalPath = "";
                return true;
            }
            EnsureFolder(Parent(dest));
            if (AssetDatabase.IsValidFolder(dest) || File.Exists(dest))
                dest = AssetDatabase.GenerateUniqueAssetPath(dest);
            string err = AssetDatabase.MoveAsset(cur, dest);
            if (!string.IsNullOrEmpty(err))
            {
                Debug.LogWarning("[アセットカタログ] 元に戻せませんでした: " + cur + " → " + dest + "\n" + err);
                return false;
            }
            en.originalPath = "";
            return true;
        }
    }

    // ───────────────────────── 全プロジェクト共通の置き場 ─────────────────────────
    // BOOTH のサムネ・商品情報・BLM の索引・仕分け結果は、どの Unity プロジェクトからも同じものを使う。
    internal static class Shared
    {
        static string _dir;

        public static string Dir
        {
            get
            {
                if (_dir != null) return _dir;
                string d = null;
                try
                {
                    string b = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    if (!string.IsNullOrEmpty(b))
                    {
                        d = Path.Combine(b, "AssetCatalogTool");
                        Directory.CreateDirectory(d);
                    }
                }
                catch
                {
                    d = null;
                }
                if (d == null)
                {
                    d = "UserSettings/AssetCatalogShared"; // 共通の場所が使えないときはプロジェクト内
                    try
                    {
                        Directory.CreateDirectory(d);
                    }
                    catch
                    {
                        // 作れなくても読み書きの側で失敗を握りつぶす
                    }
                }
                _dir = d.Replace('\\', '/');
                return _dir;
            }
        }

        public static string ThumbDir
        {
            get
            {
                string d = Dir + "/thumbs";
                try
                {
                    Directory.CreateDirectory(d);
                }
                catch
                {
                    // 同上
                }
                return d;
            }
        }
    }

    // ───────────────────────── BOOTH の商品名を短い表示名にする ─────────────────────────
    internal static class Titles
    {
        const string OpenChars = "【[［《〈<＜(（";
        const string CloseChars = "】]］》〉>＞)）";
        const string OpenClass = @"【\[［《〈<＜\(（";
        const string CloseClass = @"】\]］》〉>＞\)）";

        static readonly Regex AnyBracket =
            new Regex("[" + OpenClass + "][^" + OpenClass + CloseClass + "]{0,40}[" + CloseClass + "]");
        static readonly Regex LeadBracket =
            new Regex(@"^\s*[" + OpenClass + "][^" + OpenClass + CloseClass + "]{0,40}[" + CloseClass + @"]\s*");
        static readonly Regex Splitter = new Regex(@"\s+/{1,3}\s+|\s*[／|｜]\s*");
        static readonly Regex Spaces = new Regex(@"\s+");
        static readonly Regex SymbolWrapped = new Regex(@"[★☆✦✧♡♥◆◇■□●]\s*[^★☆✦✧♡♥◆◇■□●\s]{1,12}\s*[★☆✦✧♡♥◆◇■□●]");

        static readonly string[] MetaKeys =
        {
            "対応", "アバター", "avatar", "sale", "セール", "off", "無料", "free", "vrchat", "vrc",
            "新作", "new", "3d", "オリジナル", "想定", "専用", "physbone", "modular", "割引", "期間限定", "更新"
        };

        static bool IsMeta(string bracket)
        {
            foreach (var k in MetaKeys)
                if (bracket.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        static bool IsMostlyAscii(string s)
        {
            int ascii = 0;
            foreach (char c in s)
                if (c < 128) ascii++;
            return ascii * 2 > s.Length;
        }

        static string TrimDecor(string s)
        {
            int a = 0, b = s.Length;
            while (a < b && !char.IsLetterOrDigit(s[a]) && "「『".IndexOf(s[a]) < 0 && OpenChars.IndexOf(s[a]) < 0) a++;
            while (b > a && !char.IsLetterOrDigit(s[b - 1]) && "」』!！?？".IndexOf(s[b - 1]) < 0 &&
                   CloseChars.IndexOf(s[b - 1]) < 0) b--;
            return s.Substring(a, b - a);
        }

        /// <summary>「【10 avatars】Ran Ponytail / ランポニーテール」→「Ran Ponytail」のように短くする</summary>
        public static string Clean(string title)
        {
            if (string.IsNullOrEmpty(title)) return title ?? "";
            try
            {
                string s = AnyBracket.Replace(title, m => IsMeta(m.Value) ? " " : m.Value);
                for (int i = 0; i < 3; i++)
                {
                    var m = LeadBracket.Match(s);
                    if (!m.Success || s.Length - m.Length < 2) break;
                    s = s.Substring(m.Length);
                }
                s = SymbolWrapped.Replace(s, m => IsMeta(m.Value) ? " " : m.Value);

                // 「Ran Ponytail / ランポニーテール」のように同じ名前の英語と日本語が並んでいるときだけ、前半を採用する。
                // 「シリーズ名 /// 商品名」のような場合は区別がつかなくなるので、そのまま残す。
                var parts = Splitter.Split(s).Select(TrimDecor).Where(t => t.Length >= 2).ToArray();
                if (parts.Length == 2 && IsMostlyAscii(parts[0]) != IsMostlyAscii(parts[1]))
                    s = parts[0];
                s = Spaces.Replace(TrimDecor(s), " ");
                return s.Length < 2 ? title.Trim() : s;
            }
            catch
            {
                return title.Trim();
            }
        }
    }

    // ───────────────────────── 対応アバターの推定 ─────────────────────────
    internal static class Avatars
    {
        // 先頭が表示名。以降は照合に使う文字列（英字は小文字）
        static readonly string[][] Builtin =
        {
            new[] { "LUMINA", "lumina", "ルミナ" }, new[] { "マヌカ", "manuka" }, new[] { "桔梗", "kikyo" },
            new[] { "セレスティア", "selestia" }, new[] { "しなの", "shinano" }, new[] { "真冬", "mafuyu" },
            new[] { "森羅", "shinra" }, new[] { "ルルネ", "rurune" }, new[] { "ライム" }, new[] { "水瀬", "minase" },
            new[] { "カリン", "karin" }, new[] { "瑞希", "mizuki" }, new[] { "チセ", "chise" }, new[] { "リーファ", "leefa" },
            new[] { "舞夜", "maiya" }, new[] { "ここあ", "kokoa" }, new[] { "イメリス", "imeris" }, new[] { "サフィー", "sapphy" },
            new[] { "ミルティナ", "miltina" }, new[] { "ルーナリット", "lunalitt" }, new[] { "愛莉", "airi" },
            new[] { "ラシューシャ", "lasyusha" }, new[] { "シフォン", "chiffon" }, new[] { "薄荷", "hakka" },
            new[] { "ウルフェリア", "wolferia" }, new[] { "竜胆", "rindo" }, new[] { "メリノ", "merino" },
            new[] { "ソフィナ", "sophina" }, new[] { "ハオラン", "haolan" }, new[] { "キプフェル", "kipfel" },
            new[] { "狐雪", "koyuki" }, new[] { "エミスティア", "emistia" }, new[] { "あまなつ", "amanatsu" },
            new[] { "ネメシス", "nemesis" }, new[] { "ゾメ", "zome" }, new[] { "ラスク", "rusk" }, new[] { "卯月", "uzuki" },
            new[] { "グルス", "grus" }, new[] { "ミーシェ", "mishe" }, new[] { "ヴェルニカ", "velnica" }, new[] { "マリシア", "maricia" },
            new[] { "幽狐", "yuko" }, new[] { "ルーシュカ", "rushka" }, new[] { "ニーヴィア", "nivia" }, new[] { "ユギ・ミヨ", "yugimiyo", "miyo" }
        };

        static List<string> _ownedNames;  // 持っているアバターの名前（フォルダ名・表示名）
        static List<string> _ownedKeys;   // ↑に加えて、内蔵リストで同じアバターを指す別表記

        public static void Invalidate()
        {
            _ownedNames = null;
            _ownedKeys = null;
        }

        static void EnsureOwned()
        {
            if (_ownedNames != null) return;
            var names = new List<string>();
            foreach (var en in Catalog.Data.entries)
            {
                if (Cats.IndexOf(en.category) != Cats.AvatarBase) continue;
                string p = Catalog.PathOf(en);
                if (string.IsNullOrEmpty(p)) continue;
                AddName(names, Path.GetFileName(p));
                AddName(names, en.alias);
            }
            var keys = new List<string>(names);
            foreach (var row in Builtin)
            {
                bool owned = false;
                foreach (var n in names)
                {
                    foreach (var pat in row)
                        if (n.IndexOf(pat, StringComparison.OrdinalIgnoreCase) >= 0) owned = true;
                }
                if (!owned) continue;
                foreach (var pat in row)
                    if (!keys.Contains(pat)) keys.Add(pat);
            }
            _ownedNames = names;
            _ownedKeys = keys;
        }

        static void AddName(List<string> list, string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            name = name.Trim();
            if (name.Length < 3 || name.Length > 24) return;
            if (!list.Contains(name)) list.Add(name);
        }

        /// <summary>アバター名から、照合に使う別表記の一覧</summary>
        public static List<string> KeysFor(string avatarName)
        {
            var keys = new List<string>();
            if (string.IsNullOrEmpty(avatarName)) return keys;
            string n = Regex.Replace(avatarName, @"\s*\(\d+\)$", "").Trim();
            keys.Add(n);
            foreach (var row in Builtin)
            {
                bool hit = false;
                foreach (var pat in row)
                    if (n.IndexOf(pat, StringComparison.OrdinalIgnoreCase) >= 0) hit = true;
                if (!hit) continue;
                foreach (var pat in row)
                    if (!keys.Contains(pat)) keys.Add(pat);
            }
            return keys;
        }

        /// <summary>文字列（ファイルのパスなど）に含まれるアバター名を全部返す（表示名に揃える）</summary>
        public static List<string> MatchAll(string text)
        {
            var hits = new List<string>();
            if (string.IsNullOrEmpty(text)) return hits;
            EnsureOwned();
            foreach (var row in Builtin)
                foreach (var pat in row)
                {
                    if (!ContainsWord(text, pat)) continue;
                    if (!hits.Contains(row[0])) hits.Add(row[0]);
                    break;
                }
            foreach (var n in _ownedNames)
            {
                if (!ContainsWord(text, n)) continue;
                if (hits.Any(h => n.IndexOf(h, StringComparison.OrdinalIgnoreCase) >= 0 || h.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                hits.Add(n);
            }
            return hits;
        }

        // 英字のアバター名は、別の単語の一部に当たらないよう前後が英字でないことを確かめる（例: "chise" と "chisel"）
        static bool ContainsWord(string text, string pat)
        {
            int i = 0;
            while ((i = text.IndexOf(pat, i, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                bool ascii = pat.All(c => c < 128);
                if (!ascii) return true;
                bool okL = i == 0 || !char.IsLetter(text[i - 1]) || text[i - 1] >= 128;
                int e = i + pat.Length;
                bool okR = e >= text.Length || !char.IsLetter(text[e]) || text[e] >= 128 || char.IsUpper(text[e]);
                if (okL && okR) return true;
                i = e;
            }
            return false;
        }

        public static bool IsOwned(string name)
        {
            return OwnedMatch(name);
        }

        /// <summary>持っているアバターに対応していそうか（BLM 未導入カードの印に使う）</summary>
        public static bool OwnedMatch(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            EnsureOwned();
            foreach (var k in _ownedKeys)
                if (text.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        /// <summary>商品名とタグから対応アバターを推定。多すぎる（汎用品）ときは空。</summary>
        public static string Detect(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            EnsureOwned();

            var hits = new List<string>();
            foreach (var row in Builtin)
            {
                foreach (var pat in row)
                {
                    if (text.IndexOf(pat, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    hits.Add(row[0]);
                    break;
                }
            }
            foreach (var n in _ownedNames)
            {
                if (text.IndexOf(n, StringComparison.OrdinalIgnoreCase) < 0) continue;
                bool dup = false;
                foreach (var h in hits)
                    if (n.IndexOf(h, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        h.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0) dup = true;
                if (!dup) hits.Add(n);
            }
            if (hits.Count == 0) return "";

            // 持っているアバターが含まれていれば、それだけを書く
            var mine = hits.Where(h => OwnedMatch(h)).ToList();
            if (mine.Count > 0) return string.Join("・", mine.Take(3).ToArray());
            return hits.Count <= 3 ? string.Join("・", hits.ToArray()) : "";
        }
    }

    // ───────────────────────── 仕分け結果を全プロジェクトで共有 ─────────────────────────
    // unitypackage のフォルダはどのプロジェクトでも同じ GUID になるので、GUID をキーに覚えておく。
    [Serializable]
    internal class KnownItem
    {
        public string guid = "";
        public string alias = "";
        public string category = "";
        public string avatar = "";
        public string shop = "";
        public string boothUrl = "";
        public string boothTitle = "";
    }

    [Serializable]
    internal class KnownData
    {
        public List<KnownItem> items = new List<KnownItem>();
    }

    internal static class Known
    {
        static Dictionary<string, KnownItem> _map;
        static bool _dirty;

        static string FilePath
        {
            get { return Shared.Dir + "/known.json"; }
        }

        static Dictionary<string, KnownItem> Read()
        {
            var map = new Dictionary<string, KnownItem>();
            try
            {
                if (File.Exists(FilePath))
                {
                    var data = JsonUtility.FromJson<KnownData>(File.ReadAllText(FilePath));
                    if (data != null && data.items != null)
                        foreach (var it in data.items)
                            if (it != null && !string.IsNullOrEmpty(it.guid)) map[it.guid] = it;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] 共有の仕分け情報を読めませんでした: " + ex.Message);
            }
            return map;
        }

        /// <summary>新しく登録した商品に、以前の仕分け結果があれば反映する</summary>
        public static bool Apply(Entry e)
        {
            if (_map == null) _map = Read();
            string path = AssetDatabase.GUIDToAssetPath(e.guid);
            if (Catalog.IsSharedFolder(path)) return false;
            KnownItem k;
            if (!_map.TryGetValue(e.guid, out k)) return false;
            if (!string.IsNullOrEmpty(k.alias)) e.alias = k.alias;
            if (!string.IsNullOrEmpty(k.category) && Cats.IndexOf(k.category) != Cats.Unsorted)
            {
                e.category = k.category;
                e.catAuto = false;
            }
            if (!string.IsNullOrEmpty(k.avatar)) e.avatar = k.avatar;
            if (!string.IsNullOrEmpty(k.shop)) e.shop = k.shop;
            if (!string.IsNullOrEmpty(k.boothUrl)) e.boothUrl = k.boothUrl;
            if (!string.IsNullOrEmpty(k.boothTitle)) e.boothTitle = k.boothTitle;
            return true;
        }

        public static void MarkDirty()
        {
            _dirty = true;
        }

        /// <summary>このプロジェクトの仕分け結果を共有ファイルへ書き出す（他プロジェクトの分は残す）</summary>
        public static void Flush()
        {
            if (!_dirty) return;
            _dirty = false;
            try
            {
                var map = Read(); // 別の Unity が書いた分を消さないよう、毎回読み直してから足す
                // Shared folders (TextMesh Pro...) have the same GUID in every project: forget what older versions stored for them
                foreach (var g in map.Keys.ToList())
                    if (Catalog.IsSharedFolder(AssetDatabase.GUIDToAssetPath(g))) map.Remove(g);
                foreach (var e in Catalog.Data.entries)
                {
                    if (string.IsNullOrEmpty(e.guid) || Catalog.IsSharedFolder(Catalog.PathOf(e))) continue;
                    map[e.guid] = new KnownItem
                    {
                        guid = e.guid,
                        alias = e.alias ?? "",
                        category = e.category ?? "",
                        avatar = e.avatar ?? "",
                        shop = e.shop ?? "",
                        boothUrl = e.boothUrl ?? "",
                        boothTitle = e.boothTitle ?? ""
                    };
                }
                var data = new KnownData { items = map.Values.ToList() };
                File.WriteAllText(FilePath, JsonUtility.ToJson(data));
                _map = map;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] 共有の仕分け情報を保存できませんでした: " + ex.Message);
            }
        }
    }

    // ───────────────────────── 棚（旧アバター棚のデータをそのまま使う） ─────────────────────────
    [Serializable]
    internal class Shelf
    {
        public string name = "新しい棚";
        public Color color = Color.cyan;
        public bool open = true;
        public List<string> guids = new List<string>();
    }

    [Serializable]
    internal class ShelfData
    {
        public List<Shelf> shelves = new List<Shelf>();
        public List<string> recent = new List<string>();
        public bool colorProject = true;
    }

    internal static class ShelfStore
    {
        const string FilePath = "ProjectSettings/AvatarShelf.json";
        const int RecentMax = 60;
        static ShelfData _data;

        public static ShelfData Data
        {
            get
            {
                if (_data == null) Load();
                return _data;
            }
        }

        static void Load()
        {
            _data = null;
            try
            {
                if (File.Exists(FilePath))
                    _data = JsonUtility.FromJson<ShelfData>(File.ReadAllText(FilePath));
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] 棚の読み込みに失敗しました: " + ex.Message);
            }
            if (_data == null) _data = new ShelfData();
            if (_data.shelves == null) _data.shelves = new List<Shelf>();
            if (_data.recent == null) _data.recent = new List<string>();
            _data.shelves.RemoveAll(s => s == null);
            foreach (var s in _data.shelves)
                if (s.guids == null) s.guids = new List<string>();
        }

        public static void Save()
        {
            if (_data == null) return;
            try
            {
                File.WriteAllText(FilePath, JsonUtility.ToJson(_data, true));
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] 棚の保存に失敗しました: " + ex.Message);
            }
        }

        public static void PushRecent(string guid)
        {
            var r = Data.recent;
            r.Remove(guid);
            r.Insert(0, guid);
            if (r.Count > RecentMax) r.RemoveRange(RecentMax, r.Count - RecentMax);
        }
    }

    // ───────────────────────── サムネ画像 ─────────────────────────
    //  "blm_<商品ID>" … BOOTH の商品画像。全プロジェクト共通の場所に置く
    //  それ以外(guid) … その商品に手で設定した画像。プロジェクト内に置く
    internal static class Thumbs
    {
        const string LocalDir = "UserSettings/AssetCatalogThumbs";
        const int MaxSize = 256;
        static readonly Dictionary<string, Texture2D> _cache = new Dictionary<string, Texture2D>();

        static string FileOf(string key)
        {
            if (key.StartsWith("blm_", StringComparison.Ordinal))
                return Shared.ThumbDir + "/" + key.Substring(4) + ".png";
            return LocalDir + "/" + key + ".png";
        }

        public static bool Exists(string key)
        {
            return File.Exists(FileOf(key));
        }

        public static Texture2D Get(string key)
        {
            Texture2D t;
            if (_cache.TryGetValue(key, out t)) return t;
            t = null;
            string f = FileOf(key);
            if (File.Exists(f))
            {
                try
                {
                    t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    t.hideFlags = HideFlags.HideAndDontSave;
                    if (!t.LoadImage(File.ReadAllBytes(f)))
                    {
                        UnityEngine.Object.DestroyImmediate(t);
                        t = null;
                    }
                }
                catch
                {
                    t = null;
                }
            }
            _cache[key] = t;
            return t;
        }

        /// <summary>商品カード用: 手で設定した画像 → BOOTH の商品画像 の順</summary>
        public static Texture2D ForEntry(Entry en)
        {
            var t = Get(en.guid);
            if (t != null) return t;
            string id = Blm.IdOf(en.boothUrl);
            return id == null ? null : Get("blm_" + id);
        }

        static void Forget(string key)
        {
            Texture2D old;
            if (_cache.TryGetValue(key, out old) && old != null) UnityEngine.Object.DestroyImmediate(old);
            _cache.Remove(key);
        }

        public static bool SetFromBytes(string key, byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return false;
            Texture2D src = null;
            try
            {
                src = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!src.LoadImage(bytes)) return false;

                int w = src.width, h = src.height;
                float s = Mathf.Min(1f, (float)MaxSize / Mathf.Max(w, h));
                int nw = Mathf.Max(1, Mathf.RoundToInt(w * s));
                int nh = Mathf.Max(1, Mathf.RoundToInt(h * s));

                var rt = RenderTexture.GetTemporary(nw, nh, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                var prev = RenderTexture.active;
                Graphics.Blit(src, rt);
                RenderTexture.active = rt;
                var dst = new Texture2D(nw, nh, TextureFormat.RGBA32, false);
                dst.hideFlags = HideFlags.HideAndDontSave;
                dst.ReadPixels(new Rect(0, 0, nw, nh), 0, 0);
                dst.Apply();
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);

                string file = FileOf(key);
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllBytes(file, dst.EncodeToPNG());

                Forget(key);
                _cache[key] = dst;
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] サムネの保存に失敗: " + ex.Message);
                return false;
            }
            finally
            {
                if (src != null) UnityEngine.Object.DestroyImmediate(src);
            }
        }

        public static bool Copy(string fromKey, string toKey)
        {
            try
            {
                if (!File.Exists(FileOf(fromKey))) return false;
                string to = FileOf(toKey);
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                File.Copy(FileOf(fromKey), to, true);
                Forget(toKey);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static void Clear(string key)
        {
            Forget(key);
            try
            {
                string f = FileOf(key);
                if (File.Exists(f)) File.Delete(f);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] サムネの削除に失敗: " + ex.Message);
            }
        }

        /// <summary>旧バージョンがプロジェクト内に保存した BOOTH 画像を、共通の場所へ写す</summary>
        public static void MigrateLocal()
        {
            try
            {
                if (!Directory.Exists(LocalDir)) return;
                foreach (var f in Directory.GetFiles(LocalDir, "blm_*.png"))
                {
                    string id = Path.GetFileNameWithoutExtension(f).Substring(4);
                    string dest = Shared.ThumbDir + "/" + id + ".png";
                    if (!File.Exists(dest)) File.Copy(f, dest);
                    Forget("blm_" + id);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] サムネの移行に失敗: " + ex.Message);
            }
        }
    }

    // ───────────────────────── BOOTH の商品情報キャッシュ（全プロジェクト共通） ─────────────────────────
    internal class BoothInfo
    {
        public string name = "";
        public string category = "";
        public string tags = "";
        public string shop = "";
        public bool full; // カテゴリやタグまで取得済み
    }

    internal static class BlmMeta
    {
        const string LegacyFile = "UserSettings/AssetCatalogBlmMeta.txt";
        static Dictionary<string, BoothInfo> _map;
        static bool _dirty;

        static string FilePath
        {
            get { return Shared.Dir + "/booth_meta.txt"; }
        }

        static string San(string s)
        {
            return string.IsNullOrEmpty(s) ? "" : s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
        }

        static void Load()
        {
            _map = new Dictionary<string, BoothInfo>();
            try
            {
                if (File.Exists(FilePath))
                {
                    foreach (var line in File.ReadAllLines(FilePath))
                    {
                        string[] c = line.Split('\t');
                        if (c.Length < 2 || c[0].Length == 0) continue;
                        _map[c[0]] = new BoothInfo
                        {
                            name = c[1],
                            category = c.Length > 2 ? c[2] : "",
                            tags = c.Length > 3 ? c[3] : "",
                            shop = c.Length > 4 ? c[4] : "",
                            full = c.Length > 5 && c[5] == "1"
                        };
                    }
                }
                // 旧バージョン（商品名だけ・プロジェクト内）の分を引き継ぐ
                if (File.Exists(LegacyFile))
                {
                    foreach (var line in File.ReadAllLines(LegacyFile))
                    {
                        int t = line.IndexOf('\t');
                        if (t <= 0) continue;
                        string id = line.Substring(0, t);
                        if (_map.ContainsKey(id)) continue;
                        _map[id] = new BoothInfo { name = line.Substring(t + 1) };
                        _dirty = true;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] 商品情報キャッシュの読み込みに失敗: " + ex.Message);
            }
        }

        public static BoothInfo GetInfo(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            if (_map == null) Load();
            BoothInfo i;
            return _map.TryGetValue(id, out i) ? i : null;
        }

        public static string Get(string id)
        {
            var i = GetInfo(id);
            return i == null || i.name.Length == 0 ? null : i.name;
        }

        public static bool HasFull(string id)
        {
            var i = GetInfo(id);
            return i != null && i.full;
        }

        public static void Set(string id, string name, string category, string tags, string shop)
        {
            if (string.IsNullOrEmpty(id)) return;
            if (_map == null) Load();
            _map[id] = new BoothInfo
            {
                name = San(name),
                category = San(category),
                tags = San(tags),
                shop = San(shop),
                full = true
            };
            _dirty = true;
        }

        /// <summary>BLM のデータベースから。内容が同じなら何もしない</summary>
        public static void SetIfChanged(string id, string name, string category, string tags, string shop)
        {
            if (_map == null) Load();
            BoothInfo cur;
            if (_map.TryGetValue(id, out cur) && cur.full && cur.name == San(name) && cur.category == San(category) &&
                cur.tags == San(tags) && cur.shop == San(shop)) return;
            Set(id, name, category, tags, shop);
        }

        public static void SaveIfDirty()
        {
            if (!_dirty || _map == null) return;
            _dirty = false;
            try
            {
                File.WriteAllLines(FilePath, _map.Select(kv =>
                    kv.Key + "\t" + kv.Value.name + "\t" + kv.Value.category + "\t" + kv.Value.tags + "\t" +
                    kv.Value.shop + "\t" + (kv.Value.full ? "1" : "0")).ToArray());
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] 商品情報キャッシュの保存に失敗: " + ex.Message);
            }
        }
    }

    // ───────────────────────── BOOTH から商品情報と画像を取得 ─────────────────────────
#pragma warning disable 0649 // JsonUtility が値を入れるフィールド
    [Serializable]
    internal class BoothImage
    {
        public string original;
        public string resized;
    }

    [Serializable]
    internal class BoothCategory
    {
        public string name;
    }

    [Serializable]
    internal class BoothTag
    {
        public string name;
    }

    [Serializable]
    internal class BoothShop
    {
        public string name;
    }

    [Serializable]
    internal class BoothItem
    {
        public string name;
        public BoothImage[] images;
        public BoothCategory category;
        public BoothTag[] tags;
        public BoothShop shop;
    }
#pragma warning restore 0649

    internal static class BoothFetcher
    {
        class Job
        {
            public string id;
            public Entry en; // null なら「BLM 未導入」カード用
        }

        const int MaxBlmQueue = 30;
        static readonly List<Job> _queue = new List<Job>();
        static readonly HashSet<string> _blmPending = new HashSet<string>();
        static readonly Queue<string> _bulk = new Queue<string>(); // 「全商品の情報をまとめて取得」用
        public static readonly HashSet<string> Failed = new HashSet<string>();

        static UnityWebRequest _req;
        static int _stage;
        static Job _job;
        static int _total, _ok, _sinceSave;
        static string _last = "";

        /// <summary>商品へのリンク分が全部終わったときに1回だけ呼ばれる</summary>
        public static Action<string> Done;

        public static int BulkRemaining
        {
            get { return _bulk.Count; }
        }

        static UnityWebRequest MakeGet(string url)
        {
            var r = UnityWebRequest.Get(url);
            r.timeout = 20;
            try
            {
                r.SetRequestHeader("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) UnityEditor");
                if (url.Contains("pximg.net")) r.SetRequestHeader("Referer", "https://booth.pm/");
            }
            catch
            {
                // 設定できない環境ではそのまま送る
            }
            return r;
        }

        public static void Start(Entry en, string url, Action<string> done)
        {
            string id = Blm.IdOf(url);
            if (id == null)
            {
                done("BOOTHの商品URLをコピーしてから実行してください");
                return;
            }
            en.boothUrl = "https://booth.pm/ja/items/" + id;
            Done = done;
            EnqueueEntry(en);
        }

        public static void EnqueueEntry(Entry en)
        {
            string id = en == null ? null : Blm.IdOf(en.boothUrl);
            if (id == null) return;
            foreach (var j in _queue)
                if (j.en == en) return; // 同じ商品を二重に取りに行かない
            if (_job != null && _job.en == en) return;
            _queue.Add(new Job { id = id, en = en });
            _total++;
            Pump();
        }

        public static void EnqueueBlm(string id)
        {
            if (string.IsNullOrEmpty(id) || _blmPending.Contains(id) || Failed.Contains(id)) return;
            _blmPending.Add(id);
            _queue.Add(new Job { id = id });

            // 素早くスクロールしたときは古い順に捨てて、いま見えているものを優先する
            int blmCount = 0;
            foreach (var j in _queue)
                if (j.en == null) blmCount++;
            if (blmCount > MaxBlmQueue)
            {
                int first = _queue.FindIndex(j => j.en == null);
                if (first >= 0)
                {
                    _blmPending.Remove(_queue[first].id);
                    _queue.RemoveAt(first);
                }
            }
            Pump();
        }

        public static void StartBulk(IEnumerable<string> ids)
        {
            foreach (var id in ids)
                if (!string.IsNullOrEmpty(id) && !Failed.Contains(id) && !_bulk.Contains(id)) _bulk.Enqueue(id);
            Pump();
        }

        public static void CancelBulk()
        {
            _bulk.Clear();
        }

        static bool Complete(string id)
        {
            return BlmMeta.HasFull(id) && Thumbs.Exists("blm_" + id);
        }

        static void Pump()
        {
            if (_req != null) return;
            while (PumpOne())
            {
                // BLM のデータだけで済んだものは、続けて次へ
            }
        }

        /// <summary>次の1件を処理する。ネットに行かずに済んだら true（続けて次を処理する）</summary>
        static bool PumpOne()
        {
            _job = null;
            int idx = _queue.FindIndex(j => j.en != null);   // 商品へのリンクを最優先
            if (idx < 0 && _queue.Count > 0) idx = _queue.Count - 1; // 次に、いま見えている未導入カード
            if (idx >= 0)
            {
                _job = _queue[idx];
                _queue.RemoveAt(idx);
            }
            else
            {
                while (_bulk.Count > 0 && _job == null) // 最後に、まとめて取得の分
                {
                    string id = _bulk.Dequeue();
                    if (!Complete(id)) _job = new Job { id = id };
                }
            }

            if (_job == null)
            {
                EditorApplication.update -= Poll;
                BlmMeta.SaveIfDirty();
                if (_total > 0)
                {
                    Catalog.Save();
                    string msg = _total == 1
                        ? _last
                        : "BOOTHから " + _ok + " / " + _total + " 件の情報を取得しました";
                    _total = 0;
                    _ok = 0;
                    _last = "";
                    var d = Done;
                    Done = null;
                    if (d != null) d(msg);
                }
                AssetCatalogWindow.RepaintIfOpen();
                return false;
            }

            // BLM のデータベースにある商品は、BOOTH の商品ページに問い合わせない（名前・カテゴリ・サムネURLが分かっている）
            var dbItem = BlmData.Item(_job.id);
            if (dbItem != null)
            {
                if (_job.en != null) Catalog.ApplyBooth(_job.en, _job.id);
                if (Thumbs.Exists("blm_" + _job.id) || string.IsNullOrEmpty(dbItem.thumbUrl))
                {
                    Record(Thumbs.Exists("blm_" + _job.id), "BLM の情報を使いました");
                    return true;
                }
                _stage = 1;
                _req = MakeGet(dbItem.thumbUrl);
                _req.SendWebRequest();
                EditorApplication.update -= Poll;
                EditorApplication.update += Poll;
                return false;
            }

            _stage = 0;
            _req = MakeGet("https://booth.pm/ja/items/" + _job.id + ".json");
            _req.SendWebRequest();
            EditorApplication.update -= Poll;
            EditorApplication.update += Poll;
            return false;
        }

        public static void ClearFailed()
        {
            Failed.Clear();
        }

        static void ItemDone(bool ok, string message)
        {
            Record(ok, message);
            Pump();
        }

        static void Record(bool ok, string message)
        {
            if (_job != null)
            {
                if (_job.en != null)
                {
                    if (ok) _ok++;
                    _last = message;
                }
                else
                {
                    _blmPending.Remove(_job.id);
                    if (!ok) Failed.Add(_job.id);
                }
            }
            _job = null;
            if (++_sinceSave >= 25)
            {
                _sinceSave = 0;
                BlmMeta.SaveIfDirty(); // まとめて取得の途中で Unity を閉じても、取得済みの分は残す
            }
            AssetCatalogWindow.RepaintIfOpen();
        }

        static void Poll()
        {
            if (_req == null)
            {
                Pump();
                return;
            }
            if (!_req.isDone) return;

            var req = _req;
            _req = null;

            if (req.result != UnityWebRequest.Result.Success)
            {
                string err = req.error;
                req.Dispose();
                ItemDone(false, "BOOTHから取得できませんでした: " + err);
                return;
            }

            if (_stage == 0)
            {
                BoothItem item = null;
                try
                {
                    item = JsonUtility.FromJson<BoothItem>(req.downloadHandler.text);
                }
                catch
                {
                    item = null;
                }
                req.Dispose();

                if (item == null || _job == null || string.IsNullOrEmpty(item.name))
                {
                    ItemDone(false, "BOOTHの商品情報を読み取れませんでした");
                    return;
                }

                string tags = "";
                if (item.tags != null)
                    tags = string.Join(",", item.tags.Where(t => t != null && !string.IsNullOrEmpty(t.name))
                        .Select(t => t.name).ToArray());
                BlmMeta.Set(_job.id, item.name,
                    item.category != null ? item.category.name : "",
                    tags,
                    item.shop != null ? item.shop.name : "");
                if (_job.en != null) Catalog.ApplyBooth(_job.en, _job.id);

                if (Thumbs.Exists("blm_" + _job.id))
                {
                    ItemDone(true, "BOOTHから情報を取得しました");
                    return;
                }

                string img = null;
                if (item.images != null && item.images.Length > 0 && item.images[0] != null)
                    img = item.images[0].original;
                if (string.IsNullOrEmpty(img))
                {
                    ItemDone(false, "商品画像が見つかりませんでした（名前だけ取得）");
                    return;
                }

                _stage = 1;
                _req = MakeGet(img);
                _req.SendWebRequest();
                return;
            }

            byte[] bytes = req.downloadHandler.data;
            req.Dispose();
            bool ok = _job != null && Thumbs.SetFromBytes("blm_" + _job.id, bytes);
            ItemDone(ok, ok ? "BOOTHからサムネを取得しました" : "画像を読み込めませんでした");
        }
    }

    // ───────────────────────── BOOTH Library Manager 連携 ─────────────────────────
    // BLM の保存フォルダは  <保存先>/b<BOOTH商品ID>/<解凍フォルダ>/…/xxx.unitypackage  という構成。（読み取りのみ）
    internal static class Blm
    {
        const string RootKey = "AssetCatalogTool.BlmRoot";
        const string DefaultRoot = ""; // BLM の設定から読むので固定パスは持たない

        static string CacheFile
        {
            get { return Shared.Dir + "/blm_index.txt"; }
        }

        class Item
        {
            public string id;
            public string path;
            public string key;     // unitypackage のファイル名（正規化）
            public string dirKey;  // 解凍フォルダ名（正規化）
            public string display; // 解凍フォルダ名（そのまま）
        }

        static List<Item> _items;
        static HashSet<string> _scanned; // スキャン済みの商品ID（unitypackage が無いものも含む）
        static List<string> _ids;

        public static string Root
        {
            get
            {
                string r = EditorPrefs.GetString(RootKey, "");
                if (string.IsNullOrEmpty(r))
                {
                    // BLM の設定にある保存先を使う
                    var db = BlmData.Db;
                    if (db != null && !string.IsNullOrEmpty(db.ItemDirectory) && Directory.Exists(db.ItemDirectory)) r = db.ItemDirectory;
                }
                if (string.IsNullOrEmpty(r) && Directory.Exists(DefaultRoot)) r = DefaultRoot;
                return r;
            }
            set
            {
                EditorPrefs.SetString(RootKey, value ?? "");
                _items = null;
                _scanned = null;
                _ids = null;
                try
                {
                    if (File.Exists(CacheFile)) File.Delete(CacheFile);
                }
                catch
                {
                    // 消せなくても再スキャンで上書きされる
                }
            }
        }

        public static bool Available
        {
            get
            {
                string r = Root;
                return !string.IsNullOrEmpty(r) && Directory.Exists(r);
            }
        }

        public static bool Loaded
        {
            get { return _items != null; }
        }

        public static string IdOf(string boothUrl)
        {
            var m = Regex.Match(boothUrl ?? "", @"items/(\d+)");
            return m.Success ? m.Groups[1].Value : null;
        }

        static string Norm(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = Regex.Replace(s, @"\s*\(\d+\)$", "");
            var sb = new System.Text.StringBuilder();
            foreach (char c in s.ToLowerInvariant())
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            return sb.ToString();
        }

        static Item Make(string id, string fullPath)
        {
            string p = fullPath.Replace('\\', '/');
            string marker = "/b" + id + "/";
            int i = p.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            string rel = i >= 0 ? p.Substring(i + marker.Length) : Path.GetFileName(p);
            string first = Path.GetFileNameWithoutExtension(rel.Split('/')[0]);
            return new Item
            {
                id = id,
                path = fullPath,
                key = Norm(Path.GetFileNameWithoutExtension(p)),
                dirKey = Norm(first),
                display = first
            };
        }

        static void ScanDir(string id, string dir)
        {
            _scanned.Add(id);
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*.unitypackage", SearchOption.AllDirectories))
                    _items.Add(Make(id, f));
            }
            catch
            {
                // 読めないフォルダは飛ばす
            }
        }

        static string[] ItemDirs()
        {
            try
            {
                return Directory.GetDirectories(Root)
                    .Where(d => Regex.IsMatch(Path.GetFileName(d), @"^b\d+$")).ToArray();
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] BLMフォルダを読めませんでした: " + ex.Message);
                return new string[0];
            }
        }

        static void SaveCache()
        {
            try
            {
                var lines = new List<string>();
                var withItems = new HashSet<string>();
                foreach (var it in _items)
                {
                    lines.Add(it.id + "\t" + it.path);
                    withItems.Add(it.id);
                }
                foreach (var id in _scanned)
                    if (!withItems.Contains(id)) lines.Add(id + "\t");
                File.WriteAllLines(CacheFile, lines.ToArray());
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] BLM索引の保存に失敗: " + ex.Message);
            }
        }

        /// <summary>全部スキャンし直す</summary>
        public static int Rescan()
        {
            _items = new List<Item>();
            _scanned = new HashSet<string>();
            _ids = null;
            if (!Available) return 0;
            try
            {
                var dirs = ItemDirs();
                for (int i = 0; i < dirs.Length; i++)
                {
                    if (i % 10 == 0)
                        EditorUtility.DisplayProgressBar("BLMフォルダをスキャン中", Path.GetFileName(dirs[i]), (float)i / dirs.Length);
                    ScanDir(Path.GetFileName(dirs[i]).Substring(1), dirs[i]);
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            SaveCache();
            return _items.Count;
        }

        static void EnsureLoaded()
        {
            if (_items != null) return;
            if (!File.Exists(CacheFile))
            {
                Rescan();
                return;
            }
            _items = new List<Item>();
            _scanned = new HashSet<string>();
            _ids = null;
            try
            {
                foreach (var line in File.ReadAllLines(CacheFile))
                {
                    int t = line.IndexOf('\t');
                    if (t <= 0) continue;
                    string id = line.Substring(0, t);
                    _scanned.Add(id);
                    string path = line.Substring(t + 1);
                    if (path.Length > 0) _items.Add(Make(id, path));
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] BLM索引の読み込みに失敗: " + ex.Message);
            }
        }

        /// <summary>新しく増えた商品フォルダだけ追加でスキャンする（軽い）</summary>
        public static void Refresh()
        {
            if (!Available) return;
            EnsureLoaded();
            bool changed = false;
            try
            {
                var dirs = ItemDirs();
                for (int i = 0; i < dirs.Length; i++)
                {
                    string id = Path.GetFileName(dirs[i]).Substring(1);
                    if (_scanned.Contains(id)) continue;
                    EditorUtility.DisplayProgressBar("BLMの新しい商品をスキャン中", Path.GetFileName(dirs[i]), (float)i / dirs.Length);
                    ScanDir(id, dirs[i]);
                    changed = true;
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            if (!changed) return;
            _ids = null;
            _normNames = null;
            SaveCache();
        }

        /// <summary>unitypackage を持つ商品IDの一覧（新しい商品が先）</summary>
        public static List<string> Ids
        {
            get
            {
                if (_ids != null) return _ids;
                EnsureLoaded();
                _ids = _items.Select(it => it.id).Distinct()
                    .OrderByDescending(id => id.Length).ThenByDescending(id => id, StringComparer.Ordinal).ToList();
                return _ids;
            }
        }

        public static string DisplayOf(string id)
        {
            EnsureLoaded();
            foreach (var it in _items)
                if (it.id == id) return it.display;
            return "b" + id;
        }

        /// <summary>その商品のいまの unitypackage 一覧（保存フォルダを直接見る）</summary>
        public static List<string> LivePaths(string id)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(id) || !Available) return list;
            string dir = Path.Combine(Root, "b" + id);
            try
            {
                if (Directory.Exists(dir))
                    list.AddRange(Directory.EnumerateFiles(dir, "*.unitypackage", SearchOption.AllDirectories));
            }
            catch
            {
                // 読めなければ空のまま
            }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        public static List<string> LiveNames(string id)
        {
            return LivePaths(id).Select(p => Path.GetFileName(p).ToLowerInvariant()).Distinct().ToList();
        }

        /// <summary>unitypackage 名が一致する商品ID。複数の商品に当たる場合は null。</summary>
        public static string FindByPackage(string package)
        {
            if (string.IsNullOrEmpty(package) || !Available) return null;
            EnsureLoaded();
            string k = Norm(package);
            if (k.Length == 0) return null;
            var ids = new HashSet<string>();
            foreach (var it in _items)
                if (it.key == k) ids.Add(it.id);
            return ids.Count == 1 ? ids.First() : null;
        }

        /// <summary>フォルダ名から推定。ちょうど1商品に絞れたときだけ返す。</summary>
        public static string FindFuzzy(string folderName)
        {
            return FindByName(folderName, 5, true);
        }

        static string FindByName(string name, int minLen, bool contain)
        {
            if (!Available) return null;
            EnsureLoaded();
            string n = Norm(name);
            if (n.Length < minLen) return null;
            var ids = new HashSet<string>();
            foreach (var it in _items)
            {
                if (Hit(it.key, n, contain) || Hit(it.dirKey, n, contain)) ids.Add(it.id);
                if (ids.Count > 1) return null;
            }
            return ids.Count == 1 ? ids.First() : null;
        }

        static bool Hit(string k, string n, bool contain)
        {
            if (string.IsNullOrEmpty(k) || k.Length < 5) return false;
            if (k == n) return true;
            return contain && (k.Contains(n) || n.Contains(k));
        }

        /// <summary>
        /// 商品フォルダに対応する BOOTH 商品ID。フォルダ名で当たらなければ、
        /// 中の階層のフォルダ名も照合に使う（登録はしない。照合の手がかりにするだけ）。
        /// </summary>
        public static string FindForFolder(string path)
        {
            string id = FindFuzzy(Path.GetFileName(path));
            if (id != null) return id;

            var ids = new HashSet<string>();
            try
            {
                int n = 0;
                foreach (var d in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories))
                {
                    if (++n > 400) break;
                    string name = Path.GetFileName(d);
                    if (Catalog.IsGenericName(name)) continue;
                    // 中の階層は誤爆しやすいので、完全一致か、十分長い名前の部分一致だけ採用する
                    string hit = FindByName(name, 6, false) ?? FindByName(name, 10, true);
                    if (hit == null) continue;
                    ids.Add(hit);
                    if (ids.Count > 1) return null;
                }
            }
            catch
            {
                // 読めなければ当たり無し
            }
            return ids.Count == 1 ? ids.First() : null;
        }

        public static string FolderOf(string id)
        {
            if (string.IsNullOrEmpty(id) || !Available) return null;
            string dir = Path.Combine(Root, "b" + id);
            return Directory.Exists(dir) ? dir : null;
        }

        /// <summary>商品を BOOTH の商品IDに結び付け、名前とサムネを付ける（自動・推定）</summary>
        public static void ApplyTo(Entry en, string id)
        {
            BlmLink.SetLink(en, id, BlmLink.ConfGuess, false);
        }

        /// <summary>BLM フォルダの全 unitypackage（商品ID, パス）</summary>
        public static List<KeyValuePair<string, string>> AllPackages()
        {
            var list = new List<KeyValuePair<string, string>>();
            if (!Available) return list;
            EnsureLoaded();
            foreach (var it in _items) list.Add(new KeyValuePair<string, string>(it.id, it.path));
            return list;
        }

        static Dictionary<string, List<string>> _normNames;

        /// <summary>照合用：その商品の unitypackage 名・解凍フォルダ名（正規化済み）</summary>
        public static List<string> NormNamesOf(string id)
        {
            if (_normNames == null)
            {
                _normNames = new Dictionary<string, List<string>>();
                if (Available)
                {
                    EnsureLoaded();
                    foreach (var it in _items)
                    {
                        List<string> l;
                        if (!_normNames.TryGetValue(it.id, out l)) _normNames[it.id] = l = new List<string>();
                        string a = BlmDb.Norm(Path.GetFileNameWithoutExtension(it.path));
                        string b = BlmDb.Norm(System.Text.RegularExpressions.Regex.Replace(it.display ?? "", @"\s*\(\d+\)$", ""));
                        if (a.Length > 0 && !l.Contains(a)) l.Add(a);
                        if (b.Length > 0 && !l.Contains(b)) l.Add(b);
                    }
                }
            }
            List<string> r;
            return _normNames.TryGetValue(id, out r) ? r : null;
        }
    }

    /// <summary>When a converter (Mochifitter) writes a new outfit, add it to the catalog</summary>
    internal class ConvertedOutfitWatcher : AssetPostprocessor
    {
        static bool _queued;

        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            if (_queued || !imported.Any(Catalog.InConvertedRoot)) return;
            _queued = true;
            EditorApplication.delayCall += () =>
            {
                _queued = false;
                try
                {
                    if (Catalog.SyncConverted() == 0) return;
                    Catalog.Save();
                    AssetCatalogWindow.RepaintIfOpen();
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[アセットカタログ] 変換した衣装の登録に失敗: " + ex.Message);
                }
            };
        }
    }

    // ───────────────────────── インポート監視 & Projectウィンドウ表示 ─────────────────────────
    [InitializeOnLoad]
    internal static class ImportWatcher
    {
        const string PendingKey = "AssetCatalogTool.PendingImports";
        static HashSet<string> _before;
        static GUIStyle _aliasStyle;

        static ImportWatcher()
        {
            AssetDatabase.importPackageStarted += OnStarted;
            AssetDatabase.importPackageCompleted += OnCompleted;
            AssetDatabase.importPackageCancelled += OnCancelled;
            AssetDatabase.importPackageFailed += OnFailed;
            EditorApplication.projectWindowItemOnGUI += OnProjectItemGUI;
            Selection.selectionChanged += OnSelectionChanged;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeReload;
            EditorApplication.quitting += OnBeforeReload;
            EditorApplication.delayCall += ProcessPending;
        }

        static void OnBeforeReload()
        {
            ShelfStore.Save();
            BlmMeta.SaveIfDirty();
            Known.Flush();
        }

        static void OnSelectionChanged()
        {
            var guids = Selection.assetGUIDs;
            if (guids == null || guids.Length == 0) return;
            foreach (var g in guids)
            {
                string p = AssetDatabase.GUIDToAssetPath(g);
                if (string.IsNullOrEmpty(p) || AssetDatabase.IsValidFolder(p)) continue;
                ShelfStore.PushRecent(g);
            }
        }

        static HashSet<string> SnapshotFolders()
        {
            var set = new HashSet<string>();
            try
            {
                foreach (var d in Directory.GetDirectories("Assets", "*", SearchOption.AllDirectories))
                    set.Add(d.Replace('\\', '/'));
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] フォルダ一覧の取得に失敗: " + ex.Message);
            }
            return set;
        }

        static void OnStarted(string packageName)
        {
            _before = SnapshotFolders();
        }

        static void OnCancelled(string packageName)
        {
            _before = null;
        }

        static void OnFailed(string packageName, string error)
        {
            _before = null;
        }

        static void OnCompleted(string packageName)
        {
            string pending = SessionState.GetString(PendingKey, "");
            if (_before != null)
            {
                var before = _before;
                _before = null;
                var added = new HashSet<string>(SnapshotFolders().Where(p => !before.Contains(p)));
                foreach (var r in added.Where(p => !added.Contains(Catalog.Parent(p))))
                    pending += packageName + "\t" + r + "\n";
            }
            // フォルダが増えない再インポート（更新）でも、入れたバージョンを記録するための行
            pending += packageName + "\t\n";
            SessionState.SetString(PendingKey, pending);
            EditorApplication.delayCall += ProcessPending;
        }

        static void ProcessPending()
        {
            string pending = SessionState.GetString(PendingKey, "");
            if (string.IsNullOrEmpty(pending)) return;
            SessionState.SetString(PendingKey, "");

            bool any = false;
            try
            {
                var versionOnly = new List<string>();
                foreach (var line in pending.Split('\n'))
                {
                    if (string.IsNullOrEmpty(line)) continue;
                    int t = line.IndexOf('\t');
                    if (t < 0) continue;
                    string pkg = line.Substring(0, t);
                    string path = line.Substring(t + 1);
                    if (path.Length == 0)
                    {
                        if (!versionOnly.Contains(pkg)) versionOnly.Add(pkg);
                        continue;
                    }

                    var created = Catalog.RegisterSmart(path, pkg);
                    if (created.Count == 0) continue;
                    any = true;
                    if (Blm.Available || BlmData.Available)
                    {
                        Blm.Refresh(); // ついさっき BLM でダウンロードした商品かもしれない
                        BlmLink.LinkImported(created, pkg);
                    }
                }

                // 既に登録済みの商品に同じ BOOTH 商品の unitypackage を入れ直した → 入れたバージョンを記録
                foreach (var pkg in versionOnly)
                {
                    string id = BlmLink.PendingImportId ?? FindId(pkg);
                    if (id == null) continue;
                    foreach (var en in Catalog.Data.entries)
                    {
                        if (Blm.IdOf(en.boothUrl) != id) continue;
                        en.package = pkg;
                        en.blmSeen = Blm.LiveNames(id);
                        any = true;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] インポート後の登録に失敗: " + ex.Message);
            }

            BlmLink.PendingImportId = null;
            if (!any) return;
            Catalog.Save();
            AssetCatalogWindow.MarkUpdatesStale();
            AssetCatalogWindow.RepaintIfOpen();
        }

        static string FindId(string package)
        {
            if (!Blm.Available) return null;
            string id = Blm.FindByPackage(package);
            if (id != null) return id;
            Blm.Refresh(); // ついさっき BLM でダウンロードした商品かもしれない
            return Blm.FindByPackage(package);
        }

        static bool _overlayBroken;

        static void OnProjectItemGUI(string guid, Rect rect)
        {
            if (_overlayBroken) return;
            try
            {
                DrawProjectItem(guid, rect);
            }
            catch (Exception ex)
            {
                // Project ウィンドウの描画を巻き込まないよう、1回失敗したら再読み込みまで止める
                _overlayBroken = true;
                Debug.LogWarning("[アセットカタログ] Project ウィンドウへの表示を止めました: " + ex);
            }
        }

        static void DrawProjectItem(string guid, Rect rect)
        {
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            var en = Catalog.Find(guid);
            if (en == null) return;

            int ci = Cats.IndexOf(en.category);
            Color c = Cats.Colors[ci];

            if (rect.height > 20f)
            {
                EditorGUI.DrawRect(new Rect(rect.x, rect.y + rect.width - 4f, rect.width, 4f), c);
                return;
            }

            if (_aliasStyle == null)
            {
                _aliasStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    alignment = TextAnchor.MiddleRight,
                    clipping = TextClipping.Clip
                };
            }

            string path = AssetDatabase.GUIDToAssetPath(guid);
            string folderName = string.IsNullOrEmpty(path) ? "" : Path.GetFileName(path);
            string text = (string.IsNullOrEmpty(en.alias) || en.alias == folderName)
                ? Cats.Names[ci]
                : en.alias + "  [" + Cats.Names[ci] + "]";

            float w = Mathf.Min(_aliasStyle.CalcSize(new GUIContent(text)).x + 4f, rect.width * 0.6f);
            EditorGUI.DrawRect(new Rect(rect.xMax - 5f, rect.y + 2f, 4f, rect.height - 4f), c);
            GUI.Label(new Rect(rect.xMax - w - 9f, rect.y, w, rect.height), text, _aliasStyle);
        }
    }

    // ───────────────────────── ウィンドウ ─────────────────────────
    internal class AssetCatalogWindow : EditorWindow
    {
        const float Gap = 6f;
        const float LeftWidth = 124f;
        const float DefaultSplit = 0.42f;
        const string SplitKey = "AssetCatalogTool.Split";
        const string UpdatedKey = "AssetCatalogTool.Updated";
        const string UpdatedDoneKey = "AssetCatalogTool.UpdatedDone";
        const string UsedKey = "AssetCatalogTool.Used";
        const string UsedDoneKey = "AssetCatalogTool.UsedDone";
        const string BlmRefreshedKey = "AssetCatalogTool.BlmRefreshed";

        // 左列の表示モード（-1 = すべて、0〜9 = カテゴリ）
        const int VAll = -1, VBlm = 200, VAvatar = 300, VSearch = 301, VShelf = 302;
        const string HistoryKey = "AssetCatalogTool.SearchHistory";

        static readonly string[] SortNames = { "新しい順", "名前順", "ショップ順" };
        static readonly string[] FilterNames = { "絞り込みなし", "★ お気に入り", "使用中", "未使用", "更新あり" };
        const int FFav = 1, FUsed = 2, FUnused = 3, FUpdated = 4;
        static readonly string[] TypeNames = { "Prefab", "マテリアル", "テクスチャ", "モデル", "アニメ", "その他" };
        static readonly string[] Reserved =
        {
            "Editor", "Plugins", "Gizmos", "Resources", "StreamingAssets",
            "Editor Default Resources", "XR", "Settings"
        };
        static readonly Color[] ShelfPalette =
        {
            new Color(0.36f, 0.71f, 1.00f), new Color(1.00f, 0.55f, 0.65f),
            new Color(0.55f, 0.88f, 0.55f), new Color(1.00f, 0.80f, 0.35f),
            new Color(0.75f, 0.60f, 1.00f), new Color(0.40f, 0.90f, 0.85f),
        };
        static readonly HashSet<string> TexExt = new HashSet<string>
            { ".png", ".jpg", ".jpeg", ".tga", ".psd", ".tif", ".tiff", ".exr", ".bmp", ".gif", ".hdr" };
        static readonly HashSet<string> ModelExt = new HashSet<string> { ".fbx", ".obj", ".blend", ".dae" };
        static readonly HashSet<string> AnimExt = new HashSet<string>
            { ".anim", ".controller", ".overridecontroller", ".mask" };
        static readonly HashSet<string> SkipExt = new HashSet<string> { ".meta", ".cs", ".dll", ".asmdef" };

        int _view = VAll;
        string _search = "";
        int _filter;
        int _sort;
        float _size = 84f;
        float _asize = 64f;
        float _split = DefaultSplit;
        Vector2 _scrollL, _scrollM, _scrollR;
        string _sel;            // 選択中の商品 (guid)
        string _selBlm;         // 選択中の未導入商品 (BOOTH ID)
        int _selShelf = -1;     // 選択中の棚（-1 = 最近さわったもの）
        int _type;
        string _csearch = "";
        string _avFilter = "";                       // 対応アバターでの絞り込み（"" = すべて）
        bool _avFilterAuto = true;                   // まだ自分で選んでいない（自動で選んでよい）
        Dictionary<string, List<string>> _avOf = new Dictionary<string, List<string>>();
        const string CommonAv = "\u0001common";
        Action _pending;
        static string _dragKey;

        List<Entry> _list = new List<Entry>();
        List<string> _blmList = new List<string>();
        string _blmCat = "";      // BOOTH カテゴリでの絞り込み（空 = すべて）
        bool _blmOwnedOnly;       // 持っているアバター対応だけ

        // アセット検索
        string _query = "";
        string _queryRun = "";
        List<string> _searchPaths;
        List<string> _history = new List<string>();

        // 右ペインの中身
        string _contentKey;
        List<string>[] _content;
        string[] _typeLabels;

        // BLM 未導入の選択中商品
        string _blmPathsFor;
        List<string> _blmPaths = new List<string>();

        // アバター参照
        GameObject _avatar;
        bool _includePackages;
        List<string> _avatarPaths;
        List<KeyValuePair<string, int>> _avatarGroups; // フォルダ(接頭辞) → 個数
        string _avatarPrefix = "";

        // 印
        HashSet<string> _used;    // シーンで使用中の商品
        HashSet<string> _updated; // BLM 側に新しい unitypackage がある商品

        readonly Dictionary<string, UnityEngine.Object> _thumbObjs = new Dictionary<string, UnityEngine.Object>();
        readonly Dictionary<string, UnityEngine.Object> _objs = new Dictionary<string, UnityEngine.Object>();

        GUIStyle _cardLabel, _tileLabel, _countLabel, _badgeLabel, _starLabel, _badgeLabelLight;

        [MenuItem("Tools/改変キット/アセットカタログ", priority = 10)]
        static void Open()
        {
            var w = GetWindow<AssetCatalogWindow>();
            w.titleContent = new GUIContent("アセットカタログ");
            w.minSize = new Vector2(420, 160);
            w.Show();
        }

        public static void RepaintIfOpen()
        {
            if (HasOpenInstances<AssetCatalogWindow>())
                GetWindow<AssetCatalogWindow>(false, null, false).Repaint();
        }

        public static void MarkUpdatesStale()
        {
            SessionState.SetBool(UpdatedDoneKey, false);
            if (HasOpenInstances<AssetCatalogWindow>())
                GetWindow<AssetCatalogWindow>(false, null, false)._updated = null;
        }

        void OnEnable()
        {
            AssetPreview.SetPreviewTextureCacheSize(1024);
            _split = Mathf.Clamp(EditorPrefs.GetFloat(SplitKey, DefaultSplit), 0.12f, 0.88f);
            _history = EditorPrefs.GetString(HistoryKey, "")
                .Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            if (Catalog.SyncConverted() > 0) Catalog.Save();
        }

        void OnLostFocus()
        {
            Known.Flush(); // 仕分け結果を、他のプロジェクトでも使えるよう共通の場所へ書き出す
        }

        void OnDisable()
        {
            Known.Flush();
        }

        void OnProjectChange()
        {
            _thumbObjs.Clear();
            _objs.Clear();
            _contentKey = null;
            Repaint();
        }

        void EnsureStyles()
        {
            if (_cardLabel != null) return;
            _cardLabel = new GUIStyle(EditorStyles.miniLabel)
            {
                alignment = TextAnchor.UpperCenter,
                wordWrap = true,
                clipping = TextClipping.Clip
            };
            _tileLabel = new GUIStyle(EditorStyles.boldLabel)
            {
                alignment = TextAnchor.MiddleCenter,
                wordWrap = true,
                clipping = TextClipping.Clip
            };
            _countLabel = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight };
            _badgeLabel = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter };
            _badgeLabel.normal.textColor = Color.black;
            _badgeLabelLight = new GUIStyle(_badgeLabel);
            _badgeLabelLight.normal.textColor = Color.white;
            _starLabel = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter, fontSize = 13 };
            _starLabel.normal.textColor = new Color(1f, 0.85f, 0.2f);
        }

        bool IsProductView
        {
            get { return _view < 100; }
        }

        // ───────────────────────── 全体 ─────────────────────────
        void OnGUI()
        {
            EnsureStyles();
            LoadMarks();

            // v6: 共通素材の判定のため、1回だけ照合し直す（読み込み済みの索引を使うので速い）
            if (Catalog.Data.version == 5 && _pending == null && Event.current.type == EventType.Repaint)
            {
                _pending = () =>
                {
                    Catalog.Data.version = 6;
                    if (BlmData.Available) ShowRelinkReport(BlmLink.RelinkAll(), GuidIndex.HasAny);
                    else Catalog.Save();
                };
            }

            // v5: 古い版がコピーした（間違っているかもしれない）サムネを消し、BLM のデータベースで照合し直す
            if (Catalog.Data.version == 3 && _pending == null && Event.current.type == EventType.Repaint && BlmData.Available)
            {
                _pending = () =>
                {
                    foreach (var en in Catalog.Data.entries)
                        if (!en.thumbManual && !string.IsNullOrEmpty(en.boothUrl)) Thumbs.Clear(en.guid);
                    Catalog.Data.version = 5;
                    Catalog.Save();
                    RunRelink(false);
                    if (GuidIndex.Missing() > 0)
                        GuidIndex.Start(() => { ShowRelinkReport(BlmLink.RelinkAll(), true); Repaint(); });
                };
            }

            // 旧バージョンのデータを最初の1回だけ自動で整える
            if (Catalog.Data.version < 3 && _pending == null && Event.current.type == EventType.Repaint)
            {
                _pending = () =>
                {
                    // v2: 深い階層の登録を商品フォルダへまとめる
                    int merged = Catalog.Data.version < 2 ? Catalog.Normalize() : 0;
                    // v3: BOOTH 画像を全プロジェクト共通の場所へ。長い商品名を短い表示名に
                    Thumbs.MigrateLocal();
                    int renamed = 0;
                    foreach (var en in Catalog.Data.entries)
                    {
                        string full = BlmMeta.Get(Blm.IdOf(en.boothUrl));
                        if (string.IsNullOrEmpty(full)) continue;
                        if (string.IsNullOrEmpty(en.boothTitle)) en.boothTitle = full;
                        if (en.alias != full) continue;
                        en.alias = Titles.Clean(full);
                        renamed++;
                    }
                    Catalog.Data.version = 3;
                    Catalog.Save();
                    _sel = null;
                    _contentKey = null;
                    if (merged > 0 || renamed > 0)
                        ShowNotification(new GUIContent("データを新しい形式に整えました"));
                };
            }

            float w = position.width, h = position.height;
            float mw = Mathf.Floor((w - LeftWidth) * _split);

            // 中央と右の境目をドラッグして比率を変える（ダブルクリックで初期値に戻す）
            Rect grip = new Rect(LeftWidth + mw - 3f, 0f, 7f, h);
            EditorGUIUtility.AddCursorRect(grip, MouseCursor.ResizeHorizontal);
            int gripId = GUIUtility.GetControlID(FocusType.Passive);
            var ge = Event.current;
            switch (ge.GetTypeForControl(gripId))
            {
                case EventType.MouseDown:
                    if (ge.button == 0 && grip.Contains(ge.mousePosition))
                    {
                        if (ge.clickCount == 2)
                        {
                            _split = DefaultSplit;
                            EditorPrefs.SetFloat(SplitKey, _split);
                        }
                        else
                        {
                            GUIUtility.hotControl = gripId;
                        }
                        ge.Use();
                        Repaint();
                    }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == gripId)
                    {
                        _split = Mathf.Clamp((ge.mousePosition.x - LeftWidth) / Mathf.Max(1f, w - LeftWidth), 0.12f, 0.88f);
                        ge.Use();
                        Repaint();
                    }
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == gripId)
                    {
                        GUIUtility.hotControl = 0;
                        EditorPrefs.SetFloat(SplitKey, _split);
                        ge.Use();
                    }
                    break;
            }

            Rect rl = new Rect(0, 0, LeftWidth, h);
            Rect rm = new Rect(LeftWidth + 1, 0, mw - 1, h);
            Rect rr = new Rect(LeftWidth + mw + 1, 0, w - LeftWidth - mw - 1, h);

            GUILayout.BeginArea(rl);
            DrawLeft();
            GUILayout.EndArea();

            GUILayout.BeginArea(rm);
            if (_view == VBlm) DrawBlmCards(rm);
            else if (_view == VAvatar) DrawAvatarPanel();
            else if (_view == VSearch) DrawSearchPanel();
            else if (_view == VShelf) DrawShelfCards(rm);
            else DrawProducts(rm);
            GUILayout.EndArea();

            GUILayout.BeginArea(rr);
            if (_view == VBlm) DrawBlmDetail();
            else if (_view == VAvatar) DrawAvatarContents(rr);
            else if (_view == VSearch) DrawSearchContents(rr);
            else if (_view == VShelf) DrawShelfContents(rr);
            else DrawProductContents(rr);
            GUILayout.EndArea();

            if (Event.current.type == EventType.Repaint)
            {
                Color line = new Color(0f, 0f, 0f, 0.35f);
                EditorGUI.DrawRect(new Rect(LeftWidth, 0, 1, h), line);
                EditorGUI.DrawRect(new Rect(LeftWidth + mw, 0, 1, h), line);
            }

            if (IsProductView) HandleFolderDrop();

            if (Event.current.type == EventType.MouseUp) _dragKey = null;
            if (Event.current.type == EventType.Repaint && AssetPreview.IsLoadingAssetPreviews())
                Repaint();

            if (_pending != null)
            {
                var a = _pending;
                _pending = null;
                a();
                Repaint();
            }
        }

        // ───────────────────────── 印（使用中 / 更新あり） ─────────────────────────
        void LoadMarks()
        {
            if (_updated == null)
            {
                if (SessionState.GetBool(UpdatedDoneKey, false))
                    _updated = new HashSet<string>(SessionState.GetString(UpdatedKey, "")
                        .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
                else if (_pending == null && Event.current.type == EventType.Repaint)
                    _pending = ComputeUpdates; // Unity を開いて最初の1回だけ自動で確認
            }
            if (_used == null && SessionState.GetBool(UsedDoneKey, false))
                _used = new HashSet<string>(SessionState.GetString(UsedKey, "")
                    .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
        }

        void ComputeUpdates()
        {
            _updated = new HashSet<string>();
            bool dirty = false;
            try
            {
                if (Blm.Available)
                {
                    foreach (var en in Catalog.Data.entries)
                    {
                        string id = Blm.IdOf(en.boothUrl);
                        if (id == null) continue;
                        var live = Blm.LiveNames(id);
                        if (live.Count == 0) continue;
                        if (en.blmSeen == null || en.blmSeen.Count == 0)
                        {
                            en.blmSeen = live; // 初回は「いまあるもの」を基準にする
                            dirty = true;
                            continue;
                        }
                        if (live.Any(n => !en.blmSeen.Contains(n))) _updated.Add(en.guid);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] 更新の確認に失敗: " + ex.Message);
            }
            if (dirty) Catalog.Save();
            SessionState.SetString(UpdatedKey, string.Join(",", _updated.ToArray()));
            SessionState.SetBool(UpdatedDoneKey, true);
        }

        void ComputeUsage()
        {
            _used = new HashSet<string>();
            try
            {
                var byPath = new Dictionary<string, string>();
                foreach (var en in Catalog.Data.entries)
                {
                    string p = Catalog.PathOf(en);
                    if (!string.IsNullOrEmpty(p)) byPath[p] = en.guid;
                }

                var roots = new List<UnityEngine.Object>();
                for (int i = 0; i < SceneManager.sceneCount; i++)
                {
                    var sc = SceneManager.GetSceneAt(i);
                    if (sc.isLoaded) roots.AddRange(sc.GetRootGameObjects());
                }

                EditorUtility.DisplayProgressBar("使用状況を確認中", "シーンの参照を調べています", 0.5f);
                var seen = new HashSet<string>();
                foreach (var o in EditorUtility.CollectDependencies(roots.ToArray()))
                {
                    if (o == null) continue;
                    string p = AssetDatabase.GetAssetPath(o);
                    if (string.IsNullOrEmpty(p) || !p.StartsWith("Assets/", StringComparison.Ordinal)) continue;
                    if (!seen.Add(p)) continue;
                    string d = Catalog.Parent(p);
                    while (d.Length > 0)
                    {
                        string g;
                        if (byPath.TryGetValue(d, out g)) _used.Add(g);
                        d = Catalog.Parent(d);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] 使用状況の確認に失敗: " + ex.Message);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            SessionState.SetString(UsedKey, string.Join(",", _used.ToArray()));
            SessionState.SetBool(UsedDoneKey, true);
        }

        // ───────────────────────── 左: カテゴリとビュー ─────────────────────────
        void DrawLeft()
        {
            var counts = new int[Cats.Names.Length];
            int total = 0;
            foreach (var e in Catalog.Data.entries)
            {
                if (string.IsNullOrEmpty(Catalog.PathOf(e)) || Groups.IsHidden(e)) continue;
                counts[Cats.IndexOf(e.category)]++;
                total++;
            }

            _scrollL = EditorGUILayout.BeginScrollView(_scrollL);
            GUILayout.Space(2);
            ViewRow("すべて", VAll, total.ToString(), new Color(1f, 1f, 1f, 0.6f));
            for (int i = 1; i < Cats.Names.Length; i++)
                ViewRow(Cats.Names[i], i, counts[i].ToString(), Cats.Colors[i]);
            ViewRow(Cats.Names[0], 0, counts[0].ToString(), Cats.Colors[0]);

            Rect sep = GUILayoutUtility.GetRect(0f, 5f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(new Rect(sep.x + 4f, sep.y + 2f, sep.width - 8f, 1f), new Color(1f, 1f, 1f, 0.15f));

            string blmCount = "";
            if (Blm.Loaded)
            {
                var linked = LinkedIds();
                blmCount = Blm.Ids.Count(id => !linked.Contains(id)).ToString();
            }
            ViewRow("BLM 未導入", VBlm, blmCount, new Color(0.95f, 0.45f, 0.35f));
            ViewRow("アセット検索", VSearch, "", new Color(0.6f, 0.9f, 0.6f));
            ViewRow("アバター参照", VAvatar, "", new Color(0.45f, 0.75f, 1f));
            ViewRow("棚", VShelf, ShelfStore.Data.shelves.Count.ToString(), new Color(0.9f, 0.9f, 0.5f));
            EditorGUILayout.EndScrollView();
        }

        /// <summary>このプロジェクトに導入済みの BOOTH 商品ID</summary>
        static HashSet<string> LinkedIds()
        {
            var linked = new HashSet<string>();
            foreach (var en in Catalog.Data.entries)
            {
                if (string.IsNullOrEmpty(Catalog.PathOf(en))) continue;
                string id = Blm.IdOf(en.boothUrl);
                if (id != null) linked.Add(id);
            }
            return linked;
        }

        void ViewRow(string label, int view, string count, Color color)
        {
            Rect r = GUILayoutUtility.GetRect(0f, 18f, GUILayout.ExpandWidth(true));
            var e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition))
            {
                if (_view != view)
                {
                    _view = view;
                    _scrollM = Vector2.zero;
                    _scrollR = Vector2.zero;
                    _contentKey = null;
                    _csearch = "";
                    if (view == VBlm && Blm.Available && !SessionState.GetBool(BlmRefreshedKey, false))
                    {
                        _pending = () =>
                        {
                            Blm.Refresh();
                            SessionState.SetBool(BlmRefreshedKey, true);
                        };
                    }
                }
                GUI.FocusControl(null);
                e.Use();
                Repaint();
            }
            if (e.type != EventType.Repaint) return;

            if (_view == view) EditorGUI.DrawRect(r, new Color(0.24f, 0.49f, 0.90f, 0.40f));
            EditorGUI.DrawRect(new Rect(r.x + 3f, r.y + 3f, 4f, r.height - 6f), color);
            EditorStyles.label.Draw(new Rect(r.x + 11f, r.y, r.width - 40f, 17f),
                new GUIContent(label), false, false, false, false);
            if (!string.IsNullOrEmpty(count))
                _countLabel.Draw(new Rect(r.xMax - 32f, r.y + 1f, 28f, 15f),
                    new GUIContent(count), false, false, false, false);
        }

        // ───────────────────────── 共通: グリッドと中身 ─────────────────────────
        static bool Has(string text, string search)
        {
            return !string.IsNullOrEmpty(text) && text.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>見えている行だけ描くグリッド</summary>
        Vector2 Grid(Vector2 scroll, float viewW, float viewH, int count, float cw, float ch, Action<Rect, int> draw)
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);
            int cols = Mathf.Max(1, Mathf.FloorToInt((viewW - 20f) / (cw + Gap)));
            int rows = (count + cols - 1) / cols;
            Rect area = GUILayoutUtility.GetRect(0f, rows * (ch + Gap) + Gap, GUILayout.ExpandWidth(true));

            if (Event.current.type != EventType.Layout)
            {
                int first = Mathf.Max(0, Mathf.FloorToInt(scroll.y / (ch + Gap)));
                int last = Mathf.Min(rows, first + Mathf.CeilToInt(viewH / (ch + Gap)) + 1);
                for (int r = first; r < last; r++)
                {
                    for (int c = 0; c < cols; c++)
                    {
                        int idx = r * cols + c;
                        if (idx >= count) break;
                        draw(new Rect(area.x + Gap + c * (cw + Gap), area.y + Gap + r * (ch + Gap), cw, ch), idx);
                    }
                }
            }
            EditorGUILayout.EndScrollView();
            return scroll;
        }

        void BuildContent(IEnumerable<string> paths, bool sortByName)
        {
            _content = new List<string>[TypeNames.Length];
            for (int i = 0; i < _content.Length; i++) _content[i] = new List<string>();

            foreach (var raw in paths)
            {
                if (string.IsNullOrEmpty(raw)) continue;
                string p = raw.Replace('\\', '/');
                string ext = Path.GetExtension(p).ToLowerInvariant();
                if (SkipExt.Contains(ext)) continue;
                int t;
                if (ext == ".prefab") t = 0;
                else if (ext == ".mat") t = 1;
                else if (TexExt.Contains(ext)) t = 2;
                else if (ModelExt.Contains(ext)) t = 3;
                else if (AnimExt.Contains(ext)) t = 4;
                else t = 5;
                _content[t].Add(p);
            }

            // ファイルごとの対応アバター（商品フォルダより下のパスだけで判定。商品名に並ぶ対応アバター一覧に引っぱられないように）
            _avOf = new Dictionary<string, List<string>>();
            var all = _content.SelectMany(x => x).ToList();
            string root = CommonDir(all);
            foreach (var p in all)
            {
                string rel = p.Length > root.Length ? p.Substring(root.Length) : Path.GetFileName(p);
                _avOf[p] = Avatars.MatchAll(rel);
            }
            foreach (var list in _content) FillByFolders(list);
            foreach (var list in _content) FillByPosition(list, root);
            if (_avFilterAuto) _avFilter = "";

            _typeLabels = new string[TypeNames.Length];
            for (int i = 0; i < _content.Length; i++)
            {
                if (sortByName)
                    _content[i].Sort((a, b) => string.Compare(Path.GetFileName(a), Path.GetFileName(b),
                        StringComparison.OrdinalIgnoreCase));
                _typeLabels[i] = TypeNames[i] + " " + _content[i].Count;
            }
            _type = Mathf.Clamp(_type, 0, _content.Length - 1);
            if (_content[_type].Count == 0)
            {
                for (int i = 0; i < _content.Length; i++)
                {
                    if (_content[i].Count == 0) continue;
                    _type = i;
                    break;
                }
            }
        }

        static string CommonDir(List<string> paths)
        {
            if (paths.Count == 0) return "";
            string pre = Path.GetDirectoryName(paths[0])?.Replace('\\', '/') ?? "";
            foreach (var p in paths)
                while (pre.Length > 0 && !p.StartsWith(pre + "/", StringComparison.Ordinal))
                {
                    int i = pre.LastIndexOf('/');
                    pre = i > 0 ? pre.Substring(0, i) : "";
                }
            return pre.Length > 0 ? pre + "/" : "";
        }

        static readonly char[] TokSep = { '_', '-', ' ', '.', '(', ')', '[', ']', '【', '】', '・', '&', '（', '）', '　', '+' };
        static readonly HashSet<string> GenericTok = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "prefab", "prefabs", "variant", "mat", "mats", "material", "materials", "tex", "texture", "textures", "fbx", "model",
            "models", "mesh", "meshes", "common", "base", "body", "outfit", "outfits", "costume", "cloth", "clothes", "set", "full",
            "all", "default", "original", "sample", "ma", "modularavatar", "unity", "assets", "data", "anim", "animation",
            "other", "others", "option", "options", "parts", "acc", "accessory", "for", "ver", "type", "color", "colors",
            "共通", "素体", "本体", "衣装", "対応", "用",
        };

        static readonly HashSet<string> ColorWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "black", "white", "red", "blue", "pink", "green", "yellow", "purple", "orange", "brown", "gray", "grey", "navy",
            "beige", "gold", "silver", "cream", "mint", "lavender", "khaki", "wine", "ivory", "default", "normal", "color", "col",
            "黒", "白", "赤", "青", "ピンク", "緑", "黄", "紫", "茶", "灰", "紺", "金", "銀", "ブラック", "ホワイト", "レッド", "ブルー",
            "グリーン", "イエロー", "パープル", "ブラウン", "グレー", "ネイビー", "ベージュ", "カラー", "通常",
        };

        /// <summary>「Karin対応」「for_Karin」「Karin用」→「Karin」</summary>
        static string CleanAvatarLabel(string s)
        {
            s = Regex.Replace(s, @"^(for[_\- ]?|対応[_\- ]?)", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"[_\- ]?(対応|用|向け|版|ver\.?\d*)$", "", RegexOptions.IgnoreCase);
            return s.Trim(' ', '_', '-');
        }

        static bool LooksLikeColor(string s)
        {
            var t = s.Split(TokSep, StringSplitOptions.RemoveEmptyEntries);
            return t.Length > 0 && t.Any(x => ColorWords.Contains(x) || Regex.IsMatch(x, @"^(col|color|c)?\d{1,2}$", RegexOptions.IgnoreCase));
        }

        /// <summary>
        /// 「ショップ/Prefab/アバター名/色名.prefab」の形を見つける。
        /// 同じ親の下に並ぶフォルダが、中に同じ名前のファイル（色違いなど）を持っていたら、フォルダ名をアバター名とみなす。
        /// </summary>
        void FillByFolders(List<string> items)
        {
            var byParent = items.GroupBy(p => Path.GetDirectoryName(p)?.Replace('\\', '/') ?? "")
                .ToDictionary(g => g.Key, g => g.ToList());
            foreach (var sib in byParent.Keys.GroupBy(d => Path.GetDirectoryName(d)?.Replace('\\', '/') ?? ""))
            {
                var dirs = sib.ToList();
                if (dirs.Count < 2) continue;
                // ファイル名からフォルダ名（アバター名）を取り除いて比べる: Karin/Karin_Black と Rusk/Rusk_Black → どちらも "black"
                Func<string, string, string> strip = (file, dir) =>
                {
                    string f = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
                    foreach (var w in new[] { Path.GetFileName(dir), CleanAvatarLabel(Path.GetFileName(dir)) })
                        if (w.Length >= 2) f = f.Replace(w.ToLowerInvariant(), "");
                    return string.Join("_", f.Split(TokSep, StringSplitOptions.RemoveEmptyEntries));
                };
                var names = dirs.ToDictionary(d => d, d => new HashSet<string>(byParent[d].Select(p => strip(p, d))));
                // 2つ以上のフォルダに出てくるファイル名の割合
                var count = new Dictionary<string, int>();
                foreach (var set in names.Values)
                    foreach (var n in set) count[n] = (count.TryGetValue(n, out var c) ? c : 0) + 1;
                double avg = names.Values.Average(x => x.Count);
                int shared = count.Count(kv => kv.Value >= 2);
                if (avg <= 0 || shared / avg < 0.5) continue;

                var labels = dirs.ToDictionary(d => d, d => CleanAvatarLabel(Path.GetFileName(d)));
                // フォルダ名が色や「Prefab」などなら、アバターの分け方ではない
                if (labels.Values.Count(l => l.Length < 2 || GenericTok.Contains(l) || LooksLikeColor(l)) * 2 >= dirs.Count) continue;
                // 中のファイル名の方がアバター名なら、フォルダは色分けの方
                // （ファイル名に、フォルダとは別のアバター名が入っている）
                bool filesNameOtherAvatar = dirs.Any(d =>
                {
                    var own = Avatars.MatchAll(Path.GetFileName(d));
                    return byParent[d].Any(p => Avatars.MatchAll(Path.GetFileName(p)).Any(a => !own.Contains(a)));
                });
                if (filesNameOtherAvatar) continue;

                foreach (var d in dirs)
                {
                    var l = labels[d];
                    if (l.Length < 2 || GenericTok.Contains(l) || LooksLikeColor(l)) continue;
                    var known = Avatars.MatchAll(l);
                    string label = known.Count == 1 ? known[0] : l;
                    foreach (var p in byParent[d])
                        if (_avOf[p].Count == 0 || (_avOf[p].Count == 1 && _avOf[p][0] == label)) _avOf[p] = new List<string> { label };
                }
            }
        }

        /// <summary>
        /// 対応表に無いアバター用のファイルを推測で埋める。
        /// 例: Outfit_LUMINA.prefab が LUMINA と分かれば、同じ並びの Outfit_Karin.prefab は「Karin」用とみなす。
        /// </summary>
        void FillByPosition(List<string> items, string root)
        {
            if (items.Count < 2) return;
            Func<string, List<string[]>> segsOf = p =>
            {
                string rel = p.Length > root.Length ? p.Substring(root.Length) : Path.GetFileName(p);
                var parts = rel.Split('/');
                parts[parts.Length - 1] = Path.GetFileNameWithoutExtension(parts[parts.Length - 1]);
                return parts.Select(x => x.Split(TokSep, StringSplitOptions.RemoveEmptyEntries)).ToList();
            };

            // 分かっているアバター名が、パスの「後ろから何番目のフォルダ・その中の何番目の単語」にあるかを集計
            var votes = new Dictionary<string, int>();
            foreach (var p in items)
            {
                var av = _avOf[p];
                if (av.Count != 1) continue;
                var segs = segsOf(p);
                for (int si = 0; si < segs.Count; si++)
                {
                    var toks = segs[si];
                    for (int ti = 0; ti < toks.Length; ti++)
                    {
                        if (!Avatars.MatchAll(toks[ti]).Contains(av[0])) continue;
                        string key = (segs.Count - 1 - si) + ":" + ti + ":" + toks.Length;
                        votes[key] = (votes.TryGetValue(key, out var v) ? v : 0) + 1;
                        string key2 = (segs.Count - 1 - si) + ":e" + (toks.Length - 1 - ti);
                        votes[key2] = (votes.TryGetValue(key2, out var v2) ? v2 : 0) + 1;
                    }
                }
            }
            if (votes.Count == 0) return;
            var known = new HashSet<string>(items.SelectMany(p => _avOf[p]));
            var order = votes.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).ToList();

            foreach (var p in items)
            {
                if (_avOf[p].Count > 0) continue;
                var segs = segsOf(p);
                foreach (var key in order)
                {
                    var k = key.Split(':');
                    int si = segs.Count - 1 - int.Parse(k[0]);
                    if (si < 0 || si >= segs.Count) continue;
                    var toks = segs[si];
                    int ti;
                    if (k[1].StartsWith("e")) ti = toks.Length - 1 - int.Parse(k[1].Substring(1));
                    else
                    {
                        if (toks.Length != int.Parse(k[2])) continue;
                        ti = int.Parse(k[1]);
                    }
                    if (ti < 0 || ti >= toks.Length) continue;
                    string t = toks[ti];
                    if (t.Length < 2 || GenericTok.Contains(t) || t.All(char.IsDigit) || Regex.IsMatch(t, @"^v?\d+(\.\d+)*$", RegexOptions.IgnoreCase)) break;
                    // 既に分かっているアバター名の表記揺れなら、そちらに寄せる
                    t = CleanAvatarLabel(t);
                    if (t.Length < 2 || LooksLikeColor(t)) break;
                    string label = known.FirstOrDefault(x => string.Equals(x, t, StringComparison.OrdinalIgnoreCase)) ?? t;
                    _avOf[p] = new List<string> { label };
                    break;
                }
            }
        }

        bool AvOk(string path)
        {
            if (string.IsNullOrEmpty(_avFilter)) return true;
            List<string> av;
            if (!_avOf.TryGetValue(path, out av) || av.Count == 0) return true; // 共通の物はいつも出す
            return av.Contains(_avFilter);
        }

        /// <summary>対応アバターが2つ以上混ざっているとき、アバターで絞り込むボタンを出す</summary>
        void DrawAvatarChips(List<string> items)
        {
            var counts = new Dictionary<string, int>();
            int common = 0;
            foreach (var p in items)
            {
                List<string> av;
                if (!_avOf.TryGetValue(p, out av) || av.Count == 0)
                {
                    common++;
                    continue;
                }
                foreach (var a in av) counts[a] = (counts.TryGetValue(a, out var c) ? c : 0) + 1;
            }
            if (counts.Count < 2)
            {
                if (counts.Count == 0 || !counts.ContainsKey(_avFilter)) { if (_avFilterAuto) _avFilter = ""; }
                return;
            }

            // 並び順：シーンのアバター → 持っているアバター → その他（多い順）
            var scene = SceneAvatarKeys();
            var order = counts.Keys
                .OrderByDescending(a => scene.Any(k => a.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0 || k.IndexOf(a, StringComparison.OrdinalIgnoreCase) >= 0))
                .ThenByDescending(a => Avatars.IsOwned(a))
                .ThenByDescending(a => counts[a])
                .ToList();

            // 自動選択：シーンにいるアバター、無ければ持っているアバターが1つだけならそれ
            if (_avFilterAuto)
            {
                string pick = order.FirstOrDefault(a => scene.Any(k => a.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0 || k.IndexOf(a, StringComparison.OrdinalIgnoreCase) >= 0));
                if (pick == null)
                {
                    var owned = order.Where(Avatars.IsOwned).ToList();
                    if (owned.Count == 1) pick = owned[0];
                }
                _avFilter = pick ?? "";
            }
            if (_avFilter.Length > 0 && !counts.ContainsKey(_avFilter)) _avFilter = "";

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("対応:", EditorStyles.miniLabel, GUILayout.Width(30));
                var chips = new List<string> { "" };
                chips.AddRange(order);
                float w = 30f;
                float maxW = position.width - _split - 40f;
                foreach (var a in chips)
                {
                    string label = a.Length == 0 ? "すべて " + items.Count : (Avatars.IsOwned(a) ? "★" : "") + a + " " + counts[a];
                    var content = new GUIContent(label, a.Length == 0 ? "全部表示" : a + " 用と、アバター名の無い共通の物を表示");
                    float cw = EditorStyles.miniButton.CalcSize(content).x;
                    if (w + cw > maxW && w > 30f)
                    {
                        GUILayout.EndHorizontal();
                        GUILayout.BeginHorizontal();
                        GUILayout.Space(34f);
                        w = 30f;
                    }
                    w += cw + 2f;
                    bool on = _avFilter == a;
                    bool now = GUILayout.Toggle(on, content, EditorStyles.miniButton);
                    if (now && !on)
                    {
                        _avFilter = a;
                        _avFilterAuto = false;
                        _scrollR = Vector2.zero;
                    }
                }
                GUILayout.FlexibleSpace();
                if (common > 0) GUILayout.Label("共通 " + common, EditorStyles.miniLabel);
            }
        }

        static List<string> SceneAvatarKeys()
        {
            var keys = new List<string>();
            try
            {
                var sel = KaihenKit.Core.KitUtil.FindAvatarRoot(Selection.activeGameObject);
                var avs = sel != null ? new List<GameObject> { sel } : KaihenKit.Core.KitUtil.SceneAvatars();
                foreach (var a in avs.Take(3))
                    if (a != null) keys.AddRange(Avatars.KeysFor(a.name).Where(k => k.Length >= 2));
            }
            catch
            {
                // シーンが読めないときは何もしない
            }
            return keys;
        }

        static IEnumerable<string> FilesUnder(string folderPath)
        {
            try
            {
                return Directory.EnumerateFiles(folderPath, "*", SearchOption.AllDirectories).ToList();
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] 中身の一覧に失敗: " + ex.Message);
                return new List<string>();
            }
        }

        /// <summary>種類タブ＋アセットのグリッド（商品・アバター参照・棚で共通）</summary>
        void DrawTypeTabsAndGrid(Rect pane)
        {
            if (_content == null || _typeLabels == null) return;

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                _type = GUILayout.Toolbar(_type, _typeLabels, EditorStyles.toolbarButton);
                _csearch = KaihenKit.Core.KitUtil.SearchBox(_csearch, GUILayout.Width(90));
                _asize = GUILayout.HorizontalSlider(_asize, 40f, 128f, GUILayout.Width(50));
            }

            List<string> items = _content[Mathf.Clamp(_type, 0, _content.Length - 1)];
            DrawAvatarChips(items);
            if (!string.IsNullOrEmpty(_avFilter)) items = items.Where(AvOk).ToList();
            if (!string.IsNullOrEmpty(_csearch))
            {
                string s = _csearch;
                items = items.Where(p => KaihenKit.Core.KitUtil.Search(s, Path.GetFileName(p))).ToList();
            }
            if (items.Count == 0)
            {
                GUILayout.Label("この種類のアセットはありません", EditorStyles.centeredGreyMiniLabel);
                return;
            }

            var shown = items;
            _scrollR = Grid(_scrollR, pane.width, pane.height, shown.Count, _asize, _asize + 16f,
                (cell, i) => DrawAsset(cell, shown[i]));
        }

        UnityEngine.Object LoadObj(string path)
        {
            UnityEngine.Object o;
            if (_objs.TryGetValue(path, out o)) return o;
            o = AssetDatabase.LoadMainAssetAtPath(path);
            _objs[path] = o;
            return o;
        }

        void DrawAsset(Rect r, string path)
        {
            var e = Event.current;
            string key = "A:" + path;

            if (e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition))
            {
                var obj = LoadObj(path);
                if (obj != null)
                {
                    if (e.clickCount == 2)
                    {
                        AssetDatabase.OpenAsset(obj);
                    }
                    else
                    {
                        Selection.activeObject = obj;
                        _dragKey = key;
                    }
                }
                GUI.FocusControl(null);
                e.Use();
                Repaint();
            }
            else if (e.type == EventType.MouseDown && e.button == 1 && r.Contains(e.mousePosition))
            {
                ShowAssetMenu(path);
                e.Use();
            }
            else if (e.type == EventType.MouseDrag && _dragKey == key && r.Contains(e.mousePosition))
            {
                var obj = LoadObj(path);
                if (obj != null)
                {
                    DragAndDrop.PrepareStartDrag();
                    DragAndDrop.objectReferences = new[] { obj };
                    DragAndDrop.paths = new[] { path };
                    DragAndDrop.StartDrag(obj.name);
                }
                _dragKey = null;
                e.Use();
            }

            if (e.type != EventType.Repaint) return;

            var o = LoadObj(path);
            bool selected = o != null && Selection.activeObject == o;
            EditorGUI.DrawRect(r, selected ? new Color(0.24f, 0.49f, 0.90f, 0.45f) : new Color(1f, 1f, 1f, 0.04f));

            Texture tex = null;
            if (o != null)
            {
                tex = AssetPreview.GetAssetPreview(o);
                if (tex == null) tex = AssetPreview.GetMiniThumbnail(o);
            }
            if (tex != null)
                GUI.DrawTexture(new Rect(r.x + 2f, r.y + 2f, r.width - 4f, r.width - 4f), tex, ScaleMode.ScaleToFit);

            _cardLabel.Draw(new Rect(r.x, r.y + r.width - 1f, r.width, 16f),
                new GUIContent(Path.GetFileNameWithoutExtension(path), path), false, false, false, false);
        }

        void ShowAssetMenu(string path)
        {
            string guid = AssetDatabase.AssetPathToGUID(path);
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Projectで場所を表示"), false, () =>
            {
                var obj = LoadObj(path);
                if (obj != null) EditorGUIUtility.PingObject(obj);
            });
            menu.AddSeparator("");

            var shelves = ShelfStore.Data.shelves;
            for (int i = 0; i < shelves.Count; i++)
            {
                var s = shelves[i];
                menu.AddItem(new GUIContent("棚に追加/" + (i + 1) + ". " + s.name.Replace("/", "／")), false, () =>
                {
                    if (!string.IsNullOrEmpty(guid) && !s.guids.Contains(guid)) s.guids.Add(guid);
                    ShelfStore.Save();
                    _contentKey = null;
                    ShowNotification(new GUIContent("棚「" + s.name + "」に追加しました"));
                });
            }
            menu.AddItem(new GUIContent("棚に追加/＋ 新しい棚を作って追加"), false, () =>
            {
                var s = NewShelf();
                if (!string.IsNullOrEmpty(guid)) s.guids.Add(guid);
                ShelfStore.Save();
                ShowNotification(new GUIContent("新しい棚に追加しました"));
            });

            if (_view == VShelf && _selShelf >= 0 && _selShelf < shelves.Count)
            {
                var cur = shelves[_selShelf];
                menu.AddItem(new GUIContent("この棚から外す"), false, () =>
                {
                    cur.guids.Remove(guid);
                    ShelfStore.Save();
                    _contentKey = null;
                    Repaint();
                });
            }
            menu.ShowAsContext();
        }

        // ───────────────────────── 商品ビュー（中央） ─────────────────────────
        void DrawProducts(Rect pane)
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                _search = KaihenKit.Core.KitUtil.SearchBox(_search);
                int f = EditorGUILayout.Popup(_filter, FilterNames, EditorStyles.toolbarPopup, GUILayout.Width(84));
                if (f != _filter)
                {
                    _filter = f;
                    if (f == FUsed || f == FUnused) _pending = ComputeUsage;
                    if (f == FUpdated) _pending = ComputeUpdates;
                }
                _sort = EditorGUILayout.Popup(_sort, SortNames, EditorStyles.toolbarPopup, GUILayout.Width(74));
                if (GUILayout.Button("メニュー", EditorStyles.toolbarDropDown, GUILayout.Width(62)))
                    ShowGlobalMenu();
                _size = GUILayout.HorizontalSlider(_size, 56f, 150f, GUILayout.Width(50));
            }

            _list = BuildList();
            DrawIndexStatus();

            if (Catalog.Data.entries.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    "下のボタンで、今あるフォルダの登録・BLM との照合・自動仕分けをまとめて行います。\n" +
                    "ファイルは移動しません。以後 unitypackage をインポートすると自動で登録されます。", MessageType.Info);
                if (GUILayout.Button("おまかせ整理を実行", GUILayout.Height(26))) _pending = AutoSetup;
                return;
            }

            var list = _list;
            _scrollM = Grid(_scrollM, pane.width, pane.height, list.Count, _size, _size + 28f,
                (cell, i) => DrawCard(cell, list[i]));
        }

        void DrawIndexStatus()
        {
            if (!GuidIndex.Building) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                var r = GUILayoutUtility.GetRect(0, 16, GUILayout.ExpandWidth(true));
                EditorGUI.ProgressBar(r, GuidIndex.Progress, GuidIndex.Status);
                if (GUILayout.Button("中止", EditorStyles.miniButton, GUILayout.Width(40))) GuidIndex.Cancel();
            }
        }

        List<Entry> BuildList()
        {
            IEnumerable<Entry> q = Catalog.Data.entries.Where(e => !string.IsNullOrEmpty(Catalog.PathOf(e)) && !Groups.IsHidden(e));

            if (_view >= 0 && _view < 100) q = q.Where(e => Cats.IndexOf(e.category) == _view);
            if (_filter == FFav) q = q.Where(e => e.fav);
            if (_filter == FUsed && _used != null) q = q.Where(e => _used.Contains(e.guid));
            if (_filter == FUnused && _used != null) q = q.Where(e => !_used.Contains(e.guid));
            if (_filter == FUpdated && _updated != null) q = q.Where(e => _updated.Contains(e.guid));
            if (!string.IsNullOrEmpty(_search))
            {
                string s = _search;
                q = q.Where(e => Groups.Members(e).Any(m =>
                    KaihenKit.Core.KitUtil.Search(s, m.alias, m.avatar, m.package, m.shop, m.boothTitle, Path.GetFileName(Catalog.PathOf(m)))));
            }
            if (_sort == 1)
                q = q.OrderBy(e => e.alias ?? "", StringComparer.OrdinalIgnoreCase);
            else if (_sort == 2)
                q = q.OrderBy(e => string.IsNullOrEmpty(e.shop) ? "\uffff" : e.shop, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(e => e.alias ?? "", StringComparer.OrdinalIgnoreCase);
            else
                q = q.OrderByDescending(e => e.importedAt ?? "", StringComparer.Ordinal);
            return q.ToList();
        }

        UnityEngine.Object ThumbPrefab(Entry en, string folderPath)
        {
            UnityEngine.Object o;
            if (_thumbObjs.TryGetValue(en.guid, out o)) return o;

            string tp = string.IsNullOrEmpty(en.thumbGuid) ? null : AssetDatabase.GUIDToAssetPath(en.thumbGuid);
            if (string.IsNullOrEmpty(tp) && !string.IsNullOrEmpty(folderPath))
            {
                var found = AssetDatabase.FindAssets("t:Prefab", new[] { folderPath });
                if (found.Length == 0) found = AssetDatabase.FindAssets("t:Model", new[] { folderPath });
                if (found.Length > 0)
                    tp = found.Select(AssetDatabase.GUIDToAssetPath).OrderBy(p => p.Length).First();
            }
            o = string.IsNullOrEmpty(tp) ? null : AssetDatabase.LoadMainAssetAtPath(tp);
            _thumbObjs[en.guid] = o;
            return o;
        }

        void Select(Entry en)
        {
            if (_sel == en.guid) return;
            _sel = en.guid;
            _contentKey = null;
            _scrollR = Vector2.zero;
            _csearch = "";
        }

        void DrawCard(Rect r, Entry en)
        {
            string path = Catalog.PathOf(en);
            var e = Event.current;

            if (e.type == EventType.MouseDown && r.Contains(e.mousePosition))
            {
                Select(en);
                GUI.FocusControl(null);
                if (e.button == 1)
                {
                    ShowProductMenu(en);
                }
                else if (e.button == 0)
                {
                    _dragKey = "P:" + en.guid;
                    if (e.clickCount == 2) RevealFolder(path);
                }
                e.Use();
                Repaint();
            }
            else if (e.type == EventType.MouseDrag && _dragKey == "P:" + en.guid && r.Contains(e.mousePosition))
            {
                var t = ThumbPrefab(en, path);
                if (t != null)
                {
                    DragAndDrop.PrepareStartDrag();
                    DragAndDrop.objectReferences = new[] { t };
                    DragAndDrop.paths = new[] { AssetDatabase.GetAssetPath(t) };
                    DragAndDrop.StartDrag(en.alias);
                }
                _dragKey = null;
                e.Use();
            }

            if (e.type != EventType.Repaint) return;

            Color cc = Cats.Colors[Cats.IndexOf(en.category)];
            bool selected = _sel == en.guid;
            EditorGUI.DrawRect(r, selected ? new Color(0.24f, 0.49f, 0.90f, 0.45f) : new Color(1f, 1f, 1f, 0.05f));
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 3f), cc);

            string label = string.IsNullOrEmpty(en.alias) ? Path.GetFileName(path) : en.alias;
            var members = Groups.Members(en);
            string tip = string.Join("\n", members.Select(m => Catalog.PathOf(m)).ToArray());
            if (!string.IsNullOrEmpty(en.shop)) tip = en.shop + "\n" + tip;
            if (!string.IsNullOrEmpty(en.boothTitle) && en.boothTitle != label) tip = en.boothTitle + "\n" + tip;

            Texture tex = Thumbs.ForEntry(en);
            if (tex == null)
            {
                var prefab = ThumbPrefab(en, path);
                if (prefab != null)
                {
                    tex = AssetPreview.GetAssetPreview(prefab);
                    if (tex == null) tex = AssetPreview.GetMiniThumbnail(prefab);
                }
            }
            DrawCardFace(r, tex, label, tip, cc);

            // まとめたフォルダの数（+1 など）／複数の商品で共有している素材（共通）
            if (members.Count > 1)
            {
                Rect gb = new Rect(r.x + 3f, r.y + r.width - 18f, 22f, 13f);
                EditorGUI.DrawRect(gb, new Color(0.3f, 0.3f, 0.3f, 0.85f));
                GUI.Label(gb, new GUIContent("+" + (members.Count - 1), "同じ商品のフォルダ " + members.Count + " 個をまとめています:\n" + tip), _badgeLabelLight);
            }
            else if (!string.IsNullOrEmpty(en.sharedIds))
            {
                Rect gb = new Rect(r.x + 3f, r.y + r.width - 18f, 30f, 13f);
                EditorGUI.DrawRect(gb, new Color(0.45f, 0.35f, 0.75f, 0.9f));
                var names = en.sharedIds.Split(',').Select(id => { var it = BlmData.Item(id); return it != null ? Titles.Clean(it.name) : id; });
                GUI.Label(gb, new GUIContent("共通", "複数の商品で共有している素材フォルダです:\n" + string.Join("\n", names.ToArray())), _badgeLabelLight);
            }

            // 印: お気に入り（★）／使用中（緑の点）／ BLM に新しいファイルあり（更新）／最近入れた（NEW）／BOOTH の紐付けが推定（?）
            if (en.boothConf == BlmLink.ConfGuess && !en.boothManual)
            {
                Rect q = new Rect(r.xMax - 15f, r.y + r.width - 18f, 12f, 13f);
                EditorGUI.DrawRect(q, new Color(0.3f, 0.3f, 0.3f, 0.85f));
                GUI.Label(q, new GUIContent("?", "BOOTH の紐付けは名前からの推定です。違っていたら右クリック → BOOTH → 候補から選ぶ・直す"), _badgeLabelLight);
            }
            float right = r.xMax - 3f;
            if (en.fav)
            {
                _starLabel.Draw(new Rect(right - 14f, r.y + 3f, 14f, 14f), new GUIContent("★"), false, false, false, false);
                right -= 15f;
            }
            if (_used != null && _used.Contains(en.guid))
                EditorGUI.DrawRect(new Rect(right - 9f, r.y + 6f, 8f, 8f), new Color(0.35f, 0.95f, 0.45f));

            Rect b = new Rect(r.x + 3f, r.y + 5f, 28f, 13f);
            if (_updated != null && _updated.Contains(en.guid))
            {
                EditorGUI.DrawRect(b, new Color(1f, 0.65f, 0.15f));
                _badgeLabel.Draw(b, new GUIContent("更新"), false, false, false, false);
            }
            else if (IsNew(en))
            {
                EditorGUI.DrawRect(b, new Color(0.45f, 0.9f, 0.55f));
                _badgeLabel.Draw(b, new GUIContent("NEW"), false, false, false, false);
            }
        }

        /// <summary>unitypackage のインポートで入ってから3日以内</summary>
        static bool IsNew(Entry en)
        {
            if (string.IsNullOrEmpty(en.package) || string.IsNullOrEmpty(en.importedAt)) return false;
            DateTime dt;
            if (!DateTime.TryParse(en.importedAt, out dt)) return false;
            return (DateTime.Now - dt).TotalDays < 3.0;
        }

        void DrawCardFace(Rect r, Texture tex, string label, string tooltip, Color color)
        {
            if (tex != null)
            {
                GUI.DrawTexture(new Rect(r.x + 3f, r.y + 5f, r.width - 6f, r.width - 8f), tex, ScaleMode.ScaleToFit);
                _cardLabel.Draw(new Rect(r.x + 1f, r.y + r.width - 2f, r.width - 2f, 28f),
                    new GUIContent(label, tooltip), false, false, false, false);
                return;
            }
            // サムネが無いものは、色つきタイルに名前を大きく出す
            Color tile = color;
            tile.a = 0.28f;
            Rect tr = new Rect(r.x + 3f, r.y + 5f, r.width - 6f, r.height - 8f);
            EditorGUI.DrawRect(tr, tile);
            _tileLabel.Draw(tr, new GUIContent(label, tooltip), false, false, false, false);
        }

        static void RevealFolder(string path)
        {
            var folder = AssetDatabase.LoadMainAssetAtPath(path);
            if (folder == null) return;
            Selection.activeObject = folder;
            EditorGUIUtility.PingObject(folder);
        }

        // ───────────────────────── 商品ビュー（右） ─────────────────────────
        void DrawProductContents(Rect pane)
        {
            var en = Catalog.Find(_sel);
            string path = Catalog.PathOf(en);
            if (en == null || string.IsNullOrEmpty(path))
            {
                GUILayout.FlexibleSpace();
                GUILayout.Label("左のカードを選ぶと、中身がここに出ます\n（カードを右クリックで BOOTH・移動などの操作）",
                    EditorStyles.centeredGreyMiniLabel);
                GUILayout.FlexibleSpace();
                return;
            }

            string key = "E:" + en.guid;
            if (_contentKey != key || _content == null)
            {
                BuildContent(Groups.Members(en).SelectMany(m => FilesUnder(Catalog.PathOf(m))).ToList(), true);
                _contentKey = key;
            }

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                EditorGUI.BeginChangeCheck();
                bool fav = GUILayout.Toggle(en.fav, new GUIContent("★", "お気に入り"), EditorStyles.toolbarButton, GUILayout.Width(22));
                string alias = EditorGUILayout.TextField(en.alias, EditorStyles.toolbarTextField);
                int oldCi = Cats.IndexOf(en.category);
                int ci = EditorGUILayout.Popup(oldCi, Cats.Names, EditorStyles.toolbarPopup, GUILayout.Width(104));
                GUILayout.Label("対応", EditorStyles.miniLabel, GUILayout.Width(26));
                string avatar = EditorGUILayout.TextField(en.avatar, EditorStyles.toolbarTextField, GUILayout.Width(86));
                if (EditorGUI.EndChangeCheck())
                {
                    en.fav = fav;
                    en.alias = alias;
                    en.avatar = avatar;
                    if (ci != oldCi)
                    {
                        en.catAuto = false; // 手で決めたカテゴリは、以後 BOOTH の情報で上書きしない
                        // 未分類を仕分け中なら、次の未分類へ自動で進む
                        string next = null;
                        if (_view == Cats.Unsorted && oldCi == Cats.Unsorted)
                        {
                            int idx = _list.IndexOf(en);
                            if (idx >= 0 && idx + 1 < _list.Count) next = _list[idx + 1].guid;
                            else if (idx > 0) next = _list[idx - 1].guid;
                        }
                        en.category = Cats.Names[ci];
                        if (next != null)
                        {
                            _sel = next;
                            _contentKey = null;
                            _scrollR = Vector2.zero;
                        }
                    }
                    Catalog.Save();
                }
                if (GUILayout.Button("操作", EditorStyles.toolbarDropDown, GUILayout.Width(44)))
                    ShowProductMenu(en);
            }

            DrawTypeTabsAndGrid(pane);
        }

        // ───────────────────────── BLM 未導入 ─────────────────────────
        void DrawBlmCards(Rect pane)
        {
            bool ready = Blm.Available && Blm.Loaded;
            HashSet<string> linked = ready ? LinkedIds() : null;

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                _search = KaihenKit.Core.KitUtil.SearchBox(_search);

                // BOOTH のカテゴリで絞り込み（情報を取得済みの商品だけが対象）
                if (ready)
                {
                    var cats = new List<string>();
                    foreach (var id in Blm.Ids)
                    {
                        if (linked.Contains(id)) continue;
                        var info = BlmMeta.GetInfo(id);
                        if (info == null || info.category.Length == 0 || cats.Contains(info.category)) continue;
                        cats.Add(info.category);
                    }
                    cats.Sort(StringComparer.Ordinal);
                    var names = new List<string> { "全カテゴリ" };
                    names.AddRange(cats);
                    int cur = Mathf.Max(0, names.IndexOf(_blmCat));
                    int sel = EditorGUILayout.Popup(cur, names.ToArray(), EditorStyles.toolbarPopup, GUILayout.Width(96));
                    _blmCat = sel <= 0 ? "" : names[sel];
                }
                _blmOwnedOnly = GUILayout.Toggle(_blmOwnedOnly,
                    new GUIContent("対応のみ", "持っているアバターの名前が商品名やタグに入っているものだけ"),
                    EditorStyles.toolbarButton, GUILayout.Width(56));
                if (GUILayout.Button("メニュー", EditorStyles.toolbarDropDown, GUILayout.Width(62)))
                    ShowGlobalMenu();
                _size = GUILayout.HorizontalSlider(_size, 56f, 150f, GUILayout.Width(50));
            }

            if (!Blm.Available)
            {
                EditorGUILayout.HelpBox("BOOTH Library Manager の保存フォルダが見つかりません。", MessageType.Info);
                if (GUILayout.Button("保存フォルダを設定…")) _pending = PickBlmRoot;
                return;
            }
            if (!Blm.Loaded && _pending == null && Event.current.type == EventType.Repaint)
            {
                _pending = () => Blm.Refresh(); // 初回は保存フォルダをスキャン
                return;
            }
            if (!ready) return;

            DrawIndexStatus();
            if (BoothFetcher.BulkRemaining > 0)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label("BOOTH から情報を取得中…　残り " + BoothFetcher.BulkRemaining + " 件", EditorStyles.miniLabel);
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("中止", EditorStyles.miniButton, GUILayout.Width(40))) BoothFetcher.CancelBulk();
                }
            }

            IEnumerable<string> q = Blm.Ids.Where(id => !linked.Contains(id));
            if (_blmCat.Length > 0)
            {
                string cat = _blmCat;
                q = q.Where(id =>
                {
                    var info = BlmMeta.GetInfo(id);
                    return info != null && info.category == cat;
                });
            }
            if (_blmOwnedOnly)
            {
                q = q.Where(id =>
                {
                    var info = BlmMeta.GetInfo(id);
                    return info != null && Avatars.OwnedMatch(info.name + " " + info.tags);
                });
            }
            if (!string.IsNullOrEmpty(_search))
            {
                string s = _search;
                q = q.Where(id =>
                {
                    var info = BlmMeta.GetInfo(id);
                    return KaihenKit.Core.KitUtil.Search(s, info != null ? info.name : null, info != null ? info.tags : null, info != null ? info.shop : null, Blm.DisplayOf(id));
                });
            }
            _blmList = q.ToList();

            if (_blmList.Count == 0)
            {
                GUILayout.Label(_blmCat.Length > 0 || _blmOwnedOnly || !string.IsNullOrEmpty(_search)
                    ? "条件に合う商品がありません（絞り込みは、情報を取得済みの商品が対象です）"
                    : "未導入の商品はありません", EditorStyles.centeredGreyMiniLabel);
                return;
            }

            var list = _blmList;
            _scrollM = Grid(_scrollM, pane.width, pane.height, list.Count, _size, _size + 28f,
                (cell, i) => DrawBlmCard(cell, list[i]));
        }

        void DrawBlmCard(Rect r, string id)
        {
            var e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition))
            {
                _selBlm = id;
                GUI.FocusControl(null);
                e.Use();
                Repaint();
            }
            if (e.type != EventType.Repaint) return;

            Color cc = new Color(0.95f, 0.45f, 0.35f);
            EditorGUI.DrawRect(r, _selBlm == id ? new Color(0.24f, 0.49f, 0.90f, 0.45f) : new Color(1f, 1f, 1f, 0.05f));
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 3f), cc);

            var info = BlmMeta.GetInfo(id);
            Texture tex = Thumbs.Get("blm_" + id);
            if (tex == null || info == null || !info.full)
                BoothFetcher.EnqueueBlm(id); // 見えているカードの分だけ取りに行く

            string label = info != null && info.name.Length > 0 ? Titles.Clean(info.name) : Blm.DisplayOf(id);
            string tip = "BOOTH 商品ID " + id;
            if (info != null)
            {
                if (info.shop.Length > 0) tip = info.shop + "\n" + tip;
                if (info.category.Length > 0) tip = info.category + "\n" + tip;
                if (info.name.Length > 0) tip = info.name + "\n" + tip;
            }
            DrawCardFace(r, tex, label, tip, cc);

            // 持っているアバターに対応していそうなら青い点
            if (info != null && Avatars.OwnedMatch(info.name + " " + info.tags))
                EditorGUI.DrawRect(new Rect(r.xMax - 12f, r.y + 6f, 8f, 8f), new Color(0.35f, 0.7f, 1f));
        }

        void DrawBlmDetail()
        {
            if (string.IsNullOrEmpty(_selBlm) || !Blm.Available)
            {
                GUILayout.FlexibleSpace();
                GUILayout.Label("購入済みで、このプロジェクトにまだ入れていない商品です\nカードを選ぶと unitypackage の一覧が出ます",
                    EditorStyles.centeredGreyMiniLabel);
                GUILayout.FlexibleSpace();
                return;
            }

            string id = _selBlm;
            if (_blmPathsFor != id)
            {
                _blmPaths = Blm.LivePaths(id);
                _blmPathsFor = id;
            }

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                var info = BlmMeta.GetInfo(id);
                string title = info != null && info.name.Length > 0 ? Titles.Clean(info.name) : Blm.DisplayOf(id);
                GUILayout.Label(new GUIContent(title, info != null ? info.name : ""), EditorStyles.boldLabel);
                if (info != null && (info.category.Length > 0 || info.shop.Length > 0))
                    GUILayout.Label(info.category + "　" + info.shop, EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("BOOTHページ", EditorStyles.toolbarButton, GUILayout.Width(84)))
                    Application.OpenURL("https://booth.pm/ja/items/" + id);
                if (GUILayout.Button("フォルダを開く", EditorStyles.toolbarButton, GUILayout.Width(84)))
                {
                    string dir = Blm.FolderOf(id);
                    if (dir != null) EditorUtility.RevealInFinder(dir);
                }
            }

            _scrollR = EditorGUILayout.BeginScrollView(_scrollR);
            if (_blmPaths.Count == 0)
                GUILayout.Label("unitypackage が見つかりません", EditorStyles.centeredGreyMiniLabel);

            string root = (Blm.FolderOf(id) ?? "").Replace('\\', '/');
            foreach (var p in _blmPaths)
            {
                string full = p;
                using (new EditorGUILayout.HorizontalScope())
                {
                    string rel = Path.GetDirectoryName(full).Replace('\\', '/');
                    if (root.Length > 0 && rel.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        rel = rel.Substring(root.Length).TrimStart('/');
                    GUILayout.Label(new GUIContent(Path.GetFileName(full), full), GUILayout.MinWidth(60));
                    GUILayout.Label(rel, EditorStyles.miniLabel, GUILayout.MinWidth(20));
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("インポート", GUILayout.Width(72)))
                        _pending = () =>
                        {
                            BlmLink.PendingImportId = id;
                            AssetDatabase.ImportPackage(full, true);
                        };
                }
            }
            GUILayout.Space(4);
            GUILayout.Label("インポートすると自動でカタログに登録され、この一覧から消えます", EditorStyles.centeredGreyMiniLabel);
            EditorGUILayout.EndScrollView();
        }

        void PickBlmRoot()
        {
            string dir = EditorUtility.OpenFolderPanel("BOOTH Library Manager の保存フォルダ", Blm.Root, "");
            if (string.IsNullOrEmpty(dir)) return;
            Blm.Root = dir;
            SessionState.SetBool(BlmRefreshedKey, false);
            ShowNotification(new GUIContent("BLMフォルダを設定しました"));
        }

        // ───────────────────────── アセット検索（Project 全体） ─────────────────────────
        void DrawSearchPanel()
        {
            GUILayout.Space(4);
            GUILayout.Label("Project 全体からアセット名で探します", EditorStyles.miniLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                string q = EditorGUILayout.DelayedTextField(_query);
                if (q != _query)
                {
                    _query = q;
                    string run = q;
                    _pending = () => RunSearch(run);
                }
                if (GUILayout.Button("検索", GUILayout.Width(48)))
                {
                    string run = _query;
                    _pending = () => RunSearch(run);
                }
            }
            GUILayout.Label("例: normal / _mask / hair　（入力して Enter）", EditorStyles.centeredGreyMiniLabel);

            if (_history.Count == 0) return;
            GUILayout.Space(2);
            GUILayout.Label("最近の検索", EditorStyles.miniBoldLabel);
            _scrollM = EditorGUILayout.BeginScrollView(_scrollM);
            foreach (var h in _history.ToArray())
            {
                Rect r = GUILayoutUtility.GetRect(0f, 18f, GUILayout.ExpandWidth(true));
                var e = Event.current;
                if (e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition))
                {
                    string run = h;
                    _query = h;
                    _pending = () => RunSearch(run);
                    GUI.FocusControl(null);
                    e.Use();
                }
                if (e.type != EventType.Repaint) continue;
                if (_queryRun == h) EditorGUI.DrawRect(r, new Color(0.24f, 0.49f, 0.90f, 0.40f));
                EditorStyles.label.Draw(new Rect(r.x + 6f, r.y, r.width - 8f, 17f), new GUIContent(h), false, false, false, false);
            }
            EditorGUILayout.EndScrollView();
        }

        void RunSearch(string query)
        {
            query = (query ?? "").Trim();
            _queryRun = query;
            _searchPaths = null;
            _contentKey = null;
            _scrollR = Vector2.zero;
            _csearch = "";
            if (query.Length == 0) return;

            var paths = new List<string>();
            var seen = new HashSet<string>();
            try
            {
                foreach (var g in AssetDatabase.FindAssets(query, new[] { "Assets" }))
                {
                    string p = AssetDatabase.GUIDToAssetPath(g);
                    if (string.IsNullOrEmpty(p) || !seen.Add(p) || AssetDatabase.IsValidFolder(p)) continue;
                    paths.Add(p);
                    if (paths.Count >= 1000) break;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] 検索に失敗: " + ex.Message);
            }
            _searchPaths = paths;

            _history.Remove(query);
            _history.Insert(0, query);
            if (_history.Count > 12) _history.RemoveRange(12, _history.Count - 12);
            EditorPrefs.SetString(HistoryKey, string.Join("\n", _history.ToArray()));
        }

        void DrawSearchContents(Rect pane)
        {
            if (_searchPaths == null)
            {
                GUILayout.FlexibleSpace();
                GUILayout.Label("左の欄に名前を入れて Enter を押すと、ここに結果が出ます", EditorStyles.centeredGreyMiniLabel);
                GUILayout.FlexibleSpace();
                return;
            }

            string key = "Q:" + _queryRun + ":" + _searchPaths.Count;
            if (_contentKey != key || _content == null)
            {
                BuildContent(_searchPaths, true);
                _contentKey = key;
            }

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.Label("「" + _queryRun + "」 " + _searchPaths.Count + " 件" +
                                (_searchPaths.Count >= 1000 ? "（多いので先頭1000件）" : ""), EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
            }
            DrawTypeTabsAndGrid(pane);
        }

        // ───────────────────────── アバター参照 ─────────────────────────
        void DrawAvatarPanel()
        {
            GUILayout.Space(4);
            using (new EditorGUILayout.HorizontalScope())
            {
                _avatar = (GameObject)EditorGUILayout.ObjectField(_avatar, typeof(GameObject), true);
                if (GUILayout.Button("選択中", GUILayout.Width(52)) && Selection.activeGameObject != null)
                    _avatar = Selection.activeGameObject.transform.root.gameObject;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                _includePackages = GUILayout.Toggle(_includePackages, "Packagesも含む", GUILayout.Width(110));
                using (new EditorGUI.DisabledScope(_avatar == null))
                {
                    if (GUILayout.Button("使っているアセットを調べる"))
                        _pending = ScanAvatar;
                }
            }

            if (_avatarGroups == null)
            {
                EditorGUILayout.HelpBox(
                    "Hierarchy のアバターを入れて調べると、そのアバターが実際に参照している" +
                    "アセットだけが右に出ます。", MessageType.Info);
                return;
            }

            _scrollM = EditorGUILayout.BeginScrollView(_scrollM);
            AvatarRow("すべて", "", _avatarPaths.Count);
            foreach (var kv in _avatarGroups)
            {
                string label = Path.GetFileName(kv.Key);
                var en = Catalog.Find(AssetDatabase.AssetPathToGUID(kv.Key));
                if (en != null && !string.IsNullOrEmpty(en.alias)) label = en.alias;
                AvatarRow(label, kv.Key, kv.Value);
            }
            EditorGUILayout.EndScrollView();
        }

        void AvatarRow(string label, string prefix, int count)
        {
            Rect r = GUILayoutUtility.GetRect(0f, 18f, GUILayout.ExpandWidth(true));
            var e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition))
            {
                _avatarPrefix = prefix;
                _contentKey = null;
                _scrollR = Vector2.zero;
                e.Use();
                Repaint();
            }
            if (e.type != EventType.Repaint) return;
            if (_avatarPrefix == prefix) EditorGUI.DrawRect(r, new Color(0.24f, 0.49f, 0.90f, 0.40f));
            EditorStyles.label.Draw(new Rect(r.x + 6f, r.y, r.width - 46f, 17f),
                new GUIContent(label, prefix), false, false, false, false);
            _countLabel.Draw(new Rect(r.xMax - 40f, r.y + 1f, 34f, 15f),
                new GUIContent(count.ToString()), false, false, false, false);
        }

        void ScanAvatar()
        {
            _avatarPaths = new List<string>();
            _avatarGroups = new List<KeyValuePair<string, int>>();
            _avatarPrefix = "";
            _contentKey = null;
            if (_avatar == null) return;

            var entryPaths = new HashSet<string>();
            foreach (var en in Catalog.Data.entries)
            {
                string p = Catalog.PathOf(en);
                if (!string.IsNullOrEmpty(p)) entryPaths.Add(p);
            }

            var counts = new Dictionary<string, int>();
            var seen = new HashSet<string>();
            try
            {
                foreach (var o in EditorUtility.CollectDependencies(new UnityEngine.Object[] { _avatar }))
                {
                    if (o == null) continue;
                    string p = AssetDatabase.GetAssetPath(o);
                    if (string.IsNullOrEmpty(p)) continue;
                    bool inAssets = p.StartsWith("Assets/", StringComparison.Ordinal);
                    bool inPackages = p.StartsWith("Packages/", StringComparison.Ordinal);
                    if (!inAssets && !(_includePackages && inPackages)) continue;
                    if (SkipExt.Contains(Path.GetExtension(p).ToLowerInvariant())) continue;
                    if (!seen.Add(p)) continue;
                    _avatarPaths.Add(p);

                    // 登録済み商品のフォルダ単位でまとめる。未登録なら上から2階層目
                    string group = null;
                    string d = Catalog.Parent(p);
                    while (d.Length > 0)
                    {
                        if (entryPaths.Contains(d)) group = d;
                        d = Catalog.Parent(d);
                    }
                    if (group == null)
                    {
                        string[] parts = p.Split('/');
                        group = parts.Length >= 3 ? parts[0] + "/" + parts[1] : parts[0];
                    }
                    int c;
                    counts.TryGetValue(group, out c);
                    counts[group] = c + 1;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] アバターの参照調査に失敗: " + ex.Message);
            }
            _avatarGroups = counts.OrderByDescending(k => k.Value).ToList();
        }

        void DrawAvatarContents(Rect pane)
        {
            if (_avatarPaths == null)
            {
                GUILayout.FlexibleSpace();
                GUILayout.Label("アバターを指定して「使っているアセットを調べる」を押してください",
                    EditorStyles.centeredGreyMiniLabel);
                GUILayout.FlexibleSpace();
                return;
            }

            string key = "V:" + _avatarPrefix + ":" + _avatarPaths.Count;
            if (_contentKey != key || _content == null)
            {
                IEnumerable<string> src = _avatarPaths;
                if (_avatarPrefix.Length > 0)
                {
                    string pre = _avatarPrefix + "/";
                    src = _avatarPaths.Where(p => p.StartsWith(pre, StringComparison.Ordinal));
                }
                BuildContent(src, true);
                _contentKey = key;
            }

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.Label((_avatar != null ? _avatar.name : "アバター") + " が使っているアセット", EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("棚にする", EditorStyles.toolbarButton, GUILayout.Width(60)))
                {
                    _pending = () =>
                    {
                        var s = NewShelf();
                        s.name = _avatar != null ? _avatar.name : "アバター";
                        foreach (var list in _content)
                            foreach (var p in list)
                            {
                                string g = AssetDatabase.AssetPathToGUID(p);
                                if (!string.IsNullOrEmpty(g) && !s.guids.Contains(g)) s.guids.Add(g);
                            }
                        ShelfStore.Save();
                        ShowNotification(new GUIContent("棚「" + s.name + "」を作りました"));
                    };
                }
            }
            DrawTypeTabsAndGrid(pane);
        }

        // ───────────────────────── 棚 ─────────────────────────
        Shelf NewShelf()
        {
            var data = ShelfStore.Data;
            var s = new Shelf { color = ShelfPalette[data.shelves.Count % ShelfPalette.Length] };
            data.shelves.Add(s);
            return s;
        }

        void DrawShelfCards(Rect pane)
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                if (GUILayout.Button("＋ 棚を追加", EditorStyles.toolbarButton, GUILayout.Width(80)))
                {
                    _pending = () =>
                    {
                        NewShelf();
                        _selShelf = ShelfStore.Data.shelves.Count - 1;
                        _contentKey = null;
                        ShelfStore.Save();
                    };
                }
                GUILayout.Label("Project からアセットを棚へドラッグで追加", EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
                _size = GUILayout.HorizontalSlider(_size, 56f, 150f, GUILayout.Width(50));
            }

            var shelves = ShelfStore.Data.shelves;
            // 先頭は「最近さわったもの」
            _scrollM = Grid(_scrollM, pane.width, pane.height, shelves.Count + 1, _size, _size * 0.6f,
                (cell, i) => DrawShelfTile(cell, i - 1));
        }

        void DrawShelfTile(Rect r, int index)
        {
            var shelves = ShelfStore.Data.shelves;
            Shelf s = index >= 0 && index < shelves.Count ? shelves[index] : null;
            var e = Event.current;

            if (e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition))
            {
                _selShelf = index;
                _contentKey = null;
                _scrollR = Vector2.zero;
                GUI.FocusControl(null);
                e.Use();
                Repaint();
            }
            else if (s != null && (e.type == EventType.DragUpdated || e.type == EventType.DragPerform) &&
                     r.Contains(e.mousePosition))
            {
                DragAndDrop.visualMode = DragAndDropVisualMode.Link;
                if (e.type == EventType.DragPerform)
                {
                    DragAndDrop.AcceptDrag();
                    foreach (var o in DragAndDrop.objectReferences)
                    {
                        string p = AssetDatabase.GetAssetPath(o);
                        if (string.IsNullOrEmpty(p)) continue;
                        string g = AssetDatabase.AssetPathToGUID(p);
                        if (!string.IsNullOrEmpty(g) && !s.guids.Contains(g)) s.guids.Add(g);
                    }
                    ShelfStore.Save();
                    _selShelf = index;
                    _contentKey = null;
                }
                e.Use();
            }

            if (e.type != EventType.Repaint) return;

            Color c = s != null ? s.color : new Color(0.7f, 0.7f, 0.7f);
            Color bg = c;
            bg.a = _selShelf == index ? 0.55f : 0.25f;
            EditorGUI.DrawRect(r, bg);
            c.a = 1f;
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, 3f), c);
            string label = s != null
                ? s.name + "\n(" + s.guids.Count + ")"
                : "最近さわったもの\n(" + ShelfStore.Data.recent.Count + ")";
            _tileLabel.Draw(r, new GUIContent(label), false, false, false, false);
        }

        void DrawShelfContents(Rect pane)
        {
            var data = ShelfStore.Data;
            if (_selShelf >= data.shelves.Count) _selShelf = -1;
            Shelf s = _selShelf >= 0 ? data.shelves[_selShelf] : null;
            List<string> guids = s != null ? s.guids : data.recent;

            string key = "S:" + _selShelf + ":" + guids.Count;
            if (_contentKey != key || _content == null)
            {
                BuildContent(guids.Select(AssetDatabase.GUIDToAssetPath), s != null);
                _contentKey = key;
            }

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                if (s != null)
                {
                    EditorGUI.BeginChangeCheck();
                    string name = EditorGUILayout.TextField(s.name, EditorStyles.toolbarTextField);
                    Color col = EditorGUILayout.ColorField(GUIContent.none, s.color, false, false, false, GUILayout.Width(36));
                    if (EditorGUI.EndChangeCheck())
                    {
                        s.name = name;
                        s.color = col;
                        ShelfStore.Save();
                    }
                    if (GUILayout.Button("棚を削除", EditorStyles.toolbarButton, GUILayout.Width(60)))
                    {
                        _pending = () =>
                        {
                            if (!EditorUtility.DisplayDialog("棚を削除",
                                    "棚「" + s.name + "」を削除しますか？\n（アセット自体は消えません）", "削除", "やめる"))
                                return;
                            data.shelves.Remove(s);
                            _selShelf = -1;
                            _contentKey = null;
                            ShelfStore.Save();
                        };
                    }
                }
                else
                {
                    GUILayout.Label("最近さわったもの", EditorStyles.boldLabel);
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("履歴を消す", EditorStyles.toolbarButton, GUILayout.Width(70)))
                    {
                        _pending = () =>
                        {
                            data.recent.Clear();
                            _contentKey = null;
                            ShelfStore.Save();
                        };
                    }
                }
            }
            DrawTypeTabsAndGrid(pane);
        }

        // ───────────────────────── メニュー ─────────────────────────
        void ShowProductMenu(Entry en)
        {
            string path = Catalog.PathOf(en);
            string id = Blm.IdOf(en.boothUrl);
            var menu = new GenericMenu();

            menu.AddItem(new GUIContent(en.fav ? "★ お気に入りから外す" : "★ お気に入りに追加"), false, () =>
            {
                en.fav = !en.fav;
                Catalog.Save();
                Repaint();
            });
            menu.AddItem(new GUIContent("フォルダをProjectで表示"), false, () => RevealFolder(path));
            var members = Groups.Members(en);
            if (members.Count > 1)
            {
                foreach (var m in members)
                {
                    var mm = m;
                    string mp = Catalog.PathOf(mm);
                    menu.AddItem(new GUIContent("まとめたフォルダ/" + mp.Replace("/", "／")), false, () => RevealFolder(mp));
                }
                menu.AddItem(new GUIContent("まとめたフォルダ/まとめをやめて別々のカードにする"), false, () =>
                {
                    foreach (var m in members) m.noMerge = true;
                    Catalog.Save();
                    _contentKey = null;
                    Repaint();
                });
            }
            else if (en.noMerge)
            {
                menu.AddItem(new GUIContent("同じ商品のフォルダとまとめる"), false, () =>
                {
                    string myId = Blm.IdOf(en.boothUrl);
                    foreach (var e2 in Catalog.Data.entries)
                        if (Blm.IdOf(e2.boothUrl) == myId) e2.noMerge = false;
                    Catalog.Save();
                    _contentKey = null;
                    Repaint();
                });
            }
            foreach (var sh in Groups.SharedFor(Blm.IdOf(en.boothUrl)))
            {
                var shared = sh;
                menu.AddItem(new GUIContent("共通素材/" + Path.GetFileName(Catalog.PathOf(shared)).Replace("/", "／")), false, () =>
                {
                    _view = VAll;
                    _search = "";
                    Select(shared);
                    RevealFolder(Catalog.PathOf(shared));
                    Repaint();
                });
            }

            // 情報（読むだけ）
            if (!string.IsNullOrEmpty(en.boothTitle))
                menu.AddDisabledItem(new GUIContent("情報/BOOTH: " + en.boothTitle.Replace("/", "／")));
            if (!string.IsNullOrEmpty(en.shop))
                menu.AddDisabledItem(new GUIContent("情報/ショップ: " + en.shop.Replace("/", "／")));
            if (!string.IsNullOrEmpty(en.package))
                menu.AddDisabledItem(new GUIContent("情報/入れたパッケージ: " + en.package.Replace("/", "／")));
            menu.AddDisabledItem(new GUIContent("情報/登録日: " + en.importedAt));
            menu.AddDisabledItem(new GUIContent("情報/場所: " + path.Replace("/", "／")));
            menu.AddSeparator("");

            // BLM にある unitypackage をここから入れ直せる（更新のとき用）
            if (id != null)
            {
                var live = Blm.LivePaths(id);
                foreach (var p in live.Take(15))
                {
                    string full = p;
                    menu.AddItem(new GUIContent("BLMからインポート/" + Path.GetFileName(full).Replace("/", "／")), false,
                        () =>
                        {
                            BlmLink.PendingImportId = id;
                            AssetDatabase.ImportPackage(full, true);
                        });
                }
                if (_updated != null && _updated.Contains(en.guid))
                {
                    menu.AddItem(new GUIContent("「更新」の印を消す（確認済みにする）"), false, () =>
                    {
                        en.blmSeen = Blm.LiveNames(id);
                        _updated.Remove(en.guid);
                        SessionState.SetString(UpdatedKey, string.Join(",", _updated.ToArray()));
                        Catalog.Save();
                        Repaint();
                    });
                }
            }

            menu.AddItem(new GUIContent("BOOTH/候補から選ぶ・直す…"), false, () => BoothPickWindow.Open(en));
            menu.AddItem(new GUIContent("BOOTH/コピーしたURLからサムネと名前を取得"), false, () =>
            {
                en.boothManual = true;
                en.boothConf = BlmLink.ConfSure;
                if (!en.thumbManual) Thumbs.Clear(en.guid);
                BoothFetcher.Start(en, EditorGUIUtility.systemCopyBuffer, msg =>
                {
                    ShowNotification(new GUIContent(msg));
                    Repaint();
                });
            });
            menu.AddItem(new GUIContent("BOOTH/名前でBOOTHを検索（ブラウザ）"), false, () =>
            {
                string q = string.IsNullOrEmpty(en.alias) ? Path.GetFileName(path) : en.alias;
                Application.OpenURL("https://booth.pm/ja/search/" + Uri.EscapeDataString(q));
            });
            if (id != null)
                menu.AddItem(new GUIContent("BOOTH/商品ページを開く"), false, () => Application.OpenURL(en.boothUrl));
            else
                menu.AddDisabledItem(new GUIContent("BOOTH/商品ページを開く"));
            string blmDir = Blm.FolderOf(id);
            if (blmDir != null)
                menu.AddItem(new GUIContent("BOOTH/BLMの保存フォルダを開く"), false, () => EditorUtility.RevealInFinder(blmDir));
            else
                menu.AddDisabledItem(new GUIContent("BOOTH/BLMの保存フォルダを開く"));
            if (id != null)
            {
                menu.AddItem(new GUIContent("BOOTH/BOOTHとのリンクを外す"), false, () =>
                {
                    BlmLink.Unlink(en);
                    en.boothManual = true; // 自動で付け直さない
                    Catalog.Save();
                    Repaint();
                });
            }

            menu.AddItem(new GUIContent("サムネ/Projectで選択中の画像を使う"), false, () =>
            {
                string tp = AssetDatabase.GetAssetPath(Selection.activeObject);
                bool ok = false;
                try
                {
                    if (!string.IsNullOrEmpty(tp) && File.Exists(tp))
                        ok = Thumbs.SetFromBytes(en.guid, File.ReadAllBytes(tp));
                    if (ok) en.thumbManual = true;
                }
                catch
                {
                    ok = false;
                }
                ShowNotification(new GUIContent(ok ? "サムネを設定しました" : "PNG か JPG の画像を選択してください"));
                Repaint();
            });
            menu.AddItem(new GUIContent("サムネ/Projectで選択中のPrefabを代表にする"), false, () =>
            {
                var go = Selection.activeObject as GameObject;
                string tp = go == null ? null : AssetDatabase.GetAssetPath(go);
                if (string.IsNullOrEmpty(tp))
                {
                    ShowNotification(new GUIContent("Prefab を選択してください"));
                    return;
                }
                en.thumbGuid = AssetDatabase.AssetPathToGUID(tp);
                _thumbObjs.Remove(en.guid);
                Thumbs.Clear(en.guid);
                Catalog.Save();
                Repaint();
            });
            menu.AddItem(new GUIContent("サムネ/自動に戻す"), false, () =>
            {
                en.thumbManual = false;
                en.thumbGuid = "";
                _thumbObjs.Remove(en.guid);
                Thumbs.Clear(en.guid);
                Catalog.Save();
                Repaint();
            });

            menu.AddSeparator("");
            if (AssetDatabase.GetSubFolders(path).Length > 0)
            {
                menu.AddItem(new GUIContent("中のフォルダを別々の商品にする"), false, () =>
                {
                    int n = SplitEntry(en, true);
                    Catalog.Save();
                    ShowNotification(new GUIContent(n + " 個の商品に分けました"));
                    Repaint();
                });
            }
            if (Catalog.CanMove(en))
            {
                string cf = Cats.FolderFor(Cats.IndexOf(en.category));
                menu.AddItem(new GUIContent("「" + cf + "」フォルダへ移動"), false, () =>
                {
                    Catalog.MoveGroup(en);
                    Catalog.Save();
                    Repaint();
                });
            }
            if (!string.IsNullOrEmpty(en.originalPath) && en.originalPath != path)
            {
                menu.AddItem(new GUIContent("元の場所に戻す"), false, () =>
                {
                    Catalog.RestoreGroup(en);
                    Catalog.Save();
                    Repaint();
                });
            }
            menu.AddItem(new GUIContent("カタログから外す"), false, () =>
            {
                Catalog.Data.entries.Remove(en);
                if (_sel == en.guid) _sel = null;
                Catalog.Save();
                Repaint();
            });
            CatalogHooks.InvokeProductMenu(menu, path, string.IsNullOrEmpty(en.alias) ? Path.GetFileName(path) : en.alias);
            menu.ShowAsContext();
        }

        void ShowGlobalMenu()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("おまかせ整理（登録 → BLM照合 → 自動仕分け を一度に）"), false, AutoSetup);
            menu.AddItem(new GUIContent("クレジット（使用アセット一覧）を作る…"), false, () => CreditWindow.Open(null));
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("一括登録（Assets直下とカテゴリフォルダの中）"), false, RegisterAll);
            menu.AddItem(new GUIContent("ショップ名フォルダを商品ごとに分ける"), false, SplitShops);
            menu.AddItem(new GUIContent("登録を整理（深い階層の登録を商品にまとめる）"), false, () =>
            {
                int n = Catalog.Normalize();
                Catalog.Save();
                _sel = null;
                _contentKey = null;
                ShowNotification(new GUIContent(n + " 件をまとめ直しました"));
                Repaint();
            });
            menu.AddItem(new GUIContent("未分類を自動仕分け"), false, AutoSort);
            menu.AddItem(new GUIContent("カテゴリ別フォルダへまとめる…"), false, MoveAll);
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("印を更新/シーンで使用中かを調べ直す"), false, () =>
            {
                ComputeUsage();
                ShowNotification(new GUIContent("使用中: " + _used.Count + " 商品"));
                Repaint();
            });
            menu.AddItem(new GUIContent("印を更新/BLMの更新を調べ直す"), false, () =>
            {
                ComputeUpdates();
                ShowNotification(new GUIContent("更新あり: " + _updated.Count + " 商品"));
                Repaint();
            });
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("BLM連携/BLMと照合し直す（正確・おすすめ）"), false, BlmLinkAll);
            menu.AddItem(new GUIContent("BLM連携/取得に失敗したサムネを取り直す"), false, () =>
            {
                BoothFetcher.ClearFailed();
                foreach (var e in Catalog.Data.entries)
                    if (!string.IsNullOrEmpty(e.boothUrl) && !Thumbs.Exists("blm_" + Blm.IdOf(e.boothUrl))) BoothFetcher.EnqueueEntry(e);
                Repaint();
            });
            if (BoothFetcher.BulkRemaining > 0)
                menu.AddItem(new GUIContent("BLM連携/まとめて取得を中止（残り " + BoothFetcher.BulkRemaining + "）"), false,
                    () => BoothFetcher.CancelBulk());
            else
                menu.AddItem(new GUIContent("BLM連携/未導入の全商品の情報をまとめて取得"), false, BulkFetch);
            menu.AddItem(new GUIContent("BLM連携/BLMフォルダを全部スキャンし直す"), false, () =>
            {
                if (!Blm.Available)
                {
                    ShowNotification(new GUIContent("先にBLMの保存フォルダを設定してください"));
                    return;
                }
                int n = Blm.Rescan();
                ShowNotification(new GUIContent("unitypackage を " + n + " 個見つけました"));
            });
            menu.AddItem(new GUIContent("BLM連携/保存フォルダを設定…"), false, PickBlmRoot);
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("消えたフォルダの登録を掃除"), false, () =>
            {
                int n = Catalog.Data.entries.RemoveAll(e => string.IsNullOrEmpty(Catalog.PathOf(e)));
                Catalog.Save();
                ShowNotification(new GUIContent(n + " 件を掃除しました"));
            });
            menu.ShowAsContext();
        }

        // ───────────────────────── 操作 ─────────────────────────
        void HandleFolderDrop()
        {
            var e = Event.current;
            if (e.type != EventType.DragUpdated && e.type != EventType.DragPerform) return;
            var folders = (DragAndDrop.paths ?? new string[0]).Where(AssetDatabase.IsValidFolder).ToList();
            if (folders.Count == 0) return;

            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (e.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                Entry last = null;
                foreach (var f in folders)
                {
                    // ドラッグで入れたものは、指定されたフォルダそのものを1商品として登録する
                    var en = Catalog.Register(f, null, null);
                    if (en == null) continue;
                    en.manual = true;
                    last = en;
                }
                if (last != null)
                {
                    _view = VAll;
                    Select(last);
                }
                Catalog.Save();
            }
            e.Use();
        }

        /// <summary>初回や、しばらく放っておいた後に押す用。確認ダイアログなしで全部やる（ファイルは動かさない）。</summary>
        void AutoSetup()
        {
            RegisterAll();
            Catalog.Normalize();
            Catalog.Save();
            if (Blm.Available) BlmLinkAll();
            AutoSort();
            ComputeUsage();
            _sel = null;
            _contentKey = null;
            ShowNotification(new GUIContent("整理しました（" + Catalog.Data.entries.Count + " 商品）"));
            Repaint();
        }

        void RegisterAll()
        {
            int n = 0;
            try
            {
                var tops = AssetDatabase.GetSubFolders("Assets");
                for (int i = 0; i < tops.Length; i++)
                {
                    string f = tops[i];
                    string name = Path.GetFileName(f);
                    EditorUtility.DisplayProgressBar("一括登録", name, (float)i / tops.Length);
                    if (Array.IndexOf(Reserved, name) >= 0) continue;

                    if (Cats.RootCategory(name) >= 0)
                    {
                        // カテゴリフォルダは、その中のフォルダを1つずつ商品として登録
                        foreach (var sub in AssetDatabase.GetSubFolders(f))
                            n += Catalog.RegisterSmart(sub, null).Count;
                        continue;
                    }
                    if (name.StartsWith("@", StringComparison.Ordinal)) continue; // @作業用 など
                    n += Catalog.RegisterSmart(f, null).Count;
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            n += Catalog.SyncConverted();
            Catalog.Save();
            ShowNotification(new GUIContent(n + " 個を登録しました"));
            Repaint();
        }

        /// <summary>1つの商品を、中のフォルダごとの商品に分ける。分けた数を返す。</summary>
        int SplitEntry(Entry en, bool manual)
        {
            string path = Catalog.PathOf(en);
            if (string.IsNullOrEmpty(path)) return 0;
            var subs = AssetDatabase.GetSubFolders(path);
            if (subs.Length == 0) return 0;

            string shop = string.IsNullOrEmpty(en.shop) ? Path.GetFileName(path) : en.shop;
            Catalog.Data.entries.Remove(en);
            Thumbs.Clear(en.guid);
            if (_sel == en.guid) _sel = null;
            Catalog.Find(null); // 索引は次の Register で作り直される

            int n = 0;
            foreach (var sub in subs)
            {
                bool existed = Catalog.Find(AssetDatabase.AssetPathToGUID(sub)) != null;
                var c = Catalog.Register(sub, null, Path.GetFileName(sub));
                if (c == null || existed) continue;
                if (manual) c.manual = true;
                if (string.IsNullOrEmpty(c.shop)) c.shop = shop;
                if (Cats.IndexOf(c.category) == Cats.Unsorted && Cats.IndexOf(en.category) != Cats.Unsorted)
                    c.category = en.category;
                if (string.IsNullOrEmpty(c.avatar)) c.avatar = en.avatar;
                n++;
            }
            return n;
        }

        void SplitShops()
        {
            var shops = Catalog.Data.entries
                .Where(e => !e.manual && !string.IsNullOrEmpty(Catalog.PathOf(e)) &&
                            Catalog.TargetPathOf(Catalog.PathOf(e), null) == null)
                .ToList();
            if (shops.Count == 0)
            {
                EditorUtility.DisplayDialog("ショップ名フォルダを分ける",
                    "ショップ名フォルダと判定されたものはありませんでした。\n" +
                    "個別に分けたいときは、カードを右クリック →「中のフォルダを別々の商品にする」を使ってください。", "OK");
                return;
            }

            string preview = string.Join("\n", shops.Take(15).Select(s =>
                "・" + Path.GetFileName(Catalog.PathOf(s)) + "（" +
                AssetDatabase.GetSubFolders(Catalog.PathOf(s)).Length + " フォルダ）").ToArray());
            if (shops.Count > 15) preview += "\n…ほか " + (shops.Count - 15) + " 個";

            if (!EditorUtility.DisplayDialog("ショップ名フォルダを分ける",
                    "次のフォルダを、1つ下のフォルダごとの商品に分けて登録し直します。\n" +
                    "（ファイルは移動しません。カタログ上の登録だけが変わります）\n\n" + preview, "分ける", "やめる"))
                return;

            int n = 0;
            foreach (var s in shops) n += SplitEntry(s, false);
            Catalog.Normalize();
            Catalog.Save();
            ShowNotification(new GUIContent(shops.Count + " 個のショップを " + n + " 商品に分けました"));
            Repaint();
        }

        void AutoSort()
        {
            int n = 0;
            var entries = Catalog.Data.entries;
            try
            {
                // BOOTH に結び付いている商品は、BOOTH のカテゴリとタグを優先して使う
                foreach (var en in entries)
                {
                    string id = Blm.IdOf(en.boothUrl);
                    if (id == null) continue;
                    if (!BlmMeta.HasFull(id))
                    {
                        BoothFetcher.EnqueueEntry(en); // 旧バージョンで名前しか取っていない分は取り直す（裏で進む）
                        continue;
                    }
                    int before = Cats.IndexOf(en.category);
                    Catalog.ApplyBooth(en, id);
                    if (before == Cats.Unsorted && Cats.IndexOf(en.category) != Cats.Unsorted) n++;
                }

                for (int i = 0; i < entries.Count; i++)
                {
                    var en = entries[i];
                    if (Cats.IndexOf(en.category) != Cats.Unsorted) continue;
                    string path = Catalog.PathOf(en);
                    if (string.IsNullOrEmpty(path)) continue;
                    EditorUtility.DisplayProgressBar("自動仕分け", en.alias, (float)i / entries.Count);
                    string g = Catalog.Guess(path, en.alias + " " + en.package);
                    if (Cats.IndexOf(g) == Cats.Unsorted) continue;
                    en.category = g;
                    n++;
                }

                // 対応アバター: 「アバター本体」のフォルダ名が名前に含まれていたら入れる
                var avatars = new List<string>();
                foreach (var en in entries)
                {
                    if (Cats.IndexOf(en.category) != Cats.AvatarBase) continue;
                    string p = Catalog.PathOf(en);
                    if (string.IsNullOrEmpty(p)) continue;
                    string name = Path.GetFileName(p);
                    if (name.Length >= 3) avatars.Add(name);
                }
                foreach (var en in entries)
                {
                    if (!string.IsNullOrEmpty(en.avatar)) continue;
                    if (Cats.IndexOf(en.category) == Cats.AvatarBase) continue;
                    string p = Catalog.PathOf(en);
                    if (string.IsNullOrEmpty(p)) continue;
                    string text = Path.GetFileName(p) + " " + en.alias + " " + en.package;
                    foreach (var a in avatars)
                    {
                        if (text.IndexOf(a, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        en.avatar = a;
                        break;
                    }
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            Catalog.Save();
            ShowNotification(new GUIContent(n + " 個を自動で仕分けました"));
            Repaint();
        }

        void BulkFetch()
        {
            if (!Blm.Available)
            {
                ShowNotification(new GUIContent("先にBLMの保存フォルダを設定してください"));
                return;
            }
            Blm.Refresh();
            var linked = LinkedIds();
            var ids = Blm.Ids.Where(id => !linked.Contains(id) &&
                                          !(BlmMeta.HasFull(id) && Thumbs.Exists("blm_" + id))).ToList();
            if (ids.Count == 0)
            {
                ShowNotification(new GUIContent("すべて取得済みです"));
                return;
            }
            if (!EditorUtility.DisplayDialog("まとめて取得",
                    ids.Count + " 件の商品名・カテゴリ・サムネを BOOTH から順番に取得します。\n" +
                    "1件ずつ裏で進むので、その間も作業できます（目安: 100件で1〜2分）。\n" +
                    "取得した情報は全プロジェクト共通で保存され、次からは取りに行きません。", "取得する", "やめる"))
                return;
            BoothFetcher.StartBulk(ids);
        }

        void BlmLinkAll()
        {
            if (!Blm.Available && !BlmData.Available)
            {
                EditorUtility.DisplayDialog("BLM連携",
                    "BOOTH Library Manager のデータが見つかりません。\n" +
                    "BLM をインストールしているか、「メニュー > BLM連携 > 保存フォルダを設定…」を確認してください。", "OK");
                return;
            }
            RunRelink(true);
        }

        /// <summary>
        /// 照合し直す。まず今ある情報ですぐ照合し、unitypackage の中身の索引が足りなければ裏で作って、できたらもう一度照合する
        /// </summary>
        void RunRelink(bool ask)
        {
            BoothFetcher.Done = msg => { ShowNotification(new GUIContent(msg)); Repaint(); };
            var rep = BlmLink.RelinkAll();
            ShowRelinkReport(rep, false);

            int missing = GuidIndex.Missing();
            if (missing == 0) return;
            if (ask && !EditorUtility.DisplayDialog("BLM と正確に照合",
                    "BLM フォルダの unitypackage " + missing + " 個の中身を読んで、どの商品から入れたフォルダかを正確に調べます。\n\n" +
                    "・裏で進むので、その間も作業できます（初回は数分〜十数分。2回目からは増えた分だけ）\n" +
                    "・読むだけで、BLM のファイルは変更しません\n" +
                    "・終わったら自動でもう一度照合します", "読み込む", "あとで"))
                return;
            GuidIndex.Start(() =>
            {
                var r2 = BlmLink.RelinkAll();
                ShowRelinkReport(r2, true);
                Repaint();
            });
        }

        void ShowRelinkReport(BlmLink.Report r, bool precise)
        {
            string msg = (precise ? "中身で照合しました：" : "照合しました：") +
                         "直した " + r.fixedLinks + "・新しく見つけた " + r.newLinks + "・根拠がなく外した " + r.dropped +
                         "（確認済み " + r.sure + " / 推定 " + r.guess + "）";
            Debug.Log("[アセットカタログ] " + msg);
            ShowNotification(new GUIContent(msg));
        }

        void MoveAll()
        {
            var targets = Catalog.Data.entries.Where(e => !Groups.IsHidden(e) && Catalog.CanMove(e)).ToList();
            if (targets.Count == 0)
            {
                EditorUtility.DisplayDialog("カテゴリ別フォルダへまとめる",
                    "移動できるものがありません。\n" +
                    "「未分類」「シェーダー」「ツール」は移動しません。先にカテゴリを付けてください。", "OK");
                return;
            }

            string preview = string.Join("\n", targets.Take(12).Select(t =>
                "・" + t.alias + " → " + Cats.FolderFor(Cats.IndexOf(t.category))).ToArray());
            if (targets.Count > 12) preview += "\n…ほか " + (targets.Count - 12) + " 個";

            if (!EditorUtility.DisplayDialog("カテゴリ別フォルダへまとめる",
                    targets.Count + " 個のフォルダをカテゴリ別フォルダへ移動します。\n" +
                    "（各商品の「操作 > 元の場所に戻す」で戻せます）\n\n" + preview, "移動する", "やめる"))
                return;

            int ok = 0;
            try
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    EditorUtility.DisplayProgressBar("カテゴリ別フォルダへまとめる", targets[i].alias, (float)i / targets.Count);
                    if (Catalog.MoveGroup(targets[i]) > 0) ok++;
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            Catalog.Save();
            AssetDatabase.Refresh();
            ShowNotification(new GUIContent(ok + " / " + targets.Count + " 個を移動しました"));
            Repaint();
        }
    }
}
#endif
