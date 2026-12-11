// 負荷チェック：VRChat SDK と同じ計算でランクを出し、「どこが原因か」「あと何を減らせば上がるか」「外したらどうなるか」を見る
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using KaihenKit.Core;
using UnityEditor;
using UnityEngine;
using UnityEngine.Profiling;
using VRC.SDKBase.Validation.Performance;
using VRC.SDKBase.Validation.Performance.Stats;

namespace KaihenKit.Performance
{
    public class PerformanceWindow : EditorWindow
    {
        static readonly AvatarPerformanceCategory[] Shown =
        {
            AvatarPerformanceCategory.PolyCount,
            AvatarPerformanceCategory.TextureMegabytes,
            AvatarPerformanceCategory.SkinnedMeshCount,
            AvatarPerformanceCategory.MeshCount,
            AvatarPerformanceCategory.MaterialCount,
            AvatarPerformanceCategory.PhysBoneComponentCount,
            AvatarPerformanceCategory.PhysBoneTransformCount,
            AvatarPerformanceCategory.PhysBoneColliderCount,
            AvatarPerformanceCategory.PhysBoneCollisionCheckCount,
            AvatarPerformanceCategory.ContactCount,
            AvatarPerformanceCategory.ConstraintsCount,
            AvatarPerformanceCategory.BoneCount,
            AvatarPerformanceCategory.AnimatorCount,
            AvatarPerformanceCategory.ParticleSystemCount,
            AvatarPerformanceCategory.AudioSourceCount,
            AvatarPerformanceCategory.LightCount,
            AvatarPerformanceCategory.ClothCount,
        };

        static readonly string[] PlatformNames = { "PC", "Quest / スマホ" };

        // Max Size before "半分に", per texture GUID (this project only), so it can be put back
        const string TexSizesPath = "Library/KaihenKit/texture_max_sizes.txt";
        static Dictionary<string, int> s_texSizes;

        static Dictionary<string, int> TexSizes
        {
            get
            {
                if (s_texSizes != null) return s_texSizes;
                s_texSizes = new Dictionary<string, int>();
                try
                {
                    if (System.IO.File.Exists(TexSizesPath))
                        foreach (var line in System.IO.File.ReadAllLines(TexSizesPath))
                        {
                            var kv = line.Split('\t');
                            if (kv.Length == 2 && int.TryParse(kv[1], out int v)) s_texSizes[kv[0]] = v;
                        }
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[改変キット] テクスチャの元のサイズを読めませんでした: " + e.Message);
                }
                return s_texSizes;
            }
        }

        static void SaveTexSizes()
        {
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(TexSizesPath));
                System.IO.File.WriteAllLines(TexSizesPath, TexSizes.Select(kv => kv.Key + "\t" + kv.Value));
            }
            catch (Exception e)
            {
                Debug.LogWarning("[改変キット] テクスチャの元のサイズを保存できませんでした: " + e.Message);
            }
        }
        static readonly string[] TabNames = { "内訳", "パーツ別（外したら）", "テクスチャ" };

        class PartResult
        {
            public string name;
            public GameObject go;
            public float[] delta; // カテゴリごとの減る量
            public PerformanceRating overallWithout;
            public bool active;
        }

        class TexRow
        {
            public Texture tex;
            public long bytes;
            public int users;
        }

        GameObject _avatar;
        int _platform;
#pragma warning disable 0169, 0414
        bool _afterBuild;
#pragma warning restore 0169, 0414
        int _tab;
        Vector2 _scroll;
        AvatarPerformanceStats _stats;
        PerformanceRating _overall;
        List<PartResult> _parts = new List<PartResult>();
        List<TexRow> _textures = new List<TexRow>();
        string _note = "";
        PerformanceRating _goal = PerformanceRating.Medium;

        [MenuItem(KitUtil.MenuRoot + "負荷チェック", priority = 60)]
        static void Open()
        {
            var w = GetWindow<PerformanceWindow>();
            w.titleContent = new GUIContent("負荷チェック");
            w.minSize = new Vector2(380, 300);
            if (w._avatar == null) w._avatar = KitUtil.GuessAvatar();
        }

        bool Mobile
        {
            get { return _platform == 1; }
        }

        // ───── 値の取り出し ─────
        static float V(int? x)
        {
            return x ?? 0;
        }

        static float V(float? x)
        {
            return x ?? 0;
        }

        static float Value(AvatarPerformanceStats s, AvatarPerformanceCategory c)
        {
            var pb = s.physBone;
            switch (c)
            {
                case AvatarPerformanceCategory.PolyCount: return V(s.polyCount);
                case AvatarPerformanceCategory.TextureMegabytes: return V(s.textureMegabytes);
                case AvatarPerformanceCategory.SkinnedMeshCount: return V(s.skinnedMeshCount);
                case AvatarPerformanceCategory.MeshCount: return V(s.meshCount);
                case AvatarPerformanceCategory.MaterialCount: return V(s.materialCount);
                case AvatarPerformanceCategory.PhysBoneComponentCount: return pb.HasValue ? pb.Value.componentCount : 0;
                case AvatarPerformanceCategory.PhysBoneTransformCount: return pb.HasValue ? pb.Value.transformCount : 0;
                case AvatarPerformanceCategory.PhysBoneColliderCount: return pb.HasValue ? pb.Value.colliderCount : 0;
                case AvatarPerformanceCategory.PhysBoneCollisionCheckCount: return pb.HasValue ? pb.Value.collisionCheckCount : 0;
                case AvatarPerformanceCategory.ContactCount: return V(s.contactCount);
                case AvatarPerformanceCategory.ConstraintsCount: return V(s.constraintsCount);
                case AvatarPerformanceCategory.BoneCount: return V(s.boneCount);
                case AvatarPerformanceCategory.AnimatorCount: return V(s.animatorCount);
                case AvatarPerformanceCategory.ParticleSystemCount: return V(s.particleSystemCount);
                case AvatarPerformanceCategory.AudioSourceCount: return V(s.audioSourceCount);
                case AvatarPerformanceCategory.LightCount: return V(s.lightCount);
                case AvatarPerformanceCategory.ClothCount: return V(s.clothCount);
            }
            return 0;
        }

        static float Limit(AvatarPerformanceStatsLevel l, AvatarPerformanceCategory c)
        {
            switch (c)
            {
                case AvatarPerformanceCategory.PolyCount: return l.polyCount;
                case AvatarPerformanceCategory.TextureMegabytes: return l.textureMegabytes;
                case AvatarPerformanceCategory.SkinnedMeshCount: return l.skinnedMeshCount;
                case AvatarPerformanceCategory.MeshCount: return l.meshCount;
                case AvatarPerformanceCategory.MaterialCount: return l.materialCount;
                case AvatarPerformanceCategory.PhysBoneComponentCount: return l.physBone.componentCount;
                case AvatarPerformanceCategory.PhysBoneTransformCount: return l.physBone.transformCount;
                case AvatarPerformanceCategory.PhysBoneColliderCount: return l.physBone.colliderCount;
                case AvatarPerformanceCategory.PhysBoneCollisionCheckCount: return l.physBone.collisionCheckCount;
                case AvatarPerformanceCategory.ContactCount: return l.contactCount;
                case AvatarPerformanceCategory.ConstraintsCount: return l.constraintsCount;
                case AvatarPerformanceCategory.BoneCount: return l.boneCount;
                case AvatarPerformanceCategory.AnimatorCount: return l.animatorCount;
                case AvatarPerformanceCategory.ParticleSystemCount: return l.particleSystemCount;
                case AvatarPerformanceCategory.AudioSourceCount: return l.audioSourceCount;
                case AvatarPerformanceCategory.LightCount: return l.lightCount;
                case AvatarPerformanceCategory.ClothCount: return l.clothCount;
            }
            return float.MaxValue;
        }

        static Color RatingColor(PerformanceRating r)
        {
            switch (r)
            {
                case PerformanceRating.Excellent: return new Color(0.35f, 0.85f, 0.45f);
                case PerformanceRating.Good: return new Color(0.55f, 0.85f, 0.35f);
                case PerformanceRating.Medium: return new Color(0.95f, 0.8f, 0.25f);
                case PerformanceRating.Poor: return new Color(1f, 0.55f, 0.2f);
                case PerformanceRating.VeryPoor: return new Color(1f, 0.3f, 0.3f);
            }
            return Color.gray;
        }

        static string RatingName(PerformanceRating r)
        {
            switch (r)
            {
                case PerformanceRating.Excellent: return "Excellent";
                case PerformanceRating.Good: return "Good";
                case PerformanceRating.Medium: return "Medium";
                case PerformanceRating.Poor: return "Poor";
                case PerformanceRating.VeryPoor: return "Very Poor";
            }
            return "-";
        }

        static string CategoryName(AvatarPerformanceCategory c)
        {
            switch (c)
            {
                case AvatarPerformanceCategory.PolyCount: return "ポリゴン数";
                case AvatarPerformanceCategory.TextureMegabytes: return "テクスチャメモリ (MB)";
                case AvatarPerformanceCategory.SkinnedMeshCount: return "スキンメッシュ数";
                case AvatarPerformanceCategory.MeshCount: return "メッシュ数";
                case AvatarPerformanceCategory.MaterialCount: return "マテリアル数";
                case AvatarPerformanceCategory.PhysBoneComponentCount: return "PhysBone 数";
                case AvatarPerformanceCategory.PhysBoneTransformCount: return "PhysBone ボーン数";
                case AvatarPerformanceCategory.PhysBoneColliderCount: return "PhysBone コライダー数";
                case AvatarPerformanceCategory.PhysBoneCollisionCheckCount: return "PhysBone 衝突判定数";
                case AvatarPerformanceCategory.ContactCount: return "Contact 数";
                case AvatarPerformanceCategory.ConstraintsCount: return "Constraint 数";
                case AvatarPerformanceCategory.BoneCount: return "ボーン数";
                case AvatarPerformanceCategory.AnimatorCount: return "Animator 数";
                case AvatarPerformanceCategory.ParticleSystemCount: return "パーティクル数";
                case AvatarPerformanceCategory.AudioSourceCount: return "Audio Source 数";
                case AvatarPerformanceCategory.LightCount: return "ライト数";
                case AvatarPerformanceCategory.ClothCount: return "Cloth 数";
            }
            return c.ToString();
        }

        // ───── 計測 ─────

        /// <summary>アップロード時に近い状態の複製を作る（EditorOnly を消す）。removePath があればその子を消す</summary>
        GameObject MakeClone(string removePath)
        {
            var clone = Instantiate(_avatar);
            clone.name = _avatar.name;
            clone.hideFlags = HideFlags.HideInHierarchy;
            foreach (var t in clone.GetComponentsInChildren<Transform>(true).Where(t => t != clone.transform && t.CompareTag("EditorOnly")).ToList())
                if (t != null) DestroyImmediate(t.gameObject);
            if (!string.IsNullOrEmpty(removePath))
            {
                var r = clone.transform.Find(removePath);
                if (r != null) DestroyImmediate(r.gameObject);
            }
            return clone;
        }

        AvatarPerformanceStats Calc(GameObject go)
        {
            var s = new AvatarPerformanceStats(Mobile);
            AvatarPerformance.CalculatePerformanceStats(go.name, go, s, Mobile);
            return s;
        }

        void Measure(bool withParts)
        {
            if (_avatar == null) return;
            try
            {
                AvatarPerformanceStats.Initialize();
            }
            catch
            {
                // SDK 側で初期化済みなら何もしない
            }

            _note = "";
            GameObject clone = null;
            try
            {
                EditorUtility.DisplayProgressBar("負荷チェック", "計測中…", 0.1f);
                clone = MakeClone(null);
#if KAIHEN_NDMF
                if (_afterBuild)
                {
                    try
                    {
                        nadena.dev.ndmf.AvatarProcessor.ProcessAvatar(clone);
                        _note = "MA・AAO などの処理後の値です（アップロード時とほぼ同じ）。";
                    }
                    catch (Exception ex)
                    {
                        _note = "MA・AAO の処理に失敗したので、処理前の値です: " + ex.Message;
                    }
                }
#endif
                if (_note.Length == 0) _note = "MA・AAO の処理前の値です（実際のアップロード時は少し減ることがあります）。";
                _stats = Calc(clone);
                _overall = _stats.GetPerformanceRatingForCategory(AvatarPerformanceCategory.Overall);
                CollectTextures(clone);
            }
            finally
            {
                if (clone != null) DestroyImmediate(clone);
#if KAIHEN_NDMF
                if (_afterBuild)
                {
                    try { nadena.dev.ndmf.AvatarProcessor.CleanTemporaryAssets(); } catch { }
                }
#endif
                EditorUtility.ClearProgressBar();
            }

            if (withParts) MeasureParts();
        }

        void MeasureParts()
        {
            _parts.Clear();
            var baseClone = MakeClone(null);
            AvatarPerformanceStats full;
            try
            {
                full = Calc(baseClone);
            }
            finally
            {
                DestroyImmediate(baseClone);
            }

            var children = _avatar.transform.Cast<Transform>()
                .Where(t => !t.CompareTag("EditorOnly"))
                .Where(t => t.GetComponentsInChildren<Renderer>(true).Length > 0 || t.GetComponentsInChildren<Component>(true).Any(c => c != null && c.GetType().Name.Contains("PhysBone")))
                .ToList();
            try
            {
                for (int i = 0; i < children.Count; i++)
                {
                    var ch = children[i];
                    EditorUtility.DisplayProgressBar("負荷チェック", "パーツ別に計測中: " + ch.name, (float)i / children.Count);
                    // 名前が重複していても正しく消せるよう、何番目の子かで探す
                    var clone = MakeClone(null);
                    try
                    {
                        int idx = ch.GetSiblingIndex();
                        var target = clone.transform.Cast<Transform>().FirstOrDefault(t => t.name == ch.name && t.GetSiblingIndex() == idx)
                                     ?? clone.transform.Find(ch.name);
                        if (target != null) DestroyImmediate(target.gameObject);
                        var s = Calc(clone);
                        _parts.Add(new PartResult
                        {
                            name = ch.name,
                            go = ch.gameObject,
                            active = ch.gameObject.activeSelf,
                            delta = Shown.Select(c => Value(full, c) - Value(s, c)).ToArray(),
                            overallWithout = s.GetPerformanceRatingForCategory(AvatarPerformanceCategory.Overall)
                        });
                    }
                    finally
                    {
                        DestroyImmediate(clone);
                    }
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            _parts = _parts.OrderByDescending(p => p.delta[0] / 70000f + p.delta[1] / 40f + p.delta[2] / 8f + p.delta[4] / 16f).ToList();
        }

        void CollectTextures(GameObject root)
        {
            var users = new Dictionary<Texture, int>();
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null) continue;
                    foreach (var name in m.GetTexturePropertyNames())
                    {
                        var t = m.GetTexture(name);
                        if (t == null) continue;
                        int c;
                        users.TryGetValue(t, out c);
                        users[t] = c + 1;
                    }
                }
            }
            _textures = users.Select(kv => new TexRow { tex = kv.Key, users = kv.Value, bytes = Profiler.GetRuntimeMemorySizeLong(kv.Key) })
                .OrderByDescending(t => t.bytes).ToList();
        }

        // ───── 画面 ─────
        void OnGUI()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    _avatar = (GameObject)EditorGUILayout.ObjectField("アバター", _avatar, typeof(GameObject), true);
                    if (GUILayout.Button("選択中", GUILayout.Width(52)) && Selection.activeGameObject != null)
                        _avatar = KitUtil.FindAvatarRoot(Selection.activeGameObject);
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    _platform = GUILayout.Toolbar(_platform, PlatformNames, GUILayout.Width(180));
                    GUILayout.FlexibleSpace();
                    GUILayout.Label("目標", GUILayout.Width(28));
                    _goal = (PerformanceRating)EditorGUILayout.EnumPopup(_goal, GUILayout.Width(90));
                }
#if KAIHEN_NDMF
                _afterBuild = EditorGUILayout.ToggleLeft("MA・AAO の処理後の値で計測（正確・少し時間がかかる）", _afterBuild);
#endif
                using (new EditorGUI.DisabledScope(_avatar == null))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button("計測する", GUILayout.Height(28))) Measure(false);
                        if (GUILayout.Button("パーツ別まで計測", GUILayout.Height(28), GUILayout.Width(130))) Measure(true);
                    }
                }
            }

            if (_stats == null)
            {
                EditorGUILayout.HelpBox("アバターを選んで「計測する」を押してください。\nVRChat SDK と同じ計算で、EditorOnly を除いた状態のランクを出します。", MessageType.Info);
                return;
            }

            // 総合ランク
            var rr = GUILayoutUtility.GetRect(0, 34, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(rr, RatingColor(_overall) * new Color(1, 1, 1, 0.35f));
            GUI.Label(rr, "  総合ランク: " + RatingName(_overall) + "（" + PlatformNames[_platform] + "）",
                new GUIStyle(EditorStyles.boldLabel) { fontSize = 15, alignment = TextAnchor.MiddleLeft });
            if (!string.IsNullOrEmpty(_note)) GUILayout.Label(_note, EditorStyles.wordWrappedMiniLabel);

            _tab = GUILayout.Toolbar(_tab, TabNames);
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            if (_tab == 0) DrawBreakdown();
            else if (_tab == 1) DrawParts();
            else DrawTextures();
            EditorGUILayout.EndScrollView();
        }

        void DrawBreakdown()
        {
            AvatarPerformanceStatsLevel goal;
            try
            {
                goal = AvatarPerformanceStats.GetStatLevelForRating(_goal, Mobile);
            }
            catch
            {
                goal = null;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("項目", EditorStyles.miniBoldLabel, GUILayout.Width(150));
                GUILayout.Label("現在", EditorStyles.miniBoldLabel, GUILayout.Width(70));
                GUILayout.Label("ランク", EditorStyles.miniBoldLabel, GUILayout.Width(70));
                GUILayout.Label(RatingName(_goal) + " まで", EditorStyles.miniBoldLabel);
            }
            int i = 0;
            foreach (var c in Shown)
            {
                float v = Value(_stats, c);
                var rating = _stats.GetPerformanceRatingForCategory(c);
                var r = EditorGUILayout.BeginHorizontal();
                if (i++ % 2 == 0) EditorGUI.DrawRect(r, new Color(0, 0, 0, 0.06f));
                GUILayout.Label(CategoryName(c), GUILayout.Width(150));
                GUILayout.Label(c == AvatarPerformanceCategory.TextureMegabytes ? v.ToString("0.0") : v.ToString("0"), GUILayout.Width(70));
                var col = GUI.color;
                GUI.color = RatingColor(rating);
                GUILayout.Label(RatingName(rating), EditorStyles.boldLabel, GUILayout.Width(70));
                GUI.color = col;
                if (goal != null && rating > _goal)
                {
                    float lim = Limit(goal, c);
                    float need = v - lim;
                    GUILayout.Label(need > 0 ? "あと " + (c == AvatarPerformanceCategory.TextureMegabytes ? need.ToString("0.0") : need.ToString("0")) + " 減らす（上限 " + lim.ToString("0.#") + "）" : "OK",
                        EditorStyles.miniLabel);
                }
                else
                {
                    GUILayout.Label("OK", EditorStyles.miniLabel);
                }
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.HelpBox(
                "よく効く対策:\n" +
                "・テクスチャメモリ → 「テクスチャ」タブで大きいものの最大サイズを下げる（AAO の Max Texture Size でも可）\n" +
                "・マテリアル / メッシュ数 → 使わない衣装を消す・EditorOnly にする、AAO の Merge Skinned Mesh / Merge Material\n" +
                "・PhysBone → AAO の自動マージ、揺れなくてよい物の PhysBone を消す\n" +
                "※非表示（OFF）にしているだけの衣装も数に入ります。使わない物は EditorOnly にしてください。",
                MessageType.None);
        }

        void DrawParts()
        {
            if (_parts.Count == 0)
            {
                EditorGUILayout.HelpBox("「パーツ別まで計測」を押すと、アバター直下のオブジェクトごとに「外したらどれだけ減るか」「ランクがどうなるか」を出します。", MessageType.Info);
                return;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("パーツ", EditorStyles.miniBoldLabel, GUILayout.Width(150));
                GUILayout.Label("ポリゴン", EditorStyles.miniBoldLabel, GUILayout.Width(60));
                GUILayout.Label("テクスチャMB", EditorStyles.miniBoldLabel, GUILayout.Width(70));
                GUILayout.Label("メッシュ", EditorStyles.miniBoldLabel, GUILayout.Width(44));
                GUILayout.Label("マテリアル", EditorStyles.miniBoldLabel, GUILayout.Width(54));
                GUILayout.Label("PB", EditorStyles.miniBoldLabel, GUILayout.Width(30));
                GUILayout.Label("外したら", EditorStyles.miniBoldLabel);
            }
            int i = 0;
            foreach (var p in _parts)
            {
                var r = EditorGUILayout.BeginHorizontal();
                if (i++ % 2 == 0) EditorGUI.DrawRect(r, new Color(0, 0, 0, 0.06f));
                if (GUILayout.Button(new GUIContent((p.active ? "" : "（非表示）") + p.name, "クリックで選択"), EditorStyles.label, GUILayout.Width(150)))
                {
                    if (p.go != null)
                    {
                        Selection.activeGameObject = p.go;
                        EditorGUIUtility.PingObject(p.go);
                    }
                }
                GUILayout.Label(p.delta[0].ToString("0"), GUILayout.Width(60));
                GUILayout.Label(p.delta[1].ToString("0.0"), GUILayout.Width(70));
                GUILayout.Label((p.delta[2] + p.delta[3]).ToString("0"), GUILayout.Width(44));
                GUILayout.Label(p.delta[4].ToString("0"), GUILayout.Width(54));
                GUILayout.Label(p.delta[5].ToString("0"), GUILayout.Width(30));
                var col = GUI.color;
                GUI.color = RatingColor(p.overallWithout);
                GUILayout.Label(RatingName(p.overallWithout), EditorStyles.boldLabel);
                GUI.color = col;
                EditorGUILayout.EndHorizontal();
            }
            GUILayout.Label("※パーツ別は MA・AAO の処理前の値で計算しています。非表示のパーツは EditorOnly にすると数から外れます。", EditorStyles.wordWrappedMiniLabel);
        }

        void DrawTextures()
        {
            long total = _textures.Sum(t => t.bytes);
            GUILayout.Label("使っているテクスチャ " + _textures.Count + " 枚　合計 約 " + (total / 1048576f).ToString("0.0") + " MB（エディタ上の目安）", EditorStyles.miniBoldLabel);
            int i = 0;
            foreach (var t in _textures.Take(80))
            {
                if (t.tex == null) continue;
                var r = EditorGUILayout.BeginHorizontal(GUILayout.Height(34));
                if (i++ % 2 == 0) EditorGUI.DrawRect(r, new Color(0, 0, 0, 0.06f));
                GUILayout.Label(AssetPreview.GetMiniThumbnail(t.tex), GUILayout.Width(32), GUILayout.Height(32));
                using (new EditorGUILayout.VerticalScope())
                {
                    if (GUILayout.Button(t.tex.name, EditorStyles.label)) EditorGUIUtility.PingObject(t.tex);
                    GUILayout.Label(t.tex.width + "×" + t.tex.height + "　" + (t.bytes / 1048576f).ToString("0.00") + " MB　使用 " + t.users + " か所", EditorStyles.miniLabel);
                }
                GUILayout.FlexibleSpace();
                string path = AssetDatabase.GetAssetPath(t.tex);
                var imp = AssetImporter.GetAtPath(path) as TextureImporter;
                string guid = AssetDatabase.AssetPathToGUID(path);
                if (imp != null && TexSizes.TryGetValue(guid, out int orig) && orig != imp.maxTextureSize)
                {
                    if (GUILayout.Button(new GUIContent("元に戻す", "半分にする前の最大サイズ（" + orig + "）に戻します"), GUILayout.Width(64), GUILayout.Height(28)))
                    {
                        imp.maxTextureSize = orig;
                        imp.SaveAndReimport();
                        TexSizes.Remove(guid);
                        SaveTexSizes();
                        Measure(false);
                        GUIUtility.ExitGUI();
                    }
                }
                if (imp != null && Mathf.Max(t.tex.width, t.tex.height) > 512)
                {
                    if (GUILayout.Button(new GUIContent("半分に", "このテクスチャの最大サイズ（Max Size）を半分にします。同じ画像を使う他のアバターにも反映されます。「元に戻す」で戻せます。"), GUILayout.Width(56), GUILayout.Height(28)))
                    {
                        int next = Mathf.Max(256, Mathf.Min(imp.maxTextureSize, Mathf.Max(t.tex.width, t.tex.height)) / 2);
                        if (EditorUtility.DisplayDialog("テクスチャの最大サイズ", t.tex.name + " の最大サイズを " + next + " にします。\n同じ画像を使う他のアバターにも反映されます（あとで「元に戻す」で戻せます）。", "変更", "やめる"))
                        {
                            if (!TexSizes.ContainsKey(guid))
                            {
                                TexSizes[guid] = imp.maxTextureSize;
                                SaveTexSizes();
                            }
                            imp.maxTextureSize = next;
                            imp.SaveAndReimport();
                            Measure(false);
                            GUIUtility.ExitGUI();
                        }
                    }
                }
                EditorGUILayout.EndHorizontal();
            }
        }
    }
}
#endif
