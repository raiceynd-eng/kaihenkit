// マテリアル：色違い（「🎨 色」タブの上半分）
// 衣装に付いてくる色違いのマテリアル（Black / White など）を、同じフォルダの近くから探してサムネで並べる。
// 押すと、そのマテリアルに着せ替える（メッシュのマテリアルを入れ替えるだけで、マテリアル自体は変えない・Undo 可）。
// 着せ替えたら、ほかの部分も同じ色にそろえられる（例：上着を White にしたら、スカートや靴の White も探して入れる）。
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using KaihenKit.Core;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.MaterialTool
{
    public partial class MaterialWindow
    {
        Material _varFor;                                   // material the candidates were found for
        bool _varWide;                                      // search one folder further up
        string _varFolder;
        List<Material> _varList = new List<Material>();
        string _varSearch = "";
        float _varThumb = 72f;
        Vector2 _varScroll;
        // After a swap: the same color for the other parts
        string _alignOld, _alignNew;
        List<KeyValuePair<Material, Material>> _alignPlan = new List<KeyValuePair<Material, Material>>();

        const int VariantMax = 80;

        /// <summary>The folder to look in for color variants of m</summary>
        string VariantFolder(Material origin, bool wide)
        {
            string p = AssetDatabase.GetAssetPath(origin);
            if (string.IsNullOrEmpty(p)) return null;
            string dir = Parent(p);
            int ups = wide ? 2 : 1;
            for (int i = 0; i < ups; i++)
            {
                string up = Parent(dir);
                // Don't go up to Assets / Packages themselves, or the whole project would be searched
                if (string.IsNullOrEmpty(up) || up == "Assets" || up == "Packages" || up.IndexOf('/') < 0) break;
                dir = up;
            }
            return dir;
        }

        static string Parent(string path)
        {
            int i = path.LastIndexOf('/');
            return i > 0 ? path.Substring(0, i) : "";
        }

        static List<Material> MaterialsIn(string folder)
        {
            if (string.IsNullOrEmpty(folder) || !AssetDatabase.IsValidFolder(folder)) return new List<Material>();
            return AssetDatabase.FindAssets("t:Material", new[] { folder })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => p.EndsWith(".mat", StringComparison.OrdinalIgnoreCase) && !p.StartsWith(KitUtil.GeneratedDir + "/", StringComparison.Ordinal))
                .Distinct()
                .Select(AssetDatabase.LoadAssetAtPath<Material>)
                .Where(m => m != null).ToList();
        }

        static int CommonPrefix(string a, string b)
        {
            int n = Math.Min(a.Length, b.Length), i = 0;
            while (i < n && char.ToLowerInvariant(a[i]) == char.ToLowerInvariant(b[i])) i++;
            return i;
        }

        static int CommonSuffix(string a, string b, int max)
        {
            int i = 0;
            while (i < max && char.ToLowerInvariant(a[a.Length - 1 - i]) == char.ToLowerInvariant(b[b.Length - 1 - i])) i++;
            return i;
        }

        static bool IsSep(char c) => c == '_' || c == '-' || c == ' ' || c == '.' || c == '(' || c == ')' || c == '[' || c == ']' || c == '（' || c == '）' || c == '＿';

        /// <summary>Is there a word break just before index i (in both names)</summary>
        static bool WordStart(string a, int ia, string b, int ib)
        {
            if (ia <= 0 || ib <= 0) return true;
            if (IsSep(a[ia - 1]) && IsSep(b[ib - 1])) return true;
            if (ia < a.Length && IsSep(a[ia]) && ib < b.Length && IsSep(b[ib])) return true;
            bool upA = ia < a.Length && char.IsUpper(a[ia]) && char.IsLower(a[ia - 1]);
            bool upB = ib < b.Length && char.IsUpper(b[ib]) && char.IsLower(b[ib - 1]);
            if (upA && upB) return true;
            bool digA = ia < a.Length && char.IsDigit(a[ia]) != char.IsDigit(a[ia - 1]);
            bool digB = ib < b.Length && char.IsDigit(b[ib]) != char.IsDigit(b[ib - 1]);
            return digA && digB;
        }

        /// <summary>The differing word between two names (e.g. "Top_Black" / "Top_White" → "Black" / "White")</summary>
        static void DiffWords(string a, string b, out string wa, out string wb)
        {
            int p = CommonPrefix(a, b);
            int s = CommonSuffix(a, b, Math.Min(a.Length, b.Length) - p);
            // Widen to whole words so the label reads "White", not "hite"
            int p2 = p;
            while (p2 > 0 && !WordStart(a, p2, b, p2)) p2--;
            int s2 = s;
            while (s2 > 0 && !WordStart(a, a.Length - s2, b, b.Length - s2)) s2--;
            wa = a.Substring(p2, a.Length - p2 - s2);
            wb = b.Substring(p2, b.Length - p2 - s2);
            if (wa.Length == 0 || wb.Length == 0)
            {
                wa = a.Substring(p, a.Length - p - s);
                wb = b.Substring(p, b.Length - p - s);
            }
            wa = wa.Trim('_', '-', ' ', '.');
            wb = wb.Trim('_', '-', ' ', '.');
        }

        static float VariantScore(Material cur, Material cand, string curDir)
        {
            string a = cur.name, b = cand.name;
            int p = CommonPrefix(a, b);
            int s = CommonSuffix(a, b, Math.Min(a.Length, b.Length) - p);
            float score = p + s * 0.5f;
            if (Parent(AssetDatabase.GetAssetPath(cand)) == curDir) score += 3f;
            if (cand.shader == cur.shader) score += 1f;
            return score;
        }

        void FindVariants(Material cur)
        {
            _varFor = cur;
            _varList.Clear();
            var origin = OriginOf(cur);
            _varFolder = VariantFolder(origin, _varWide);
            if (_varFolder == null) return;
            string curDir = Parent(AssetDatabase.GetAssetPath(origin));
            _varList = MaterialsIn(_varFolder)
                .Where(m => m != cur && m != origin)
                .Select(m => new { m, score = VariantScore(origin, m, curDir) })
                .OrderByDescending(x => x.score).ThenBy(x => x.m.name)
                .Select(x => x.m).ToList();
        }

        void DrawVariantsPart(List<MatRow> sel)
        {
            var cur = sel[0];
            if (_varFor != cur.mat)
            {
                _alignPlan.Clear(); // picked another material by hand
                FindVariants(cur.mat);
            }

            // 今のマテリアル
            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                MatThumb(cur.mat, 44);
                using (new EditorGUILayout.VerticalScope())
                {
                    GUILayout.Label("今： " + cur.mat.name, EditorStyles.boldLabel);
                    var origin = OriginOf(cur.mat);
                    GUILayout.Label((origin != cur.mat ? "改変用コピー（元: " + origin.name + "）　" : "") + "使っているメッシュ: " + string.Join(", ", cur.users.Select(u => u.name).Take(3).ToArray()) + (cur.users.Count > 3 ? " …" : ""), EditorStyles.miniLabel);
                    if (sel.Count > 1) GUILayout.Label("着せ替えは、いちばん上の 1 つだけです（ほかは着せ替えたあとの「そろえる」で）", EditorStyles.miniLabel);
                }
            }

            // 着せ替えたあと：ほかの部分も同じ色にそろえる
            if (_alignPlan.Count > 0)
            {
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    GUILayout.Label("ほかの部分にも「" + _alignNew + "」があります", EditorStyles.boldLabel);
                    GUILayout.Label(string.Join("\n", _alignPlan.Take(6).Select(kv => "・" + kv.Key.name + " → " + kv.Value.name).ToArray()) + (_alignPlan.Count > 6 ? "\n…" : ""), EditorStyles.wordWrappedMiniLabel);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button("ほかの " + _alignPlan.Count + " 個も「" + _alignNew + "」にそろえる", GUILayout.Height(26)))
                        {
                            int n = 0;
                            Snapshot(_alignPlan.Select(kv => _mats.FirstOrDefault(r => r.mat == kv.Key)).Where(r => r != null).ToList(), "色違いに着せ替え", true);
                            foreach (var kv in _alignPlan)
                            {
                                var row = _mats.FirstOrDefault(r => r.mat == kv.Key);
                                if (row != null && SwapOn(row, kv.Value)) n++;
                            }
                            _alignPlan.Clear();
                            ScanKeeping(new[] { _varFor });
                            ShowNotification(new GUIContent(n + " 個を「" + _alignNew + "」にしました"));
                            GUIUtility.ExitGUI();
                        }
                        if (GUILayout.Button("そろえない", GUILayout.Width(80), GUILayout.Height(26))) _alignPlan.Clear();
                    }
                }
            }

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                _varSearch = KitUtil.SearchBox(_varSearch);
                bool w = GUILayout.Toggle(_varWide, new GUIContent("広く探す", "1 つ上のフォルダまで広げて探します（見つからないとき用）"), EditorStyles.toolbarButton, GUILayout.Width(60));
                if (w != _varWide)
                {
                    _varWide = w;
                    FindVariants(cur.mat);
                    GUIUtility.ExitGUI();
                }
                _varThumb = GUILayout.HorizontalSlider(_varThumb, 48, 128, GUILayout.Width(50));
            }
            var list = string.IsNullOrEmpty(_varSearch) ? _varList : _varList.Where(m => KitUtil.Search(_varSearch, m.name)).ToList();
            GUILayout.Label("探した場所: " + (_varFolder ?? "（不明）") + "　見つかった " + list.Count + " 個" + (list.Count > VariantMax ? "（似ている順に " + VariantMax + " 個まで表示）" : "") + "　似ている順", EditorStyles.wordWrappedMiniLabel);
            if (list.Count == 0)
            {
                EditorGUILayout.HelpBox("色違いが見つかりませんでした。「広く探す」を押すか、別の色のマテリアルを Project から下の欄に入れてください。", MessageType.None);
            }

            float width = position.width - Mathf.Max(230, position.width * 0.4f) - 50;
            int cols = Mathf.Max(1, Mathf.FloorToInt(width / (_varThumb + 6)));
            var shown = list.Take(VariantMax).ToList();
            // The grid gets about a third of the window, so the color sliders below stay in view
            float need = Mathf.CeilToInt(shown.Count / (float)cols) * (_varThumb + 36);
            float h = Mathf.Min(need, Mathf.Max(_varThumb + 40, position.height * 0.34f));
            if (shown.Count > 0) _varScroll = EditorGUILayout.BeginScrollView(_varScroll, GUILayout.Height(h));
            for (int i = 0; i < shown.Count; i += cols)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    for (int j = i; j < Mathf.Min(shown.Count, i + cols); j++)
                    {
                        var m = shown[j];
                        using (new EditorGUILayout.VerticalScope(GUILayout.Width(_varThumb)))
                        {
                            var tex = AssetPreview.GetAssetPreview(m) ?? AssetPreview.GetMiniThumbnail(m);
                            if (GUILayout.Button(new GUIContent(tex, m.name + "\n" + AssetDatabase.GetAssetPath(m) + "\n押すとこれに着せ替え"), GUILayout.Width(_varThumb), GUILayout.Height(_varThumb)))
                                PickVariant(cur, m);
                            GUILayout.Label(m.name, EditorStyles.miniLabel, GUILayout.Width(_varThumb));
                            GUILayout.Label(ShaderKind(m), EditorStyles.centeredGreyMiniLabel, GUILayout.Width(_varThumb));
                        }
                    }
                }
            }
            if (shown.Count > 0) EditorGUILayout.EndScrollView();
            var other = (Material)EditorGUILayout.ObjectField(new GUIContent("ほかのマテリアルを使う", "Project からドラッグしたマテリアルに着せ替えます"), null, typeof(Material), false);
            if (other != null) PickVariant(cur, other);
            if (AssetPreview.IsLoadingAssetPreviews()) Repaint();
        }

        /// <summary>Put another material on this row's renderers (Undo). The material itself is not changed</summary>
        bool SwapOn(MatRow row, Material to)
        {
            if (row == null || to == null || row.mat == to) return false;
            foreach (var r in row.users)
            {
                if (r == null) continue;
                Undo.RecordObject(r, "色違いに着せ替え");
                var arr = r.sharedMaterials;
                for (int i = 0; i < arr.Length; i++)
                    if (arr[i] == row.mat) arr[i] = to;
                r.sharedMaterials = arr;
                EditorUtility.SetDirty(r);
            }
            return true;
        }

        void PickVariant(MatRow cur, Material to)
        {
            var from = OriginOf(cur.mat);
            Snapshot(new[] { cur }, "色違いに着せ替え");
            if (!SwapOn(cur, to)) return;
            BuildAlignPlan(cur, from, to);
            Scan();
            foreach (var x in _mats) x.on = x.mat == to;
            FindVariants(to); // candidates for the new material (keeps the align plan)
            ShowNotification(new GUIContent("「" + to.name + "」に着せ替えました"));
            GUIUtility.ExitGUI();
        }

        /// <summary>Other materials on the avatar that have the same color word, and whose new color exists next to them</summary>
        void BuildAlignPlan(MatRow cur, Material from, Material to)
        {
            _alignPlan.Clear();
            DiffWords(from.name, to.name, out _alignOld, out _alignNew);
            if (string.IsNullOrEmpty(_alignOld) || string.IsNullOrEmpty(_alignNew)) return;
            var byFolder = new Dictionary<string, List<Material>>();
            foreach (var row in _mats)
            {
                if (row == cur) continue;
                var origin = OriginOf(row.mat);
                string name = origin.name;
                int idx = name.IndexOf(_alignOld, StringComparison.OrdinalIgnoreCase);
                if (idx < 0) continue;
                string want = name.Substring(0, idx) + _alignNew + name.Substring(idx + _alignOld.Length);
                string folder = VariantFolder(origin, _varWide);
                if (folder == null) continue;
                if (!byFolder.TryGetValue(folder, out var mats)) byFolder[folder] = mats = MaterialsIn(folder);
                var hit = mats.FirstOrDefault(m => string.Equals(m.name, want, StringComparison.OrdinalIgnoreCase));
                if (hit != null && hit != row.mat) _alignPlan.Add(new KeyValuePair<Material, Material>(row.mat, hit));
            }
        }
    }
}
#endif
