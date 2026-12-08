// 設定コピー：コピー元マテリアルの設定を、シェーダーの項目のまとまり（影・MatCap など）ごとにチェックしてコピーする
// 項目名はシェーダー本家の表示名（lilToon は lilToon の言語設定、Poiyomi は Poiyomi の表示名）
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using KaihenKit.Core;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace KaihenKit.MaterialTool
{
    public partial class MaterialWindow
    {
        class CopyProp
        {
            public string name, label, sub;
            public ShaderPropertyType type;
            public bool noScaleOffset;
        }

        class CopyGroup
        {
            public string key, label, family, toggle;
            public int order;
            public List<CopyProp> props = new List<CopyProp>();
            public bool HasTexture => props.Any(p => p.type == ShaderPropertyType.Texture);
        }

        // What to do when the target already has its own texture where the source's would go
        const int ConflictShift = 0, ConflictOverwrite = 1, ConflictKeep = 2;

        class Conflict
        {
            public int row;          // index in the target list
            public CopyGroup group, alt;
            public string prop;      // first conflicting texture (for the preview)
        }

        static readonly Dictionary<Shader, List<CopyGroup>> _groupCache = new Dictionary<Shader, List<CopyGroup>>();
        readonly HashSet<string> _props = new HashSet<string>();
        readonly HashSet<string> _openGroups = new HashSet<string>();
        readonly Dictionary<string, int> _conflictChoice = new Dictionary<string, int>(); // material id + group → choice
        string _propFilter = "";
        bool _diffOnly, _onOnly, _convert;
        Dictionary<string, int> _diff = new Dictionary<string, int>();
        string _diffKey;
        double _diffAt;

        // ───── 項目のまとまりを作る ─────

        static List<CopyGroup> GroupsOf(Shader sh)
        {
            if (sh == null) return new List<CopyGroup>();
            if (_groupCache.TryGetValue(sh, out var cached)) return cached;
            bool poi = false;
            for (int i = 0; i < sh.GetPropertyCount(); i++)
                if (sh.GetPropertyName(i).StartsWith("m_start_", StringComparison.Ordinal)) { poi = true; break; }
            var groups = poi ? BuildPoiyomi(sh) : BuildByToggle(sh);
            groups.RemoveAll(g => g.props.Count == 0 && g.toggle == null);
            _groupCache[sh] = groups;
            return groups;
        }

        static readonly string[] SkipPrefixes =
        {
            "shader_", "footer_", "_ShaderOptimizer", "_ForgotToLock", "_LockTooltip", "_DummyProperty", "_lilToonVersion",
            "Instancing", "_ShaderUIWarning", "_Is", "_IgnoreEncryption", "_BaseColor", "_BaseMap"
        };

        static bool Skip(string name)
        {
            foreach (var p in SkipPrefixes)
                if (name.StartsWith(p, StringComparison.Ordinal)) return true;
            return false;
        }

        static bool Hidden(Shader sh, int i) => (sh.GetPropertyFlags(i) & ShaderPropertyFlags.HideInInspector) != 0;

        /// <summary>Poiyomi: sections are m_start_X … m_end_X, sub-headings s_start_X, the section's on/off is reference_property</summary>
        static List<CopyGroup> BuildPoiyomi(Shader sh)
        {
            var groups = new List<CopyGroup>();
            var stack = new Stack<CopyGroup>();
            CopyGroup category = null;
            string sub = null;
            int n = sh.GetPropertyCount();
            var toggles = new HashSet<string>();
            var parents = new Dictionary<CopyGroup, CopyGroup>();
            for (int i = 0; i < n; i++)
            {
                string name = sh.GetPropertyName(i);
                if (!name.StartsWith("m_start_", StringComparison.Ordinal)) continue;
                string r = PoiRef(sh.GetPropertyDescription(i));
                if (r != null) toggles.Add(r);
            }
            for (int i = 0; i < n; i++)
            {
                string name = sh.GetPropertyName(i);
                string desc = sh.GetPropertyDescription(i);
                if (name.StartsWith("m_start_", StringComparison.Ordinal))
                {
                    string label = PoiClean(desc, name.Substring(8));
                    var g = new CopyGroup { key = name, label = label, family = FamilyKey(label), toggle = PoiRef(desc), order = i };
                    if (stack.Count > 0) parents[g] = stack.Peek();
                    groups.Add(g);
                    stack.Push(g);
                    sub = null;
                    continue;
                }
                if (name.StartsWith("m_end_", StringComparison.Ordinal)) { if (stack.Count > 0) stack.Pop(); sub = null; continue; }
                if (Regex.IsMatch(name, "^s+_start_")) { sub = PoiClean(desc, ""); continue; }
                if (Regex.IsMatch(name, "^s+_end_")) { sub = null; continue; }
                if (name.StartsWith("m_", StringComparison.Ordinal))
                {
                    // Category heading ("Color & Normals", "Shading", …)
                    category = new CopyGroup { key = name, label = PoiClean(desc, name), order = i };
                    category.family = FamilyKey(category.label);
                    groups.Add(category);
                    stack.Clear();
                    sub = null;
                    continue;
                }
                if (toggles.Contains(name) || Skip(name)) continue;
                if (Hidden(sh, i)) continue;
                var cur = stack.Count > 0 ? stack.Peek() : category;
                if (cur == null)
                {
                    cur = category = new CopyGroup { key = "_top", label = "基本", family = "基本", order = i };
                    groups.Add(cur);
                }
                cur.props.Add(MakeProp(sh, i, PoiClean(desc, name), sub));
            }
            // Same name in several places ("Audio Link ♫" under each decal): add the parent's name
            foreach (var dup in groups.GroupBy(g => g.label).Where(x => x.Count() > 1))
                foreach (var g in dup)
                    if (parents.TryGetValue(g, out var parent)) g.label = parent.label + " › " + g.label;
            return groups;
        }

        static string PoiClean(string desc, string fallback)
        {
            if (string.IsNullOrEmpty(desc)) return fallback;
            int k = desc.IndexOf("--{", StringComparison.Ordinal);
            if (k >= 0) desc = desc.Substring(0, k);
            desc = desc.Trim().TrimEnd('#', '}', ' ');
            return desc.Length == 0 ? fallback : desc;
        }

        static string PoiRef(string desc)
        {
            var m = Regex.Match(desc ?? "", @"reference_property\s*:\s*([A-Za-z0-9_]+)");
            return m.Success ? m.Groups[1].Value : null;
        }

        static readonly (string label, string[] prefixes)[] FallbackSets =
        {
            ("メインカラー・テクスチャ", new[] { "_Color", "_MainTex", "_Main" }),
            ("明るさ・ライティング", new[] { "_LightMinLimit", "_LightMaxLimit", "_BeforeExposureLimit", "_MonochromeLighting", "_AsUnlit", "_VertexLightStrength", "_lilDirectionalLightStrength", "_AlphaBoostFA", "_Lighting", "_ShadowEnvStrength", "_LightDirection" }),
            ("輪郭線", new[] { "_Outline" }),
            ("透過", new[] { "_Cutoff", "_Transparent", "_Alpha", "_Dither", "_SubpassCutoff" }),
            ("反射・光沢", new[] { "_Smoothness", "_Metallic", "_Reflect", "_ApplyReflection", "_SpecularToon", "_ApplySpecular", "_GSAA" }),
            ("描画", new[] { "_Cull", "_ZWrite", "_ZTest", "_SrcBlend", "_DstBlend", "_BlendOp", "_Stencil", "_Offset", "_ColorMask", "_AlphaToMask", "_Fur", "_Invisible" }),
        };

        /// <summary>lilToon and other shaders: each _UseX toggle starts a group of the _X… properties (longest name wins)</summary>
        static List<CopyGroup> BuildByToggle(Shader sh)
        {
            int n = sh.GetPropertyCount();
            var starters = new List<(string stem, CopyGroup g)>();
            for (int i = 0; i < n; i++)
            {
                string name = sh.GetPropertyName(i);
                var type = sh.GetPropertyType(i);
                if (type != ShaderPropertyType.Float && type != ShaderPropertyType.Range && type != ShaderPropertyType.Int) continue;
                if (!name.StartsWith("_Use", StringComparison.Ordinal) || name.Length < 6 || !char.IsUpper(name[4])) continue;
                string stem = name.Substring(4);
                if (stem.EndsWith("Tex", StringComparison.Ordinal) || stem.EndsWith("Map", StringComparison.Ordinal)) stem = stem.Substring(0, stem.Length - 3);
                var g = new CopyGroup { key = name, label = ShaderLabel(sh.GetPropertyDescription(i), stem), family = FamilyKey(stem), toggle = name, order = i };
                starters.Add(("_" + stem, g));
            }
            var fallback = FallbackSets.Select((s, k) => new CopyGroup { key = "_set" + k, label = s.label, family = s.label, order = int.MaxValue - 100 + k }).ToList();
            var other = new CopyGroup { key = "_other", label = "その他", family = "その他", order = int.MaxValue };
            for (int i = 0; i < n; i++)
            {
                string name = sh.GetPropertyName(i);
                if (Skip(name) || Hidden(sh, i) || starters.Any(s => s.g.toggle == name)) continue;
                CopyGroup g = null;
                int best = 0;
                foreach (var s in starters)
                    if (name.StartsWith(s.stem, StringComparison.Ordinal) && s.stem.Length > best) { g = s.g; best = s.stem.Length; }
                // lilToon: _Color2nd / _Color3rd belong to the 2nd / 3rd main color
                if (g == null && (name.StartsWith("_Color2nd", StringComparison.Ordinal) || name.StartsWith("_Color3rd", StringComparison.Ordinal)))
                    g = starters.FirstOrDefault(s => s.stem == "_Main" + name.Substring(6, 3)).g;
                if (g == null)
                {
                    for (int k = 0; k < FallbackSets.Length && g == null; k++)
                        if (FallbackSets[k].prefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal))) g = fallback[k];
                    if (g == null) g = other;
                    if (g.order > i && g != other) g.order = i;
                }
                var om = Regex.Match(name.Substring(1), "[0-9](st|nd|rd)");
                g.props.Add(MakeProp(sh, i, ShaderLabel(sh.GetPropertyDescription(i), name), om.Success && !g.label.Contains(om.Value) ? om.Value : null));
            }
            var all = starters.Select(s => s.g).Concat(fallback).Concat(new[] { other }).Where(g => g.props.Count > 0 || g.toggle != null).ToList();
            return all.OrderBy(g => g.order).ToList();
        }

        static CopyProp MakeProp(Shader sh, int i, string label, string sub)
        {
            return new CopyProp
            {
                name = sh.GetPropertyName(i),
                label = label,
                sub = sub,
                type = sh.GetPropertyType(i),
                noScaleOffset = (sh.GetPropertyFlags(i) & ShaderPropertyFlags.NoScaleOffset) != 0
            };
        }

        /// <summary>"MatCap2nd" / "Matcap 1" / "Emission 3" → the same family ("matcap", "emission")</summary>
        static string FamilyKey(string s)
        {
            s = (s ?? "").ToLowerInvariant().Replace("1st", "").Replace("2nd", "").Replace("3rd", "");
            return Regex.Replace(s, @"[0-9\s_]", "");
        }

        static string NormProp(string s)
        {
            s = s.Replace("1st", "").Replace("2nd", "").Replace("3rd", "");
            return Regex.Replace(s, "[0-9]", "");
        }

        // ───── lilToon の表示名 ─────
        static MethodInfo _lilLoc;
        static bool _lilTried;

        /// <summary>The label the shader's own inspector shows. lilToon keys ("sShadow", "sBorder") go through lilToon's translation</summary>
        static string ShaderLabel(string desc, string fallback)
        {
            if (string.IsNullOrEmpty(desc)) return fallback;
            string first = desc.Split('|')[0];
            if (!first.Split('+').Any(IsLilKey)) return first;
            return string.Concat(first.Split('+').Select(LilLoc)).Split('|')[0];
        }

        static bool IsLilKey(string k) => k.Length > 1 && k[0] == 's' && char.IsUpper(k[1]);

        static string LilLoc(string key)
        {
            if (!_lilTried)
            {
                _lilTried = true;
                try
                {
                    var t = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name == "lilToon.Editor")
                        .Select(a => a.GetType("lilToon.lilLanguageManager")).FirstOrDefault(x => x != null);
                    if (t != null)
                    {
                        t.GetMethod("InitializeLanguage", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.Invoke(null, null);
                        _lilLoc = t.GetMethod("GetLoc", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(string) }, null);
                    }
                }
                catch (Exception) { _lilLoc = null; }
            }
            if (_lilLoc != null)
            {
                try
                {
                    var r = _lilLoc.Invoke(null, new object[] { key }) as string;
                    if (!string.IsNullOrEmpty(r) && r != key) return r;
                }
                catch (Exception) { }
            }
            // No lilToon editor: "sShadowColor" → "Shadow Color"
            if (!IsLilKey(key)) return key;
            return Regex.Replace(key.Substring(1), "(?<=[a-z0-9])(?=[A-Z])", " ");
        }

        // ───── 値 ─────

        static bool SameValue(Material a, Material b, string p, ShaderPropertyType type)
        {
            switch (type)
            {
                case ShaderPropertyType.Color: return a.GetColor(p) == b.GetColor(p);
                case ShaderPropertyType.Vector: return a.GetVector(p) == b.GetVector(p);
                case ShaderPropertyType.Float:
                case ShaderPropertyType.Range: return Mathf.Approximately(a.GetFloat(p), b.GetFloat(p));
                case ShaderPropertyType.Texture: return a.GetTexture(p) == b.GetTexture(p);
                case ShaderPropertyType.Int: return a.GetInteger(p) == b.GetInteger(p);
            }
            return true;
        }

        static bool IsOn(Material m, string p) => m.HasProperty(p) && m.GetFloat(p) > 0.5f;

        /// <summary>Copy one value (textures with tiling), and keep the shader keyword of on/off properties in step</summary>
        static void CopyValue(Material src, string sp, Material dst, string dp, ShaderPropertyType type)
        {
            if (!dst.HasProperty(dp) || !src.HasProperty(sp)) return;
            switch (type)
            {
                case ShaderPropertyType.Color: dst.SetColor(dp, src.GetColor(sp)); break;
                case ShaderPropertyType.Vector: dst.SetVector(dp, src.GetVector(sp)); break;
                case ShaderPropertyType.Float:
                case ShaderPropertyType.Range: dst.SetFloat(dp, src.GetFloat(sp)); SyncKeyword(dst, dp); break;
                case ShaderPropertyType.Int: dst.SetInteger(dp, src.GetInteger(sp)); break;
                case ShaderPropertyType.Texture:
                    dst.SetTexture(dp, src.GetTexture(sp));
                    dst.SetTextureScale(dp, src.GetTextureScale(sp));
                    dst.SetTextureOffset(dp, src.GetTextureOffset(sp));
                    break;
            }
        }

        static void SetOn(Material m, string p)
        {
            if (!m.HasProperty(p)) return;
            m.SetFloat(p, 1f);
            SyncKeyword(m, p);
        }

        /// <summary>[Toggle(KEYWORD)] / [ThryToggle(KEYWORD)]: the keyword follows the value</summary>
        static void SyncKeyword(Material m, string p)
        {
            string kw = KeywordOf(m.shader, p);
            if (kw == null) return;
            if (m.GetFloat(p) > 0.5f) m.EnableKeyword(kw);
            else m.DisableKeyword(kw);
        }

        static string KeywordOf(Shader sh, string p)
        {
            int i = sh.FindPropertyIndex(p);
            if (i < 0) return null;
            foreach (var a in sh.GetPropertyAttributes(i))
            {
                var m = Regex.Match(a, @"^(?:Thry)?Toggle\(\s*([A-Za-z_][A-Za-z0-9_]*)\s*\)$");
                if (m.Success && m.Groups[1].Value != "true" && m.Groups[1].Value != "false") return m.Groups[1].Value;
            }
            return null;
        }

        static string ValueText(Material m, CopyProp p)
        {
            if (!m.HasProperty(p.name)) return "—";
            switch (p.type)
            {
                case ShaderPropertyType.Color: return "#" + ColorUtility.ToHtmlStringRGBA(m.GetColor(p.name));
                case ShaderPropertyType.Vector: return m.GetVector(p.name).ToString("0.##");
                case ShaderPropertyType.Float:
                case ShaderPropertyType.Range: return m.GetFloat(p.name).ToString("0.###");
                case ShaderPropertyType.Texture: var t = m.GetTexture(p.name); return t != null ? t.name : "なし";
                case ShaderPropertyType.Int: return m.GetInteger(p.name).ToString();
            }
            return "";
        }

        // ───── シェーダー変換 ─────

        static bool IsLockedShader(Shader s) => s != null && s.name.StartsWith("Hidden/Locked", StringComparison.Ordinal);

        static string RenderKind(Material m) => m.renderQueue >= 2900 ? "trans" : m.renderQueue >= 2450 ? "cut" : "opaque";

        /// <summary>
        /// A material to take the shader and the transparency settings from: one of the avatar's materials with the source's
        /// kind of shader and the same transparency as the target (lilToon has separate shaders for cutout / transparent). Else the source
        /// </summary>
        Material ConvertTemplate(Material target)
        {
            string kind = ShaderKind(_source);
            var hit = _mats.Select(r => r.mat).FirstOrDefault(m => m != null && m != target && !IsLockedShader(m.shader) &&
                ShaderKind(m) == kind && RenderKind(m) == RenderKind(target));
            return hit ?? _source;
        }

        /// <summary>The shader to convert to (Poiyomi locked shaders point back to the original). Null if unknown</summary>
        static Shader ConvertShaderOf(Material template)
        {
            if (template == null || template.shader == null) return null;
            if (!IsLockedShader(template.shader)) return template.shader;
            string orig = template.GetTag("OriginalShader", false, "");
            return string.IsNullOrEmpty(orig) ? null : Shader.Find(orig);
        }

        static readonly string[] RenderProps =
        {
            "_Mode", "_BlendOp", "_BlendOpAlpha", "_SrcBlend", "_DstBlend", "_SrcBlendAlpha", "_DstBlendAlpha", "_ZWrite", "_ZTest",
            "_AlphaToCoverage", "_AlphaToMask", "_Cutoff", "_TransparentMode", "_AlphaPremultiply", "_AlphaForceOpaque",
            "_SrcBlendFA", "_DstBlendFA", "_SrcBlendAlphaFA", "_DstBlendAlphaFA", "_BlendOpFA", "_BlendOpAlphaFA"
        };

        static readonly string[] RenderKeywords = { "_ALPHATEST_ON", "_ALPHABLEND_ON", "_ALPHAPREMULTIPLY_ON", "_ALPHAMODULATE_ON" };

        /// <summary>Switch the target to the template's shader, keeping its own main texture, color and normal map</summary>
        static void ConvertShader(Material t, Material template, Shader sh)
        {
            Texture main = t.HasProperty("_MainTex") ? t.GetTexture("_MainTex") : null;
            Vector2 mainScale = t.HasProperty("_MainTex") ? t.GetTextureScale("_MainTex") : Vector2.one;
            Vector2 mainOffset = t.HasProperty("_MainTex") ? t.GetTextureOffset("_MainTex") : Vector2.zero;
            Color color = t.HasProperty("_Color") ? t.GetColor("_Color") : Color.white;
            Texture bump = t.HasProperty("_BumpMap") ? t.GetTexture("_BumpMap") : null;
            float bumpScale = t.HasProperty("_BumpScale") ? t.GetFloat("_BumpScale") : 1f;

            t.shader = sh;
            foreach (var p in RenderProps)
                if (template.HasProperty(p) && t.HasProperty(p)) t.SetFloat(p, template.GetFloat(p));
            t.renderQueue = template.renderQueue;
            t.SetOverrideTag("RenderType", template.GetTag("RenderType", false, ""));

            // Keywords: transparency ones from the template, feature ones from the target's own on/off values
            t.shaderKeywords = template.shaderKeywords.Where(k => RenderKeywords.Contains(k)).ToArray();
            for (int i = 0; i < sh.GetPropertyCount(); i++)
            {
                var type = sh.GetPropertyType(i);
                if (type == ShaderPropertyType.Float || type == ShaderPropertyType.Range) SyncKeyword(t, sh.GetPropertyName(i));
            }

            if (t.HasProperty("_MainTex"))
            {
                t.SetTexture("_MainTex", main);
                t.SetTextureScale("_MainTex", mainScale);
                t.SetTextureOffset("_MainTex", mainOffset);
            }
            if (t.HasProperty("_Color")) t.SetColor("_Color", color);
            if (bump != null && t.HasProperty("_BumpMap"))
            {
                t.SetTexture("_BumpMap", bump);
                if (t.HasProperty("_BumpScale")) t.SetFloat("_BumpScale", bumpScale);
                SetOn(t, "_UseBumpMap"); // lilToon
            }
        }

        // ───── すでにテクスチャが入っているときの、別の枠 ─────

        /// <summary>
        /// Map the group's chosen properties onto another slot of the same family (MatCap → MatCap 2nd). Properties the other slot
        /// lacks are left out; null if a chosen texture or most of the rest has no place there
        /// </summary>
        static Dictionary<string, string> MapTo(CopyGroup from, CopyGroup to, IEnumerable<string> chosen)
        {
            var byNorm = new Dictionary<string, string>();
            foreach (var p in to.props)
            {
                string k = NormProp(p.name);
                if (byNorm.ContainsKey(k)) byNorm[k] = null; // ambiguous
                else byNorm[k] = p.name;
            }
            var map = new Dictionary<string, string>();
            int total = 0;
            foreach (var c in chosen)
            {
                total++;
                if (byNorm.TryGetValue(NormProp(c), out var q) && q != null) { map[c] = q; continue; }
                var cp = from.props.FirstOrDefault(p => p.name == c);
                if (cp != null && cp.type == ShaderPropertyType.Texture) return null;
            }
            return total > 0 && map.Count * 10 >= total * 7 ? map : null;
        }

        bool SlotFree(Material t, CopyGroup g)
        {
            if (g.toggle != null && IsOn(t, g.toggle)) return false;
            return g.props.Where(p => p.type == ShaderPropertyType.Texture && !KitUtil.Has(p.name, "mask"))
                .All(p => !t.HasProperty(p.name) || t.GetTexture(p.name) == null);
        }

        List<Conflict> FindConflicts(List<CopyGroup> groups, List<Material> targets)
        {
            var list = new List<Conflict>();
            var chosenGroups = groups.Where(g => g.props.Any(p => _props.Contains(p.name))).ToList();
            for (int k = 0; k < targets.Count; k++)
            {
                var t = targets[k];
                foreach (var g in chosenGroups)
                {
                    string hit = g.props.Where(p => p.type == ShaderPropertyType.Texture && _props.Contains(p.name))
                        .Select(p => p.name)
                        .FirstOrDefault(p => _source.GetTexture(p) != null && t.HasProperty(p) && t.GetTexture(p) != null && t.GetTexture(p) != _source.GetTexture(p));
                    if (hit == null) continue;
                    var chosen = g.props.Where(p => _props.Contains(p.name)).Select(p => p.name).ToList();
                    var alt = groups.FirstOrDefault(h => h != g && h.family == g.family && !string.IsNullOrEmpty(g.family) && h.HasTexture &&
                        !chosenGroups.Contains(h) && MapTo(g, h, chosen) != null && SlotFree(t, h));
                    list.Add(new Conflict { row = k, group = g, alt = alt, prop = hit });
                }
            }
            return list;
        }

        string ChoiceKey(Material t, CopyGroup g) => t.GetInstanceID() + "/" + g.key;

        int ChoiceOf(Material t, Conflict c)
        {
            if (_conflictChoice.TryGetValue(ChoiceKey(t, c.group), out int v) && (v != ConflictShift || c.alt != null)) return v;
            return c.alt != null ? ConflictShift : ConflictKeep;
        }

        // ───── 画面 ─────

        void RefreshDiff(List<CopyGroup> groups, List<Material> targets)
        {
            string key = _source.GetInstanceID() + ":" + string.Join(",", targets.Select(t => t.GetInstanceID() + "/" + t.shader.GetInstanceID()));
            if (key == _diffKey && EditorApplication.timeSinceStartup - _diffAt < 0.5) return;
            _diffKey = key;
            _diffAt = EditorApplication.timeSinceStartup;
            _diff = new Dictionary<string, int>();
            foreach (var g in groups)
                foreach (var p in g.props)
                    _diff[p.name] = targets.Count(t => t.HasProperty(p.name) && !SameValue(t, _source, p.name, p.type));
        }

        int DiffOf(string p) => _diff.TryGetValue(p, out int n) ? n : 0;

        static readonly Color OnChip = new Color(0.30f, 0.70f, 0.40f), OffChip = new Color(0.45f, 0.45f, 0.45f), DiffColor = new Color(1f, 0.6f, 0.25f);

        void DrawCopy()
        {
            EditorGUILayout.HelpBox("「コピー元」の設定のうち、チェックした項目だけを、左でチェックしたマテリアルにコピーします。\n" +
                "まとまり（影・MatCap など）ごとに選べます。コピー元で ON になっている機能は、コピー先が OFF でも ON にして入れます。", MessageType.None);
            using (new EditorGUILayout.HorizontalScope())
            {
                _source = (Material)EditorGUILayout.ObjectField("コピー元", _source, typeof(Material), false);
                if (GUILayout.Button(new GUIContent("選択中", "Project や左の一覧でクリックしたマテリアルをコピー元にします"), GUILayout.Width(52)))
                {
                    if (Selection.activeObject is Material sm) _source = sm;
                    else ShowNotification(new GUIContent("マテリアルを選択してください"));
                }
            }
            if (_source == null || _source.shader == null)
            {
                GUILayout.Label("左の一覧で右クリック →「設定コピーの「コピー元」にする」でも選べます。", EditorStyles.wordWrappedMiniLabel);
                return;
            }
            GUILayout.Label("シェーダー: " + ShaderKind(_source) + "（" + _source.shader.name + "）", EditorStyles.miniLabel);

            var groups = GroupsOf(_source.shader);
            var rows = _mats.Where(m => m.on && m.mat != _source).ToList();
            var targets = rows.Select(r => r.mat).ToList();
            if (Event.current.type == EventType.Layout) RefreshDiff(groups, targets);

            // What is shown: search, "違う所だけ", "元で ON だけ"
            bool filtering = !string.IsNullOrEmpty(_propFilter);
            var visible = new List<(CopyGroup g, List<CopyProp> props)>();
            foreach (var g in groups)
            {
                if (_onOnly && (g.toggle == null || !IsOn(_source, g.toggle))) continue;
                bool groupHit = filtering && KitUtil.Search(_propFilter, g.label);
                var props = g.props.Where(p => (!filtering || groupHit || KitUtil.Search(_propFilter, p.label, p.name, p.sub ?? "")) && (!_diffOnly || DiffOf(p.name) > 0)).ToList();
                if (props.Count == 0 && !(g.toggle != null && (groupHit || !filtering) && !_diffOnly)) continue;
                visible.Add((g, props));
            }
            int visibleProps = visible.Sum(v => v.props.Count);

            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                _propFilter = KitUtil.SearchBox(_propFilter);
                _diffOnly = GUILayout.Toggle(_diffOnly, new GUIContent("違う所だけ", "左でチェックしたマテリアルと値が違う項目だけを出します"), EditorStyles.toolbarButton, GUILayout.Width(64));
                _onOnly = GUILayout.Toggle(_onOnly, new GUIContent("元で ON だけ", "コピー元で ON になっている機能（影・Matcap など）だけを出します"), EditorStyles.toolbarButton, GUILayout.Width(72));
                if (GUILayout.Button("全部閉じる", EditorStyles.toolbarButton, GUILayout.Width(60))) _openGroups.Clear();
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(visibleProps == 0))
                    if (GUILayout.Button(new GUIContent("☑ 表示中を全部チェック（" + visibleProps + "）", "今の表示（検索・違う所だけ・元で ON だけ）で出ている項目を全部チェックします。閉じているまとまりの中も含みます"), EditorStyles.miniButtonLeft))
                        foreach (var v in visible) foreach (var p in v.props) _props.Add(p.name);
                using (new EditorGUI.DisabledScope(visibleProps == 0))
                    if (GUILayout.Button(new GUIContent("☐ 表示中を外す", "今出ている項目のチェックを外します"), EditorStyles.miniButtonMid, GUILayout.Width(100)))
                        foreach (var v in visible) foreach (var p in v.props) _props.Remove(p.name);
                using (new EditorGUI.DisabledScope(_props.Count == 0))
                    if (GUILayout.Button("全部外す（" + _props.Count + "）", EditorStyles.miniButtonRight, GUILayout.Width(90))) _props.Clear();
            }

            _scrollR = EditorGUILayout.BeginScrollView(_scrollR);
            int idx = 0;
            foreach (var v in visible) DrawGroup(v.g, v.props, targets, filtering, idx++);
            if (visible.Count == 0)
                GUILayout.Label(_diffOnly && targets.Count == 0 ? "違う所はありません（左でマテリアルをチェックしてください）" : "該当する項目がありません", EditorStyles.centeredGreyMiniLabel);
            EditorGUILayout.EndScrollView();

            DrawCopyFooter(groups, rows, targets);
        }

        void DrawGroup(CopyGroup g, List<CopyProp> props, List<Material> targets, bool filtering, int idx)
        {
            int sel = g.props.Count(p => _props.Contains(p.name));
            int differ = g.props.Count(p => DiffOf(p.name) > 0);
            var r = EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            if (idx % 2 == 0) EditorGUI.DrawRect(r, new Color(0, 0, 0, 0.05f));
            bool open = _openGroups.Contains(g.key) || (filtering && props.Count > 0);
            using (new EditorGUILayout.HorizontalScope())
            {
                bool nOpen = GUILayout.Toggle(open, GUIContent.none, EditorStyles.foldout, GUILayout.Width(14));
                if (nOpen != open && !filtering) { if (nOpen) _openGroups.Add(g.key); else _openGroups.Remove(g.key); }
                bool all = sel > 0 && sel == g.props.Count;
                EditorGUI.showMixedValue = sel > 0 && !all;
                bool nAll = EditorGUILayout.ToggleLeft(new GUIContent(g.label, "このまとまりの項目を全部チェック / 外す"), all, EditorStyles.boldLabel, GUILayout.MinWidth(120));
                EditorGUI.showMixedValue = false;
                if (nAll != all)
                {
                    if (nAll && g.props.Count > 0) foreach (var p in g.props) _props.Add(p.name);
                    else foreach (var p in g.props) _props.Remove(p.name);
                }
                GUILayout.FlexibleSpace();
                if (g.toggle != null && _source.HasProperty(g.toggle))
                {
                    bool on = IsOn(_source, g.toggle);
                    Chip(on ? "元: ON" : "元: OFF", on ? OnChip : OffChip, "コピー元でこの機能が使われているか");
                    int off = on ? targets.Count(t => t.HasProperty(g.toggle) && !IsOn(t, g.toggle)) : 0;
                    if (off > 0) GUILayout.Label(new GUIContent("先の " + off + " 個は OFF→ON", "チェックしてコピーすると、コピー先でもこの機能を ON にします"), EditorStyles.miniLabel);
                }
                if (targets.Count > 0 && differ > 0)
                {
                    var c = GUI.contentColor;
                    GUI.contentColor = DiffColor;
                    GUILayout.Label("違う " + differ, EditorStyles.miniLabel);
                    GUI.contentColor = c;
                }
                GUILayout.Label(sel + "/" + g.props.Count, EditorStyles.miniLabel, GUILayout.Width(44));
            }
            if (open)
            {
                string lastSub = null;
                foreach (var p in props)
                {
                    if (p.sub != lastSub)
                    {
                        lastSub = p.sub;
                        if (!string.IsNullOrEmpty(p.sub)) GUILayout.Label("　" + p.sub, EditorStyles.miniBoldLabel);
                    }
                    DrawPropRow(p);
                }
            }
            EditorGUILayout.EndVertical();
        }

        void Chip(string text, Color c, string tip)
        {
            var rect = GUILayoutUtility.GetRect(new GUIContent(text), EditorStyles.miniLabel, GUILayout.Width(52));
            EditorGUI.DrawRect(rect, c);
            var st = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter, normal = { textColor = Color.white } };
            GUI.Label(rect, new GUIContent(text, tip), st);
        }

        void DrawPropRow(CopyProp p)
        {
            bool on = _props.Contains(p.name);
            int differ = DiffOf(p.name);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(18);
                bool nv = EditorGUILayout.ToggleLeft(new GUIContent(p.label, p.name), on, differ > 0 ? EditorStyles.boldLabel : EditorStyles.label, GUILayout.MinWidth(140));
                if (nv && !on) _props.Add(p.name);
                if (!nv && on) _props.Remove(p.name);
                if (p.type == ShaderPropertyType.Color)
                {
                    var rect = GUILayoutUtility.GetRect(28, 14, GUILayout.Width(28));
                    rect.y += 2;
                    EditorGUI.DrawRect(rect, _source.GetColor(p.name));
                }
                else if (p.type == ShaderPropertyType.Texture)
                {
                    var t = _source.GetTexture(p.name);
                    GUILayout.Label(t != null ? AssetPreview.GetMiniThumbnail(t) : null, GUILayout.Width(18), GUILayout.Height(18));
                }
                GUILayout.Label(ValueText(_source, p), EditorStyles.miniLabel, GUILayout.Width(110));
                var c = GUI.contentColor;
                GUI.contentColor = DiffColor;
                GUILayout.Label(differ > 0 ? "違う " + differ : "", EditorStyles.miniLabel, GUILayout.Width(44));
                GUI.contentColor = c;
            }
        }

        void DrawCopyFooter(List<CopyGroup> groups, List<MatRow> rows, List<Material> targets)
        {
            if (targets.Count == 0)
            {
                using (new EditorGUI.DisabledScope(true))
                    GUILayout.Button("コピー先のマテリアルを、左の一覧でチェックしてください", GUILayout.Height(28));
                return;
            }

            // Targets with another shader: many chosen items would not go in
            var mismatch = new List<int>();
            for (int k = 0; k < targets.Count; k++)
                if (targets[k].shader != _source.shader && !IsLocked(targets[k]) && _props.Any(p => !targets[k].HasProperty(p))) mismatch.Add(k);
            if (mismatch.Count > 0)
            {
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    var kinds = mismatch.Select(k => ShaderKind(targets[k])).Distinct().ToArray();
                    int missing = mismatch.Max(k => _props.Count(p => !targets[k].HasProperty(p)));
                    GUILayout.Label("⚠ コピー先の " + mismatch.Count + " 個はシェーダーが違います（" + string.Join("・", kinds) + "）。選んだ項目のうち最大 " + missing + " 項目が入りません。", EditorStyles.wordWrappedLabel);
                    var shader = ConvertShaderOf(ConvertTemplate(targets[mismatch[0]]));
                    using (new EditorGUI.DisabledScope(shader == null))
                        _convert = EditorGUILayout.ToggleLeft(new GUIContent("コピー元と同じシェーダー（" + ShaderKind(_source) + "）に変換してからコピーする",
                            "メインのテクスチャ・色・ノーマルマップはそのまま残します。透け方は、アバターの同じ種類のマテリアルに合わせます"), _convert && shader != null);
                    if (shader == null) GUILayout.Label("コピー元がロック中で、元のシェーダーが分からないため変換できません。", EditorStyles.miniLabel);
                    else if (_convert) GUILayout.Label("変換後は見た目が変わることがあります。コピーしたあとで確認してください（Undo 可）。", EditorStyles.miniLabel);
                }
            }

            // Targets that already have their own texture where the source's would go
            var conflicts = FindConflicts(groups, targets);
            if (conflicts.Count > 0)
            {
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    GUILayout.Label("コピー先にすでにテクスチャが入っている所（今のテクスチャを優先します）", EditorStyles.boldLabel);
                    foreach (var c in conflicts)
                    {
                        var t = targets[c.row];
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            GUILayout.Label(t.name + "・" + c.group.label, EditorStyles.miniLabel, GUILayout.MinWidth(120));
                            var now = t.GetTexture(c.prop);
                            var src = _source.GetTexture(c.prop);
                            GUILayout.Label(new GUIContent(AssetPreview.GetMiniThumbnail(now), "今: " + now.name), GUILayout.Width(18), GUILayout.Height(18));
                            GUILayout.Label("←", EditorStyles.miniLabel, GUILayout.Width(14));
                            GUILayout.Label(new GUIContent(AssetPreview.GetMiniThumbnail(src), "コピー元: " + src.name), GUILayout.Width(18), GUILayout.Height(18));
                            var labels = new List<string>();
                            var values = new List<int>();
                            if (c.alt != null) { labels.Add("空いている「" + c.alt.label + "」に入れる"); values.Add(ConflictShift); }
                            labels.Add("画像は今のまま（ほかの設定はコピー）"); values.Add(ConflictKeep);
                            labels.Add("上書きする"); values.Add(ConflictOverwrite);
                            int cur = values.IndexOf(ChoiceOf(t, c));
                            int nv = EditorGUILayout.Popup(Mathf.Max(0, cur), labels.ToArray(), GUILayout.Width(200));
                            if (nv != cur) _conflictChoice[ChoiceKey(t, c.group)] = values[nv];
                        }
                    }
                }
            }

            int locked = targets.Count(IsLocked);
            using (new EditorGUI.DisabledScope(_props.Count == 0))
            {
                string label = _props.Count == 0 ? "コピーする項目にチェックを入れてください" :
                    "選んだ " + (targets.Count - locked) + " 個に、" + _props.Count + " 項目をコピー" + (_convert && mismatch.Count > 0 ? "（" + mismatch.Count + " 個はシェーダーを変換）" : "");
                if (GUILayout.Button(label, GUILayout.Height(28)))
                {
                    int copied = RunCopy(groups, rows, targets, mismatch, conflicts);
                    ShowNotification(new GUIContent(copied + " 件コピーしました" + (locked > 0 ? "（ロック中の " + locked + " 個は飛ばしました）" : "")));
                    GUIUtility.ExitGUI();
                }
            }
        }

        int RunCopy(List<CopyGroup> groups, List<MatRow> rows, List<Material> targets, List<int> mismatch, List<Conflict> conflicts)
        {
            // Decide everything before copies are made (Editable may swap in new materials)
            var keep = Enumerable.Range(0, rows.Count).Where(k => !IsLocked(targets[k])).ToList();
            var choice = conflicts.ToDictionary(c => (c.row, c.group.key), c => (ChoiceOf(targets[c.row], c), c));
            var convert = new Dictionary<int, (Material template, Shader shader)>();
            if (_convert)
                foreach (var k in mismatch)
                {
                    var tpl = ConvertTemplate(targets[k]);
                    var sh = ConvertShaderOf(tpl);
                    if (sh != null) convert[k] = (tpl, sh);
                }

            var mats = Editable(keep.Select(k => rows[k]).ToList());
            Undo.RecordObjects(mats.Select(m => (UnityEngine.Object)m).ToArray(), "マテリアル設定コピー");
            var chosenGroups = groups.Where(g => g.props.Any(p => _props.Contains(p.name))).ToList();
            int copied = 0;
            for (int i = 0; i < mats.Count; i++)
            {
                int k = keep[i];
                var t = mats[i];
                if (convert.TryGetValue(k, out var cv)) ConvertShader(t, cv.template, cv.shader);
                foreach (var g in chosenGroups)
                {
                    var chosen = g.props.Where(p => _props.Contains(p.name)).ToList();
                    choice.TryGetValue((k, g.key), out var ch);
                    bool conflict = ch.c != null;
                    if (conflict && ch.Item1 == ConflictShift && ch.c.alt != null)
                    {
                        // Into the free slot of the same kind (MatCap → MatCap 2nd)
                        var map = MapTo(g, ch.c.alt, chosen.Select(p => p.name));
                        foreach (var p in chosen) if (map.TryGetValue(p.name, out var q)) { CopyValue(_source, p.name, t, q, p.type); copied++; }
                        if (g.toggle != null && ch.c.alt.toggle != null && IsOn(_source, g.toggle)) SetOn(t, ch.c.alt.toggle);
                        continue;
                    }
                    foreach (var p in chosen)
                    {
                        if (!t.HasProperty(p.name)) continue;
                        if (conflict && ch.Item1 == ConflictKeep && p.type == ShaderPropertyType.Texture && t.GetTexture(p.name) != null) continue;
                        CopyValue(_source, p.name, t, p.name, p.type);
                        copied++;
                    }
                    // A feature on in the source is turned on in the target too
                    if (g.toggle != null && IsOn(_source, g.toggle)) SetOn(t, g.toggle);
                }
                EditorUtility.SetDirty(t);
            }
            _diffKey = null;
            return copied;
        }
    }
}
#endif
