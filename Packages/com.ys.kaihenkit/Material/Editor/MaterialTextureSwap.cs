// マテリアル：テクスチャ差し替え
// 元のマテリアルに入っているテクスチャを一覧して、選んだマテリアルの対応する場所に入れる。
// 色や数値の設定はコピーしない（テクスチャだけ移す）。シェーダーが違っても、役割が同じ場所（メイン・ノーマル・MatCap…）に入れる。
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using KaihenKit.Core;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace KaihenKit.MaterialTool
{
    public partial class MaterialWindow
    {
        // ───── 役割の対応表（シェーダーが違っても同じ役割の場所に入れる） ─────
        static readonly string[][] Roles =
        {
            new[] { "メイン", "_MainTex", "_BaseMap", "_BaseColorMap", "_MainTexture" },
            new[] { "メイン2", "_Main2ndTex" },
            new[] { "メイン3", "_Main3rdTex" },
            new[] { "ノーマル", "_BumpMap", "_NormalMap", "_BumpTex" },
            new[] { "ノーマル2", "_Bump2ndMap", "_DetailNormalMap" },
            new[] { "MatCap", "_MatCapTex", "_Matcap", "_MatCap", "_MatCap_Sampler" },
            new[] { "MatCap2", "_MatCap2ndTex", "_Matcap2" },
            new[] { "MatCapマスク", "_MatCapBlendMask", "_MatcapMask" },
            new[] { "MatCap2マスク", "_MatCap2ndBlendMask", "_Matcap2Mask" },
            new[] { "発光", "_EmissionMap" },
            new[] { "発光マスク", "_EmissionBlendMask", "_EmissionMask" },
            new[] { "発光2", "_Emission2ndMap" },
            new[] { "透明マスク", "_AlphaMask", "_AlphaMap" },
            new[] { "影マスク", "_ShadowStrengthMask", "_ShadowMask" },
            new[] { "影色", "_ShadowColorTex", "_1st_ShadeMap" },
            new[] { "リムマスク", "_RimColorTex", "_RimMask", "_Set_RimLightMask" },
            new[] { "輪郭線", "_OutlineTex" },
            new[] { "輪郭線の太さ", "_OutlineWidthMask", "_OutlineMask", "_Outline_Sampler" },
            new[] { "AO", "_OcclusionMap", "_AOMap" },
            new[] { "金属・光沢", "_MetallicGlossMap", "_SmoothnessTex" },
        };

        // テクスチャを入れたら ON にする設定（あるものだけ）
        static readonly Dictionary<string, string[]> UseFlags = new Dictionary<string, string[]>
        {
            { "メイン2", new[] { "_UseMain2ndTex" } },
            { "メイン3", new[] { "_UseMain3rdTex" } },
            { "ノーマル", new[] { "_UseBumpMap" } },
            { "ノーマル2", new[] { "_UseBump2ndMap" } },
            { "MatCap", new[] { "_UseMatCap", "_MatcapEnable" } },
            { "MatCap2", new[] { "_UseMatCap2nd", "_Matcap2Enable" } },
            { "発光", new[] { "_UseEmission", "_EnableEmission" } },
            { "発光2", new[] { "_UseEmission2nd" } },
            { "リムマスク", new[] { "_UseRim" } },
        };

        class SwapRow
        {
            public string prop;        // 元の場所
            public string label;       // 表示名
            public string role;        // 役割（対応表の名前）
            public Texture tex;        // 入れるテクスチャ（変更可）
            public bool on = true;
            public string forced;      // 入れ先を手で選んだとき（null = 自動）
        }

        Material _swapSrc;
        List<SwapRow> _swapRows = new List<SwapRow>();
        bool _swapST = true, _swapFlags = true, _swapDup, _swapShowEmpty;
        Vector2 _swapScroll;

        static string RoleOf(string prop)
        {
            foreach (var r in Roles)
                for (int i = 1; i < r.Length; i++)
                    if (r[i] == prop) return r[0];
            return null;
        }

        static string DisplayName(Shader sh, string prop)
        {
            int i = sh.FindPropertyIndex(prop);
            if (i < 0) return prop;
            var d = sh.GetPropertyDescription(i);
            return string.IsNullOrEmpty(d) ? prop : d;
        }

        static bool IsLocked(Material m)
        {
            return m.shader != null && m.shader.name.StartsWith("Hidden/Locked", StringComparison.Ordinal);
        }

        void LoadSwapSource(Material m)
        {
            _swapSrc = m;
            _swapRows.Clear();
            if (m == null || m.shader == null) return;
            var sh = m.shader;
            for (int i = 0; i < sh.GetPropertyCount(); i++)
            {
                if (sh.GetPropertyType(i) != ShaderPropertyType.Texture) continue;
                if ((sh.GetPropertyFlags(i) & ShaderPropertyFlags.HideInInspector) != 0) continue;
                string p = sh.GetPropertyName(i);
                var t = m.GetTexture(p);
                _swapRows.Add(new SwapRow
                {
                    prop = p, label = DisplayName(sh, p), role = RoleOf(p), tex = t, on = t != null,
                });
            }
        }

        /// <summary>target のどこに入れるか（null = 入れる場所が無い）</summary>
        static string ResolveSlot(Material target, SwapRow row)
        {
            if (target == null || target.shader == null) return null;
            if (!string.IsNullOrEmpty(row.forced)) return target.HasProperty(row.forced) ? row.forced : null;
            if (target.HasProperty(row.prop) && IsTexProp(target.shader, row.prop)) return row.prop;
            if (row.role == null) return null;
            var r = Roles.First(x => x[0] == row.role);
            for (int i = 1; i < r.Length; i++)
                if (target.HasProperty(r[i]) && IsTexProp(target.shader, r[i])) return r[i];
            return null;
        }

        static bool IsTexProp(Shader sh, string prop)
        {
            int i = sh.FindPropertyIndex(prop);
            return i >= 0 && sh.GetPropertyType(i) == ShaderPropertyType.Texture;
        }

        void DrawTextureSwap()
        {
            var targets = _mats.Where(m => m.on).ToList();

            // 元のマテリアル
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                var src = (Material)EditorGUILayout.ObjectField("元のマテリアル", _swapSrc, typeof(Material), false);
                if (EditorGUI.EndChangeCheck()) LoadSwapSource(src);
                if (GUILayout.Button(new GUIContent("選択中", "Project や左の一覧でクリックしたマテリアルを元にします"), GUILayout.Width(52)))
                {
                    var m = Selection.activeObject as Material;
                    if (m != null) LoadSwapSource(m);
                    else ShowNotification(new GUIContent("マテリアルを選択してください"));
                }
            }
            if (_swapSrc != null && _swapRows.Count == 0) LoadSwapSource(_swapSrc);

            if (_swapSrc == null)
            {
                EditorGUILayout.HelpBox(
                    "テクスチャだけを別のマテリアルに移します（色や数値の設定は変えません）。\n\n" +
                    "1. 「元のマテリアル」に、テクスチャを持ってきたいマテリアルを入れる（Project からドラッグ、または選んで「選択中」）\n" +
                    "2. 左の一覧で、入れ先のマテリアルにチェック（いくつでも）\n" +
                    "3. 移すテクスチャを選んで「差し替える」\n\n" +
                    "lilToon → Poiyomi のようにシェーダーが違っても、メイン・ノーマル・MatCap などは同じ役割の場所に入ります。", MessageType.Info);
                return;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(ShaderKind(_swapSrc) + " のテクスチャ " + _swapRows.Count(r => r.tex != null) + " 枚", EditorStyles.miniBoldLabel);
                GUILayout.FlexibleSpace();
                _swapShowEmpty = GUILayout.Toggle(_swapShowEmpty, "空の場所も出す", EditorStyles.miniButton);
            }

            // 入れ先の候補（選んだマテリアルの全テクスチャの場所）
            var slotNames = new List<string> { "自動" };
            var slotProps = new List<string> { null };
            foreach (var t in targets.Select(t => t.mat).Where(t => t.shader != null).GroupBy(t => t.shader).Select(g => g.First()))
            {
                var sh = t.shader;
                for (int i = 0; i < sh.GetPropertyCount(); i++)
                {
                    if (sh.GetPropertyType(i) != ShaderPropertyType.Texture) continue;
                    if ((sh.GetPropertyFlags(i) & ShaderPropertyFlags.HideInInspector) != 0) continue;
                    var p = sh.GetPropertyName(i);
                    if (slotProps.Contains(p)) continue;
                    slotProps.Add(p);
                    slotNames.Add((DisplayName(sh, p) + "  (" + p + ")").Replace("/", "／"));
                }
            }
            var single = targets.Count == 1 ? targets[0].mat : null;

            _swapScroll = EditorGUILayout.BeginScrollView(_swapScroll);
            int shown = 0;
            foreach (var row in _swapRows)
            {
                if (row.tex == null && !_swapShowEmpty) continue;
                shown++;
                using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    row.on = EditorGUILayout.Toggle(row.on, GUILayout.Width(16));
                    row.tex = (Texture)EditorGUILayout.ObjectField(row.tex, typeof(Texture), false, GUILayout.Width(48), GUILayout.Height(48));
                    using (new EditorGUILayout.VerticalScope())
                    {
                        GUILayout.Label(row.label + (row.role != null && row.role != row.label ? "　［" + row.role + "］" : ""), EditorStyles.boldLabel);
                        GUILayout.Label(row.prop + "　" + (row.tex != null ? row.tex.name : "（なし）"), EditorStyles.miniLabel);
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            GUILayout.Label("→", GUILayout.Width(16));
                            int cur = Mathf.Max(0, slotProps.IndexOf(row.forced));
                            int sel = EditorGUILayout.Popup(cur, slotNames.ToArray());
                            if (sel != cur) row.forced = slotProps[sel];
                            // 入れ先が1つなら、今入っているテクスチャを見せる
                            if (single != null)
                            {
                                var slot = ResolveSlot(single, row);
                                var now = slot != null ? single.GetTexture(slot) : null;
                                GUILayout.Label(slot == null ? "入れる場所なし" : (now != null ? "今: " + now.name : "今: （空）"),
                                    EditorStyles.miniLabel, GUILayout.MaxWidth(160));
                            }
                        }
                    }
                }
            }
            if (shown == 0) GUILayout.Label("テクスチャが入っていません", EditorStyles.centeredGreyMiniLabel);
            EditorGUILayout.EndScrollView();

            // 先ごとに、入らないテクスチャの数を出す
            if (targets.Count > 0)
            {
                var notes = new List<string>();
                foreach (var t in targets)
                {
                    int miss = _swapRows.Count(r => r.on && r.tex != null && ResolveSlot(t.mat, r) == null);
                    if (IsLocked(t.mat)) notes.Add(t.mat.name + "：ロック中なので変更できません（Poiyomi のロックを解除してください）");
                    else if (miss > 0) notes.Add(t.mat.name + "：入れる場所が無いテクスチャ " + miss + " 枚は飛ばします");
                }
                if (notes.Count > 0) EditorGUILayout.HelpBox(string.Join("\n", notes.Take(6)) + (notes.Count > 6 ? "\n…" : ""), MessageType.None);
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                _swapST = GUILayout.Toggle(_swapST, new GUIContent("タイリングも", "テクスチャの繰り返し・ずらしの値も一緒に移します"), EditorStyles.miniButton);
                _swapFlags = GUILayout.Toggle(_swapFlags, new GUIContent("機能を ON", "MatCap・ノーマル・発光などを入れたとき、その機能のチェックも ON にします"), EditorStyles.miniButton);
                _swapDup = GUILayout.Toggle(_swapDup, new GUIContent("コピーしてから", "入れ先を改変用にコピーしてから差し替えます（ショップのマテリアルを直接変えない）"), EditorStyles.miniButton);
            }
            int count = _swapRows.Count(r => r.on && r.tex != null);
            using (new EditorGUI.DisabledScope(targets.Count == 0 || count == 0))
            {
                string label = targets.Count == 0 ? "左で入れ先のマテリアルにチェックしてください"
                    : $"テクスチャ {count} 枚を、選んだ {targets.Count} 個のマテリアルに差し替える";
                if (GUILayout.Button(label, GUILayout.Height(30))) ApplySwap(targets);
            }
        }

        void ApplySwap(List<MatRow> targets)
        {
            var mats = new List<Material>();
            if (_swapDup)
            {
                string folder = KitUtil.GeneratedDir + "/Materials/" + KitUtil.SafeFileName(_avatar.name);
                KitUtil.EnsureFolder(folder);
                foreach (var row in targets)
                {
                    string src = AssetDatabase.GetAssetPath(row.mat);
                    if (!string.IsNullOrEmpty(src) && src.StartsWith(folder + "/", StringComparison.Ordinal))
                    {
                        mats.Add(row.mat);
                        continue;
                    }
                    var copy = new Material(row.mat);
                    AssetDatabase.CreateAsset(copy, AssetDatabase.GenerateUniqueAssetPath(folder + "/" + KitUtil.SafeFileName(row.mat.name) + ".mat"));
                    foreach (var r in row.users)
                    {
                        Undo.RecordObject(r, "改変用コピー");
                        var arr = r.sharedMaterials;
                        for (int i = 0; i < arr.Length; i++)
                            if (arr[i] == row.mat) arr[i] = copy;
                        r.sharedMaterials = arr;
                        EditorUtility.SetDirty(r);
                    }
                    mats.Add(copy);
                }
            }
            else mats.AddRange(targets.Select(t => t.mat));

            Undo.RecordObjects(mats.ToArray(), "テクスチャ差し替え");
            int put = 0, skipped = 0, locked = 0;
            foreach (var m in mats)
            {
                if (IsLocked(m))
                {
                    locked++;
                    continue;
                }
                foreach (var row in _swapRows.Where(r => r.on && r.tex != null))
                {
                    var slot = ResolveSlot(m, row);
                    if (slot == null)
                    {
                        skipped++;
                        continue;
                    }
                    m.SetTexture(slot, row.tex);
                    if (_swapST && _swapSrc.HasProperty(row.prop))
                    {
                        m.SetTextureScale(slot, _swapSrc.GetTextureScale(row.prop));
                        m.SetTextureOffset(slot, _swapSrc.GetTextureOffset(row.prop));
                    }
                    var role = row.role ?? RoleOf(slot);
                    if (_swapFlags && role != null && UseFlags.TryGetValue(role, out var flags))
                        foreach (var f in flags)
                            if (m.HasProperty(f)) m.SetFloat(f, 1f);
                    put++;
                }
                EditorUtility.SetDirty(m);
            }
            AssetDatabase.SaveAssets();
            if (_swapDup) Scan();
            var msg = $"{mats.Count - locked} 個のマテリアルに、のべ {put} 枚入れました";
            if (skipped > 0) msg += $"（入れる場所が無い {skipped} 枚は飛ばしました）";
            if (locked > 0) msg += $"　ロック中の {locked} 個は変更していません";
            ShowNotification(new GUIContent(msg));
            Debug.Log("[改変キット] テクスチャ差し替え: " + msg);
        }
    }
}
#endif
