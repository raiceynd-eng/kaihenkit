// 改変キット 共通部品（ほかのツールから使う小物と、ホーム画面・旧版の掃除）
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.Core
{
    public static class KitUtil
    {
        public const string MenuRoot = "Tools/改変キット/";
        public const string GeneratedDir = "Assets/KaihenKit_Generated";

        /// <summary>親をたどって VRC Avatar Descriptor の付いたオブジェクトを探す（無ければ一番上）</summary>
        public static GameObject FindAvatarRoot(GameObject go)
        {
            if (go == null) return null;
            for (var t = go.transform; t != null; t = t.parent)
                if (t.GetComponent("VRCAvatarDescriptor") != null) return t.gameObject;
            return go.transform.root.gameObject;
        }

        public static bool IsAvatar(GameObject go)
        {
            return go != null && go.GetComponent("VRCAvatarDescriptor") != null;
        }

        /// <summary>シーン上のアバターを全部</summary>
        public static List<GameObject> SceneAvatars()
        {
            var list = new List<GameObject>();
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            {
                var sc = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                if (!sc.isLoaded) continue;
                foreach (var r in sc.GetRootGameObjects())
                    if (IsAvatar(r)) list.Add(r);
            }
            return list;
        }

        /// <summary>選択中のものからアバターを推定（無ければ、表示中のアバターを優先）</summary>
        public static GameObject GuessAvatar()
        {
            if (Selection.activeGameObject != null)
            {
                var a = FindAvatarRoot(Selection.activeGameObject);
                if (IsAvatar(a)) return a;
            }
            // 今シーンに表示されている（オンになっている）アバターを優先。アクティブなシーンの物をその次に
            var active = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            return SceneAvatars()
                .OrderByDescending(x => x.activeInHierarchy)
                .ThenByDescending(x => x.scene == active)
                .FirstOrDefault();
        }

        /// <summary>顔のメッシュ（Viseme に使っているもの → 直下の Body）</summary>
        public static SkinnedMeshRenderer FindFaceMesh(GameObject avatar)
        {
            if (avatar == null) return null;
            // EditorOnly meshes are removed at upload (a chimera keeps the other avatar's face that way), so they are skipped
            var desc = avatar.GetComponent("VRCAvatarDescriptor");
            if (desc != null)
            {
                var so = new SerializedObject(desc);
                var p = so.FindProperty("VisemeSkinnedMesh");
                if (p != null && p.objectReferenceValue is SkinnedMeshRenderer smr && !IsEditorOnly(smr.transform)) return smr;
            }
            foreach (Transform t in avatar.transform)
            {
                if (t.name != "Body" || IsEditorOnly(t)) continue;
                var b = t.GetComponent<SkinnedMeshRenderer>();
                if (b != null && b.sharedMesh != null && b.sharedMesh.blendShapeCount > 0) return b;
            }
            return avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(s => s.sharedMesh != null && !IsEditorOnly(s.transform))
                .OrderByDescending(s => s.sharedMesh.blendShapeCount)
                .FirstOrDefault();
        }

        /// <summary>Whether the object or a parent is tagged EditorOnly (removed at upload)</summary>
        public static bool IsEditorOnly(Transform t)
        {
            for (; t != null; t = t.parent)
                if (t.CompareTag("EditorOnly")) return true;
            return false;
        }

        /// <summary>
        /// The mesh an animation path points to. Several objects can share a path (a chimera that keeps the other avatar's
        /// "Body" as EditorOnly and names the new face "Body" too); Unity uses the first, but EditorOnly ones are gone after
        /// upload. So meshes not EditorOnly and with the shape key come first
        /// </summary>
        public static SkinnedMeshRenderer MeshAt(GameObject avatar, string path, string shape = null)
        {
            if (avatar == null) return null;
            var cur = new List<Transform> { avatar.transform };
            if (!string.IsNullOrEmpty(path))
                foreach (var seg in path.Split('/'))
                {
                    var next = new List<Transform>();
                    foreach (var c in cur)
                        foreach (Transform ch in c)
                            if (ch.name == seg) next.Add(ch);
                    cur = next;
                    if (cur.Count == 0) return null;
                }
            SkinnedMeshRenderer best = null;
            int bestScore = -1;
            foreach (var t in cur)
            {
                var r = t.GetComponent<SkinnedMeshRenderer>();
                if (r == null) continue;
                int score = (IsEditorOnly(t) ? 0 : 2) + (shape != null && r.sharedMesh != null && r.sharedMesh.GetBlendShapeIndex(shape) >= 0 ? 4 : 0);
                if (score > bestScore) { best = r; bestScore = score; }
            }
            return best;
        }

        /// <summary>
        /// The body mesh (for clothes: shrink keys, shape sync). Recent avatars split the face and the body,
        /// with the body in "Body_Secondary", so that name comes first; then the lip sync mesh, then "Body"
        /// </summary>
        public static SkinnedMeshRenderer FindBodyMesh(GameObject avatar)
        {
            if (avatar == null) return null;
            foreach (Transform t in avatar.transform)
                if (string.Equals(t.name, "Body_Secondary", StringComparison.OrdinalIgnoreCase) && t.GetComponent<SkinnedMeshRenderer>() != null)
                    return t.GetComponent<SkinnedMeshRenderer>();
            return FindFaceMesh(avatar);
        }

        public static string RelativePath(Transform t, Transform root)
        {
            return AnimationUtility.CalculateTransformPath(t, root);
        }

        public static void EnsureFolder(string path)
        {
            if (string.IsNullOrEmpty(path) || AssetDatabase.IsValidFolder(path)) return;
            var segs = path.Split('/');
            string cur = segs[0];
            for (int i = 1; i < segs.Length; i++)
            {
                string next = cur + "/" + segs[i];
                if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(cur, segs[i]);
                cur = next;
            }
        }

        public static string SafeFileName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "_";
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s.Replace('/', '_');
        }

        /// <summary>
        /// Path of a file or folder generated for this avatar. pathFor turns a name ("Avatar", "Avatar_2", ...) into a path.
        /// Avatars with the same name (e.g. in another scene) get "_2", "_3"... so they never overwrite each other's files.
        /// Returns the path this avatar already uses; otherwise the first one that does not exist yet.
        /// </summary>
        public static string AvatarAssetPath(GameObject avatar, Func<string, string> pathFor)
        {
            string baseName = SafeFileName(avatar != null ? avatar.name : "");
            string free = null;
            for (int n = 1; n <= 30; n++)
            {
                string p = pathFor(n == 1 ? baseName : baseName + "_" + n);
                bool exists = AssetDatabase.IsValidFolder(p) || File.Exists(p);
                if (!exists)
                {
                    if (free == null) free = p;
                    continue;
                }
                if (avatar != null && UsesAssetsUnder(avatar, p)) return p;
            }
            return free ?? pathFor(baseName + "_" + Guid.NewGuid().ToString("N").Substring(0, 6));
        }

        /// <summary>Whether a component under the avatar references the asset at path (or anything inside the folder at path)</summary>
        public static bool UsesAssetsUnder(GameObject avatar, string path)
        {
            if (avatar == null || string.IsNullOrEmpty(path)) return false;
            bool folder = AssetDatabase.IsValidFolder(path);
            string prefix = path + "/";
            foreach (var c in avatar.GetComponentsInChildren<Component>(true))
            {
                if (c == null || c is Transform) continue;
                var it = new SerializedObject(c).GetIterator();
                while (it.Next(true))
                {
                    if (it.propertyType != SerializedPropertyType.ObjectReference) continue;
                    int id = it.objectReferenceInstanceIDValue;
                    if (id == 0) continue;
                    string p = AssetDatabase.GetAssetPath(id);
                    if (string.IsNullOrEmpty(p)) continue;
                    if (folder ? p.StartsWith(prefix, StringComparison.Ordinal) : p == path) return true;
                }
            }
            return false;
        }

        /// <summary>Whether a renderer outside the avatar (in the open scenes) uses this material</summary>
        public static bool MaterialUsedOutside(Material mat, GameObject avatar)
        {
            if (mat == null) return false;
            foreach (var r in UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (r == null || (avatar != null && r.transform.IsChildOf(avatar.transform))) continue;
                if (EditorUtility.IsPersistent(r)) continue;
                foreach (var m in r.sharedMaterials)
                    if (m == mat) return true;
            }
            return false;
        }

        public static bool Has(string text, string search)
        {
            return !string.IsNullOrEmpty(text) && text.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Search box for editor windows. EditorGUILayout (not GUILayout) so Japanese IME input works.
        /// </summary>
        public static string SearchBox(string value, params GUILayoutOption[] options)
        {
            return EditorGUILayout.TextField(value ?? "", EditorStyles.toolbarSearchField, options);
        }

        /// <summary>
        /// Text for loose search: full/half width and hiragana/katakana are treated the same, case ignored
        /// （「るみな」「ﾙﾐﾅ」で「ルミナ」、「ＬＵＭＩＮＡ」で「lumina」が見つかる）
        /// </summary>
        public static string SearchNorm(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            try { s = s.Normalize(System.Text.NormalizationForm.FormKC); }
            catch (Exception) { }
            var sb = new System.Text.StringBuilder(s.Length);
            foreach (char c0 in s)
            {
                char c = c0;
                if (c >= '\u30A1' && c <= '\u30F6') c = (char)(c - 0x60); // katakana → hiragana
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        /// <summary>
        /// Every word of the query (split by spaces, half or full width) is found in at least one of the fields.
        /// Loose match: see SearchNorm.
        /// </summary>
        public static bool Search(string query, params string[] fields)
        {
            var words = SearchNorm(query).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return true;
            var norm = new string[fields.Length];
            for (int i = 0; i < fields.Length; i++) norm[i] = SearchNorm(fields[i]);
            foreach (var w in words)
            {
                bool hit = false;
                foreach (var f in norm)
                    if (f.IndexOf(w, StringComparison.Ordinal) >= 0) { hit = true; break; }
                if (!hit) return false;
            }
            return true;
        }

        public static bool HasAny(string text, IEnumerable<string> keys)
        {
            if (string.IsNullOrEmpty(text)) return false;
            foreach (var k in keys)
                if (!string.IsNullOrEmpty(k) && text.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        // ───── 撮影（アイコン・表情サムネ用） ─────
        const int CaptureLayer = 31;

        /// <summary>
        /// 指定したレンダラーだけを写した画像を作る（背景は透明）。
        /// focus を中心に、forward 方向から distance 離れて撮る。
        /// </summary>
        public static Texture2D Capture(IEnumerable<Renderer> renderers, Vector3 focus, Vector3 forward, float distance,
            float fov, int size, Color background)
        {
            var list = renderers.Where(r => r != null).ToList();
            var layers = list.Select(r => r.gameObject.layer).ToList();
            var cam = new GameObject("KaihenKitCaptureCamera") { hideFlags = HideFlags.HideAndDontSave }.AddComponent<Camera>();
            var rt = RenderTexture.GetTemporary(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var prev = RenderTexture.active;
            Texture2D tex = null;
            try
            {
                foreach (var r in list) r.gameObject.layer = CaptureLayer;
                cam.enabled = false;
                cam.cullingMask = 1 << CaptureLayer;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = background;
                cam.fieldOfView = fov;
                cam.nearClipPlane = 0.005f;
                cam.farClipPlane = 50f;
                if (forward.sqrMagnitude < 1e-6f) forward = Vector3.forward;
                cam.transform.position = focus + forward.normalized * distance;
                cam.transform.LookAt(focus);
                cam.targetTexture = rt;
                cam.Render();
                RenderTexture.active = rt;
                tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
                tex.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                tex.Apply();
            }
            finally
            {
                for (int i = 0; i < list.Count; i++) list[i].gameObject.layer = layers[i];
                cam.targetTexture = null;
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.DestroyImmediate(cam.gameObject);
            }
            return tex;
        }

        /// <summary>レンダラー全体が収まるように撮る（アイコン用）</summary>
        public static Texture2D CaptureFit(IEnumerable<Renderer> renderers, Vector3 forward, int size)
        {
            var list = renderers.Where(r => r != null && r.enabled).ToList();
            if (list.Count == 0) return null;
            var b = list[0].bounds;
            foreach (var r in list) b.Encapsulate(r.bounds);
            float radius = Mathf.Max(b.extents.magnitude, 0.01f);
            const float fov = 25f;
            float dist = radius / Mathf.Sin(fov * 0.5f * Mathf.Deg2Rad);
            return Capture(list, b.center, forward, dist, fov, size, new Color(0, 0, 0, 0));
        }

        /// <summary>PNG を保存する。同じ名前があれば上書き（撮り直すたびに「名前 1.png」が増えないように）</summary>
        public static string SavePng(Texture2D tex, string folder, string name)
        {
            return IconCapture.SaveOverwrite(tex, folder, name);
        }
    }

    // ───────────────────────── ホーム画面 ─────────────────────────
    public class KaihenKitHome : EditorWindow
    {
        struct ToolInfo
        {
            public string name, desc, menu;
            public string group; // shown under this group's button (opens and closes)
        }

        const string FaceGroup = "表情改変";
        const string OpenKey = "KaihenKit.Home.Open.";

        static readonly ToolInfo[] Tools =
        {
            new ToolInfo { name = "アセットカタログ", desc = "入れた商品をサムネで探す・BOOTH連携・未導入・クレジット出力", menu = KitUtil.MenuRoot + "アセットカタログ" },
            new ToolInfo { name = "パーツ組み合わせ", desc = "衣装ごとに使うパーツだけ残して組み合わせる（A の上着＋B のスカートなど）。骨は追従する分だけ残す・元に戻せる", menu = KitUtil.MenuRoot + "パーツ組み合わせ" },
            new ToolInfo { name = "衣装メニュー作成", desc = "トグル・体型ラジアル・シェイプキー同期・貫通対策・コーデ・アイコン", menu = KitUtil.MenuRoot + "衣装メニュー作成" },
            new ToolInfo { name = "マテリアル", desc = "テクスチャ・MatCap の差し替え（シェーダー違いもOK）、色違い・色の変更、設定コピー（体に合わせる）、Poiyomi のロック解除", menu = KitUtil.MenuRoot + "マテリアル・テクスチャ" },
            new ToolInfo { name = "体型・位置調整", desc = "胸・脚の長さ・小顔などのスライダーやシーンのハンドルで体型を変える。プリセット、衣装にも反映、足を床に・視点を目に自動で合わせる", menu = KitUtil.MenuRoot + "体型・位置調整" },
            new ToolInfo { name = "表情メニュー作成", desc = "アニメを入れるだけでジェスチャー表情・メニューで表情選択・パターン切り替え・なめらかな遷移を作る（MAで非破壊）", menu = KitUtil.MenuRoot + "表情改変/表情メニュー作成", group = FaceGroup },
            new ToolInfo { name = "フェイスビューアー", desc = "たくさんの表情アニメーションを顔のサムネで一覧。クリックで確認、ドラッグで欄へ入れる", menu = KitUtil.MenuRoot + "表情改変/フェイスビューアー", group = FaceGroup },
            new ToolInfo { name = "表情作成", desc = "スライダーで表情を作って保存、強さ違い・左右反転、サムネ一覧", menu = KitUtil.MenuRoot + "表情改変/表情作成", group = FaceGroup },
            new ToolInfo { name = "MMD 対応", desc = "MMD ワールドで表情が動かない原因を調べて、アップロード時に直す（表情 FX の上書き・口パク／まばたきのぶつかり・キメラの顔）", menu = KitUtil.MenuRoot + "表情改変/MMD 対応", group = FaceGroup },
            new ToolInfo { name = "メニュープレビュー", desc = "ゲーム内メニューの完成形を確認、bit残量、いらない項目を非破壊で隠す・ギミックごと外す", menu = KitUtil.MenuRoot + "メニュープレビュー" },
            new ToolInfo { name = "負荷チェック", desc = "ランクの内訳、あと何を減らせば上がるか、外したらどうなるか", menu = KitUtil.MenuRoot + "負荷チェック" },
            new ToolInfo { name = "バウンズ・明るさ統一", desc = "消える・ちらつく・パーツごとに明るさが違う、を直す", menu = KitUtil.MenuRoot + "バウンズ・明るさ統一" },
        };

        Vector2 _scroll;

        void OnEnable()
        {
            KitVersion.Checked += Repaint;
            KitVersion.CheckIfDue();
        }

        void OnDisable()
        {
            KitVersion.Checked -= Repaint;
        }

        [MenuItem(KitUtil.MenuRoot + "ホーム", priority = 0)]
        static void Open()
        {
            var w = GetWindow<KaihenKitHome>();
            w.titleContent = new GUIContent("改変キット");
            w.minSize = new Vector2(320, 240);
        }

        void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("改変キット", new GUIStyle(EditorStyles.boldLabel) { fontSize = 15 });
                GUILayout.FlexibleSpace();
                var cur = KitVersion.Current;
                GUILayout.Label(cur != null ? "v" + cur : "（VCC 以外で導入）", EditorStyles.miniLabel);
                if (GUILayout.Button(new GUIContent("更新を確認", "GitHub に新しい版があるか確認します"), EditorStyles.miniButton, GUILayout.Width(72)))
                    KitVersion.CheckIfDue(true);
            }
            if (KitVersion.HasUpdate)
                EditorGUILayout.HelpBox("新しい版 " + KitVersion.Latest + " があります。VCC（または ALCOM）の「Manage Project」で改変キットを更新してください。", MessageType.Info);
            GUILayout.Label("使いたいツールを押してください。Hierarchy の EO / 表示ボタンは常に有効です。", EditorStyles.wordWrappedMiniLabel);
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            var shownGroups = new HashSet<string>();
            foreach (var t in Tools)
            {
                if (t.group == null)
                {
                    ToolRow(t, 0);
                    continue;
                }
                if (!shownGroups.Add(t.group)) continue;
                // Group: one button that opens to show its tools
                var members = Tools.Where(x => x.group == t.group).ToList();
                bool open = EditorPrefs.GetBool(OpenKey + t.group, false);
                using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    if (GUILayout.Button((open ? "▼ " : "▶ ") + t.group, GUILayout.Width(130), GUILayout.Height(32)))
                    {
                        open = !open;
                        EditorPrefs.SetBool(OpenKey + t.group, open);
                    }
                    GUILayout.Label(open ? "使うツールを下から選んでください" : string.Join("・", members.Select(m => m.name).ToArray()) + "（押すと選べます）", EditorStyles.wordWrappedMiniLabel);
                }
                if (open)
                    foreach (var m in members) ToolRow(m, 20);
            }
            EditorGUILayout.EndScrollView();
        }

        void ToolRow(ToolInfo t, float indent)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(indent);
                using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    if (GUILayout.Button(t.name, GUILayout.Width(130 - indent), GUILayout.Height(32)))
                    {
                        if (!EditorApplication.ExecuteMenuItem(t.menu))
                        {
                            ShowNotification(new GUIContent("このツールは今は使えません（Modular Avatar やアバター用の VRChat SDK が必要なものがあります）"));
                        }
                    }
                    GUILayout.Label(t.desc, EditorStyles.wordWrappedMiniLabel);
                }
            }
        }
    }

    // ───────────────────────── 旧版（単体ファイル版）の検出 ─────────────────────────
    [InitializeOnLoad]
    static class LegacyCleaner
    {
        const string SkipKey = "KaihenKit.LegacySkip";

        static readonly string[][] Legacy =
        {
            new[] { "AssetCatalog", "namespace AssetCatalogTool" },
            new[] { "AvatarShelf", "namespace AvatarShelfTool" },
            new[] { "OutfitToggleGenerator", "namespace OutfitToggleGenerator" },
            new[] { "CompactHierarchyToggles", "namespace CompactHierarchy" },
        };

        static LegacyCleaner()
        {
            EditorApplication.delayCall += Check;
        }

        [MenuItem(KitUtil.MenuRoot + "その他/旧版のファイルを探して削除", priority = 900)]
        static void CheckManual()
        {
            SessionState.SetBool(SkipKey, false);
            Check(true);
        }

        static void Check()
        {
            Check(false);
        }

        static void Check(bool manual)
        {
            if (!manual && SessionState.GetBool(SkipKey, false)) return;
            var found = new List<string>();
            foreach (var row in Legacy)
            {
                foreach (var g in AssetDatabase.FindAssets(row[0] + " t:MonoScript"))
                {
                    string p = AssetDatabase.GUIDToAssetPath(g);
                    if (string.IsNullOrEmpty(p) || p.StartsWith("Assets/KaihenKit/", StringComparison.Ordinal) || p.StartsWith("Packages/", StringComparison.Ordinal)) continue;
                    if (!p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) continue;
                    if (Path.GetFileNameWithoutExtension(p) != row[0]) continue;
                    try
                    {
                        if (File.ReadAllText(p).Contains(row[1])) found.Add(p);
                    }
                    catch
                    {
                        // 読めないものは対象外
                    }
                }
            }
            if (found.Count == 0)
            {
                if (manual) EditorUtility.DisplayDialog("改変キット", "旧版のファイルは見つかりませんでした。", "OK");
                return;
            }
            int r = EditorUtility.DisplayDialogComplex("改変キット：旧版が見つかりました",
                "改変キットに統合された旧版のファイルが残っています。\n両方あると、ボタンやメニューが二重に出ます。\n\n" +
                string.Join("\n", found.ToArray()) +
                "\n\nゴミ箱へ移動しますか？（登録データ・サムネはそのまま引き継がれます）",
                "ゴミ箱へ移動", "今回は何もしない", "このセッションでは聞かない");
            if (r == 2) SessionState.SetBool(SkipKey, true);
            if (r != 0) return;
            foreach (var p in found) AssetDatabase.MoveAssetToTrash(p);
            AssetDatabase.Refresh();
        }
    }
}
#endif
