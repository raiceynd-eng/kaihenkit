// マテリアル：「🎨 色」タブ。上はショップの色違いへの着せ替え（MaterialVariants.cs）、下は色を変えるスライダー
// 選んだマテリアルの色合い・鮮やかさ・明るさを、スライダーでまとめて変える（シーンの見た目にすぐ反映）。
// lilToon は「色調補正（HSVG）」、Poiyomi は「Color Adjust」を使う。テクスチャ自体は変えない。
#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.MaterialTool
{
    public partial class MaterialWindow
    {
        float _hue, _sat = 100f, _val = 100f;
        Vector2 _colorScroll;
        string _colorKey;                 // which materials the sliders were read from
        List<Material> _colorMats;        // materials being changed (copies when protected)

        enum ColorKind { None, LilToon, Poiyomi }

        static ColorKind ColorKindOf(Material m)
        {
            if (m == null || m.shader == null || IsLocked(m)) return ColorKind.None;
            if (m.HasProperty("_MainTexHSVG")) return ColorKind.LilToon;
            if (m.HasProperty("_MainHueShift") && m.HasProperty("_Saturation") && m.HasProperty("_MainBrightness")) return ColorKind.Poiyomi;
            return ColorKind.None;
        }

        static string KeyOf(IEnumerable<Material> mats) => string.Join(",", mats.Select(m => m.GetInstanceID().ToString()).ToArray());

        /// <summary>Read hue (-180..180), saturation and brightness (0..200 %) from a material</summary>
        static void ReadColor(Material m, out float h, out float s, out float v)
        {
            h = 0; s = 100; v = 100;
            switch (ColorKindOf(m))
            {
                case ColorKind.LilToon:
                    var hsvg = m.GetVector("_MainTexHSVG");
                    h = hsvg.x * 360f; s = hsvg.y * 100f; v = hsvg.z * 100f;
                    break;
                case ColorKind.Poiyomi:
                    bool adjust = !m.HasProperty("_MainColorAdjustToggle") || m.GetFloat("_MainColorAdjustToggle") >= 0.5f;
                    if (!adjust) break;
                    bool hueOn = !m.HasProperty("_MainHueShiftToggle") || m.GetFloat("_MainHueShiftToggle") >= 0.5f;
                    if (hueOn)
                    {
                        h = m.GetFloat("_MainHueShift") * 360f;
                        if (h > 180f) h -= 360f;
                    }
                    s = (m.GetFloat("_Saturation") + 1f) * 100f;
                    v = (m.GetFloat("_MainBrightness") + 1f) * 100f;
                    break;
            }
            h = Mathf.Clamp(h, -180f, 180f);
            s = Mathf.Clamp(s, 0f, 200f);
            v = Mathf.Clamp(v, 0f, 200f);
        }

        static void WriteColor(Material m, float h, float s, float v)
        {
            switch (ColorKindOf(m))
            {
                case ColorKind.LilToon:
                    var old = m.GetVector("_MainTexHSVG");
                    m.SetVector("_MainTexHSVG", new Vector4(h / 360f, s / 100f, v / 100f, old.w));
                    break;
                case ColorKind.Poiyomi:
                    bool hueOn = Mathf.Abs(h) > 0.01f;
                    bool any = hueOn || Mathf.Abs(s - 100f) > 0.01f || Mathf.Abs(v - 100f) > 0.01f;
                    m.SetFloat("_MainHueShift", ((h / 360f) % 1f + 1f) % 1f);
                    if (m.HasProperty("_MainHueShiftToggle")) m.SetFloat("_MainHueShiftToggle", hueOn ? 1f : 0f);
                    m.SetFloat("_Saturation", s / 100f - 1f);
                    m.SetFloat("_MainBrightness", v / 100f - 1f);
                    if (m.HasProperty("_MainColorAdjustToggle")) m.SetFloat("_MainColorAdjustToggle", any ? 1f : 0f);
                    if (any) m.EnableKeyword("COLOR_GRADING_HDR");
                    else m.DisableKeyword("COLOR_GRADING_HDR");
                    break;
            }
            EditorUtility.SetDirty(m);
        }

        void DrawColorTab()
        {
            var sel = Selected();
            if (sel.Count == 0)
            {
                EditorGUILayout.HelpBox("左の一覧で、色を変えたいマテリアルにチェックを入れてください（いくつでも。衣装で絞り込んで「全選択」が便利です）。\n\n" +
                    "・👗 色違いに着せ替え：衣装に付いている色違いのマテリアル（Black / White など）に入れ替えます\n" +
                    "・🌈 色合い・明るさ：スライダーで色を変えます（lilToon・Poiyomi）", MessageType.Info);
                return;
            }
            _colorScroll = EditorGUILayout.BeginScrollView(_colorScroll);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                PanelHeader("👗 色違いに着せ替え", "サムネを押すと入れ替え（マテリアル自体は変えない・Undo 可）", SrcColor);
                DrawVariantsPart(sel);
            }
            GUILayout.Space(4);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                PanelHeader("🌈 色合い・明るさ", "動かすとすぐ反映（テクスチャの画像は変えない・Undo 可）", DstColor);
                DrawAdjustPart(sel);
            }
            EditorGUILayout.EndScrollView();
        }

        void DrawAdjustPart(List<MatRow> sel)
        {
            var ok = sel.Where(r => ColorKindOf(r.mat) != ColorKind.None).ToList();
            var locked = sel.Where(r => IsLocked(r.mat)).ToList();
            var other = sel.Where(r => !IsLocked(r.mat) && ColorKindOf(r.mat) == ColorKind.None).ToList();

            // 選んだ物が変わったら、今の値を読み直す
            string key = KeyOf(ok.Select(r => r.mat));
            if (key != _colorKey)
            {
                _colorKey = key;
                _colorMats = null;
                if (ok.Count > 0) ReadColor(ok[0].mat, out _hue, out _sat, out _val);
            }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                GUILayout.Label("変えるマテリアル：" + ok.Count + " 個", EditorStyles.boldLabel);
                if (locked.Count > 0)
                    GUILayout.Label("ロック中で変えられない：" + string.Join("、", locked.Select(r => r.mat.name).Take(4).ToArray()) + (locked.Count > 4 ? " …" : "") + "（Poiyomi のロックを解除してください）", EditorStyles.wordWrappedMiniLabel);
                if (other.Count > 0)
                    GUILayout.Label("このシェーダーは未対応：" + string.Join("、", other.Select(r => r.mat.name + "（" + ShaderKind(r.mat) + "）").Take(4).ToArray()) + (other.Count > 4 ? " …" : ""), EditorStyles.wordWrappedMiniLabel);
                if (ok.Count > 1) GUILayout.Label("スライダーは「" + ok[0].mat.name + "」の今の値から始まります。動かすと、選んだ全部が同じ値になります", EditorStyles.wordWrappedMiniLabel);
            }
            if (ok.Count == 0) return;

            GUILayout.Space(4);
            float h = _hue, s = _sat, v = _val;
            EditorGUI.BeginChangeCheck();
            h = SliderRow("色合い", "色相をずらします（赤 → 黄 → 緑 → 青…）", h, -180f, 180f, "°");
            s = SliderRow("鮮やかさ", "0% で白黒、100% で元のまま、200% でより鮮やかに", s, 0f, 200f, "%");
            v = SliderRow("明るさ", "100% で元のまま", v, 0f, 200f, "%");
            if (EditorGUI.EndChangeCheck()) ApplyColor(ok, h, s, v);

            GUILayout.Space(4);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("元に戻す", "色合い 0°・鮮やかさ 100%・明るさ 100% に戻します"), GUILayout.Height(24))) ApplyColor(ok, 0f, 100f, 100f);
                if (GUILayout.Button("モノクロ", GUILayout.Height(24))) ApplyColor(ok, _hue, 0f, _val);
                if (GUILayout.Button("くすませる", GUILayout.Height(24))) ApplyColor(ok, _hue, Mathf.Max(0f, _sat - 30f), _val);
                if (GUILayout.Button("鮮やかに", GUILayout.Height(24))) ApplyColor(ok, _hue, Mathf.Min(200f, _sat + 30f), _val);
                if (GUILayout.Button("少し明るく", GUILayout.Height(24))) ApplyColor(ok, _hue, _sat, Mathf.Min(200f, _val + 15f));
                if (GUILayout.Button("少し暗く", GUILayout.Height(24))) ApplyColor(ok, _hue, _sat, Mathf.Max(0f, _val - 15f));
            }
            GUILayout.Space(6);
            GUILayout.Label(_protect
                ? "🛡 はじめて動かしたときに、このアバター用のコピーを作ってから変えます（ショップの元のマテリアルは変わりません）"
                : "⚠ 元のマテリアルを直接変えます（上の「元のマテリアルを守る」がオフ）", EditorStyles.wordWrappedMiniLabel);
        }

        static float SliderRow(string label, string tip, float value, float min, float max, string unit)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(new GUIContent(label, tip), EditorStyles.boldLabel, GUILayout.Width(64));
                value = GUILayout.HorizontalSlider(value, min, max, GUILayout.ExpandWidth(true), GUILayout.Height(18));
                value = EditorGUILayout.FloatField(Mathf.Round(value), GUILayout.Width(44));
                GUILayout.Label(unit, GUILayout.Width(14));
            }
            return Mathf.Clamp(value, min, max);
        }

        void ApplyColor(List<MatRow> rows, float h, float s, float v)
        {
            _hue = h; _sat = s; _val = v;
            // The cached list is valid only while those materials are still the ones on the avatar
            if (_colorMats == null || _colorMats.Any(m => m == null || !_mats.Any(r => r.mat == m)))
            {
                Snapshot(rows, "色合い・明るさ");
                _colorMats = Editable(rows);
                _colorKey = KeyOf(_mats.Where(r => r.on && ColorKindOf(r.mat) != ColorKind.None).Select(r => r.mat));
            }
            Undo.RecordObjects(_colorMats.ToArray(), "色合い・明るさ");
            foreach (var m in _colorMats) WriteColor(m, h, s, v);
            SceneView.RepaintAll();
        }
    }
}
#endif
