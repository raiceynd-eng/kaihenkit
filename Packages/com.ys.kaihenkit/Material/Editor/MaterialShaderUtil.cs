// マテリアル：シェーダーごとの決まりごと（キーワードの同期・lilToon の描画モードと輪郭線・Poiyomi のロック解除）
// lilToon と Poiyomi の本体の処理を呼び出して使う（入っていないときは何もしない）
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.MaterialTool
{
    static class MatShader
    {
        // ───── Poiyomi のロック ─────

        public static bool IsLockedShader(Shader s) => s != null && s.name.StartsWith("Hidden/Locked", StringComparison.Ordinal);
        public static bool IsLocked(Material m) => m != null && IsLockedShader(m.shader);

        /// <summary>The shader a locked Poiyomi material came from (null if it is not in the project)</summary>
        public static Shader OriginalShader(Material m)
        {
            if (m == null) return null;
            string guid = m.GetTag("OriginalShaderGUID", false, "");
            if (!string.IsNullOrEmpty(guid))
            {
                var byGuid = AssetDatabase.LoadAssetAtPath<Shader>(AssetDatabase.GUIDToAssetPath(guid));
                if (byGuid != null && !IsLockedShader(byGuid)) return byGuid;
            }
            string name = m.GetTag("OriginalShader", false, "");
            return string.IsNullOrEmpty(name) ? null : Shader.Find(name);
        }

        static MethodInfo _unlock;
        static bool _unlockTried;

        /// <summary>Poiyomi's own "unlock" (Thry ShaderOptimizer). Null when Poiyomi is not in the project</summary>
        static MethodInfo UnlockMethod()
        {
            if (_unlockTried) return _unlock;
            _unlockTried = true;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = a.GetTypes(); }
                catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
                catch (Exception) { continue; }
                foreach (var t in types)
                {
                    if (t.Name != "ShaderOptimizer" || t.Namespace == null || !t.Namespace.StartsWith("Thry", StringComparison.Ordinal)) continue;
                    var m = t.GetMethods(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(x => x.Name == "UnlockMaterials" && x.GetParameters().Length >= 1 &&
                                x.GetParameters()[0].ParameterType.IsAssignableFrom(typeof(List<Material>)))
                            ?? t.GetMethods(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(x => x.Name == "SetLockedForAllMaterials" && x.GetParameters().Length >= 2 &&
                                x.GetParameters()[0].ParameterType.IsAssignableFrom(typeof(List<Material>)) && x.GetParameters()[1].ParameterType == typeof(int));
                    if (m != null) { _unlock = m; return m; }
                }
            }
            return null;
        }

        public static bool CanUnlock => UnlockMethod() != null;

        /// <summary>
        /// Unlock with Poiyomi's own unlock. Returns the materials that are unlocked afterwards.
        /// A locked shader another material still uses is kept (Poiyomi checks that itself)
        /// </summary>
        public static List<Material> Unlock(List<Material> mats, out string error)
        {
            error = null;
            var todo = mats.Where(IsLocked).ToList();
            if (todo.Count == 0) return new List<Material>();
            var noShader = todo.Where(m => OriginalShader(m) == null).ToList();
            if (noShader.Count > 0)
                error = "元のシェーダー（" + string.Join("、", noShader.Select(m => m.GetTag("OriginalShader", false, "?")).Distinct().Take(2).ToArray()) + "）がプロジェクトに無いので解除できません。その Poiyomi を入れてください";
            todo = todo.Except(noShader).ToList();
            var method = UnlockMethod();
            if (method == null)
            {
                if (todo.Count > 0) error = "Poiyomi がプロジェクトに入っていないので、ロックを解除できません";
                return new List<Material>();
            }
            if (todo.Count == 0) return new List<Material>();
            var ps = method.GetParameters();
            var args = new object[ps.Length];
            args[0] = todo;
            for (int i = 1; i < ps.Length; i++)
            {
                if (method.Name == "SetLockedForAllMaterials" && i == 1) args[i] = 0;              // lock state: unlocked
                else if (ps[i].ParameterType == typeof(bool)) args[i] = false;                      // no progress bar, no dialog
                else if (ps[i].HasDefaultValue) args[i] = ps[i].DefaultValue;
                else args[i] = ps[i].ParameterType.IsValueType ? Activator.CreateInstance(ps[i].ParameterType) : null;
            }
            try { method.Invoke(null, args); }
            catch (Exception e)
            {
                Debug.LogWarning("[改変キット] Poiyomi のロック解除に失敗: " + (e.InnerException ?? e).Message);
                error = "ロックを解除できませんでした（Console を見てください）";
            }
            var done = todo.Where(m => !IsLocked(m)).ToList();
            if (done.Count < todo.Count && error == null) error = (todo.Count - done.Count) + " 個はロックを解除できませんでした";
            return done;
        }

        // ───── キーワード ─────

        /// <summary>
        /// Keep the shader keywords in step with the on/off values (Poiyomi's ThryToggle, Unity's Toggle / KeywordEnum …).
        /// This is what the material inspector does after a change. Poiyomi drops features without their keyword when it locks
        /// </summary>
        public static void SyncKeywords(Material m)
        {
            if (m == null || m.shader == null || IsLocked(m)) return;
            try { MaterialEditor.ApplyMaterialPropertyDrawers(m); }
            catch (Exception e) { Debug.LogWarning("[改変キット] キーワードの同期に失敗（" + m.name + "）: " + e.Message); }
            if (Lil(m) is LilInfo li && li.multi) LilSetupMulti(m);
        }

        // ───── lilToon ─────

        /// <summary>What the lilToon shader variant of a material is (lilToon keeps rendering mode and outline in separate shaders)</summary>
        public class LilInfo
        {
            public bool multi, custom, lite, tess, outline;
            public int mode, tmode; // lilToon.RenderingMode / TransparentMode
        }

        static Type _lilUtils, _lilShaderUtils, _lilRM, _lilTM, _lilManager;
        static bool _lilTried, _lilInit;
        static readonly Dictionary<string, MethodInfo> _lilNameMethods = new Dictionary<string, MethodInfo>();
        static readonly Dictionary<Shader, LilInfo> _lilCache = new Dictionary<Shader, LilInfo>();

        static bool LilReady()
        {
            if (!_lilTried)
            {
                _lilTried = true;
                // lilToon's editor code (its own assembly, or Assembly-CSharp-Editor in old versions)
                var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "lilToon.Editor")
                          ?? AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a =>
                          {
                              try { return a.GetType("lilToon.lilMaterialUtils") != null; }
                              catch (Exception) { return false; }
                          });
                if (asm != null)
                {
                    _lilUtils = asm.GetType("lilToon.lilMaterialUtils");
                    _lilShaderUtils = asm.GetType("lilToon.lilShaderUtils");
                    _lilRM = asm.GetType("lilToon.RenderingMode");
                    _lilTM = asm.GetType("lilToon.TransparentMode");
                    _lilManager = asm.GetType("lilToon.lilShaderManager");
                }
            }
            return _lilUtils != null && _lilShaderUtils != null && _lilRM != null && _lilTM != null;
        }

        static bool LilName(string method, string shaderName)
        {
            if (!_lilNameMethods.TryGetValue(method, out var m))
                _lilNameMethods[method] = m = _lilShaderUtils.GetMethod(method, BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);
            if (m == null) return false;
            try { return (bool)m.Invoke(null, new object[] { shaderName }); }
            catch (Exception) { return false; }
        }

        public static bool IsLilShader(Shader s) => s != null && s.name.IndexOf("liltoon", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>null when m is not a lilToon material, or lilToon's editor is not there</summary>
        public static LilInfo Lil(Material m)
        {
            if (m == null || !IsLilShader(m.shader) || !LilReady()) return null;
            // What the shader name says is the same for every material on it (looked up once per shader)
            if (!_lilCache.TryGetValue(m.shader, out var b)) _lilCache[m.shader] = b = LilOfShader(m.shader.name);
            return new LilInfo
            {
                multi = b.multi, custom = b.custom, lite = b.lite, tess = b.tess, mode = b.mode, tmode = b.tmode,
                outline = b.multi ? m.HasProperty("_UseOutline") && m.GetFloat("_UseOutline") > 0.5f : b.outline,
            };
        }

        static LilInfo LilOfShader(string n)
        {
            var li = new LilInfo
            {
                multi = LilName("IsMultiShaderName", n),
                custom = LilName("IsOptionalShaderName", n) || LilName("IsFakeShadowShaderName", n),
                lite = LilName("IsLiteShaderName", n),
            };
            bool cutout = LilName("IsCutoutShaderName", n);
            bool trans = LilName("IsTransparentShaderName", n) || LilName("IsOverlayShaderName", n);
            bool refr = !li.multi && LilName("IsRefractionShaderName", n);
            bool blur = !li.multi && LilName("IsBlurShaderName", n);
            bool fur = !li.multi && LilName("IsFurShaderName", n);
            bool gem = !li.multi && LilName("IsGemShaderName", n);
            bool one = LilName("IsOnePassShaderName", n);
            bool two = LilName("IsTwoPassShaderName", n);
            li.tess = !li.multi && LilName("IsTessellationShaderName", n);
            li.outline = !li.multi && LilName("IsOutlineShaderName", n);
            // Same order as lilToon's own inspector (CheckShaderType)
            li.mode = 0;
            if (cutout) li.mode = 1;
            if (trans) li.mode = 2;
            if (refr) li.mode = 3;
            if (refr && blur) li.mode = 4;
            if (fur) li.mode = 5;
            if (fur && cutout) li.mode = 6;
            if (fur && two) li.mode = 7;
            if (gem) li.mode = 8;
            li.tmode = one ? 1 : (!fur && two) ? 2 : 0;
            return li;
        }

        /// <summary>Can this material's lilToon variant be switched by the kit</summary>
        public static bool LilSwitchable(LilInfo li) => li != null && !li.multi && !li.custom;

        static readonly string[] ModeNames = { "不透明", "カットアウト", "半透明", "屈折", "屈折ぼかし", "ファー", "ファー（カットアウト）", "ファー（2パス）", "宝石" };
        public static string LilModeName(int mode) => mode >= 0 && mode < ModeNames.Length ? ModeNames[mode] : mode.ToString();

        /// <summary>
        /// Switch a lilToon material to another rendering mode / outline with lilToon's own setup (the same as the inspector).
        /// Null arguments keep the current value. Returns false when nothing could be done
        /// </summary>
        public static bool LilSetVariant(Material m, int? mode, int? tmode, bool? outline)
        {
            var li = Lil(m);
            if (!LilSwitchable(li)) return false;
            int nm = mode ?? li.mode, nt = tmode ?? li.tmode;
            bool no = outline ?? li.outline;
            if (nm == li.mode && nt == li.tmode && no == li.outline) return true;
            // (Material, RenderingMode, TransparentMode, isoutl, islite, istess[, ismulti]): older lilToon has no ismulti
            var setup = _lilUtils.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .Where(x => x.Name == "SetupMaterialWithRenderingMode" && (x.GetParameters().Length == 7 || x.GetParameters().Length == 6) &&
                            x.GetParameters()[3].Name == "isoutl" && x.GetParameters()[4].Name == "islite" && x.GetParameters()[5].Name == "istess")
                .OrderByDescending(x => x.GetParameters().Length).FirstOrDefault();
            if (setup == null) return false;
            var args = new List<object> { m, Enum.ToObject(_lilRM, nm), Enum.ToObject(_lilTM, nt), no, li.lite, li.tess };
            if (setup.GetParameters().Length == 7) args.Add(false);
            if (!_lilInit)
            {
                _lilInit = true;
                try { _lilManager?.GetMethod("InitializeShaders", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null); }
                catch (Exception) { }
            }
            var before = m.shader;
            try
            {
                setup.Invoke(null, args.ToArray());
            }
            catch (Exception e)
            {
                Debug.LogWarning("[改変キット] lilToon の描画モードを変えられませんでした（" + m.name + "）: " + (e.InnerException ?? e).Message);
                m.shader = before;
                return false;
            }
            if (m.shader == null || !IsLilShader(m.shader))
            {
                m.shader = before; // that variant is not in this lilToon (for example Lite has no fur)
                return false;
            }
            if (m.HasProperty("_UseOutline")) m.SetFloat("_UseOutline", no ? 1f : 0f);
            return true;
        }

        static void LilSetupMulti(Material m)
        {
            var mi = _lilUtils?.GetMethod("SetupMultiMaterial", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Material) }, null);
            if (mi == null) return;
            try { mi.Invoke(null, new object[] { m }); }
            catch (Exception) { }
        }

        // ───── 機能の ON / OFF ─────

        /// <summary>Is the feature behind this toggle on. lilToon's outline is a shader variant, not a value</summary>
        public static bool FeatureOn(Material m, string toggle)
        {
            if (m == null || string.IsNullOrEmpty(toggle)) return false;
            if (toggle == "_UseOutline")
            {
                var li = Lil(m);
                if (li != null) return li.outline;
            }
            return m.HasProperty(toggle) && m.GetFloat(toggle) > 0.5f;
        }

        /// <summary>Turn a feature on or off (keywords are synced by the caller with SyncKeywords)</summary>
        public static void SetFeature(Material m, string toggle, bool on)
        {
            if (m == null || string.IsNullOrEmpty(toggle) || !m.HasProperty(toggle)) return;
            if (toggle == "_UseOutline" && LilSwitchable(Lil(m)))
            {
                LilSetVariant(m, null, null, on);
                return;
            }
            m.SetFloat(toggle, on ? 1f : 0f);
        }

        // ───── 描画（透け方・描画順） ─────

        /// <summary>Properties that make up the rendering mode (Poiyomi's preset sets all of these together)</summary>
        public static readonly string[] RenderProps =
        {
            "_Mode", "_BlendOp", "_BlendOpAlpha", "_SrcBlend", "_DstBlend", "_SrcBlendAlpha", "_DstBlendAlpha", "_ZWrite", "_ZTest",
            "_AlphaToCoverage", "_AlphaToMask", "_Cutoff", "_TransparentMode", "_AlphaPremultiply", "_AlphaForceOpaque",
            "_AddBlendOp", "_AddSrcBlend", "_AddDstBlend", "_AddBlendOpAlpha", "_AddSrcBlendAlpha", "_AddDstBlendAlpha",
            "_OutlineBlendOp", "_OutlineBlendOpAlpha", "_OutlineSrcBlend", "_OutlineDstBlend", "_OutlineSrcBlendAlpha", "_OutlineDstBlendAlpha",
            "_OutlineZWrite", "_OutlineAlphaToMask",
            "_SrcBlendFA", "_DstBlendFA", "_SrcBlendAlphaFA", "_DstBlendAlphaFA", "_BlendOpFA", "_BlendOpAlphaFA"
        };

        /// <summary>The property that picks the rendering mode ("Rendering Preset" / "描画モード")</summary>
        public static bool IsModeProp(Material m, string prop) => prop == "_Mode" || (prop == "_TransparentMode" && IsLilShader(m.shader));

        /// <summary>Copy the rendering mode as the shader's own inspector would: blend settings, render queue and tags</summary>
        public static void CopyRenderState(Material src, Material dst)
        {
            foreach (var p in RenderProps)
                if (src.HasProperty(p) && dst.HasProperty(p)) dst.SetFloat(p, src.GetFloat(p));
            dst.renderQueue = src.renderQueue;
            foreach (var tag in new[] { "RenderType", "VRCFallback" })
            {
                string v = src.GetTag(tag, false, "");
                if (v != dst.GetTag(tag, false, "")) dst.SetOverrideTag(tag, v);
            }
        }

    }
}
#endif
