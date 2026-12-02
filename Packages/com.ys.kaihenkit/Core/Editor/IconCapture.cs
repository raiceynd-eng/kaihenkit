// メニューアイコン用の撮影（パーツだけを、ぴったり・きれいに写す）
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine.SceneManagement;
using UnityEngine;

namespace KaihenKit.Core
{
    public static class IconCapture
    {
        public enum Angle
        {
            Auto,      // いちばん形が分かる向きを自動で選ぶ
            Front,     // 正面（少し上から）
            Diagonal,  // 斜め前
            Side,      // 横
            Back,      // 後ろ
        }

        public class Options
        {
            public Angle angle = Angle.Auto;
            public bool outline = true;          // 暗い服がメニューの背景に埋もれないよう、薄い縁取りを付ける
            public Color outlineColor = new Color(1f, 1f, 1f, 0.85f);
            public int size = 256;
            public float margin = 0.06f;         // 端の余白（割合）
        }

        const int Layer = 31;

        /// <summary>
        /// renderers だけを写したアイコンを作る。avatarRoot はアバターの向き（正面）を決めるのに使う。
        /// ・服（SkinnedMesh）は今のポーズ・シェイプキーで固めてから写すので、表示した直後でも崩れない
        /// ・カメラは平行投影で、パーツがちょうど収まる大きさにする
        /// ・背景を黒と白で2回撮って透明度を計算する（シェーダーの書くアルファに頼らない）
        /// </summary>
        public static Texture2D Capture(IEnumerable<Renderer> renderers, Transform avatarRoot, Options opt = null)
        {
            opt = opt ?? new Options();
            var temps = new List<GameObject>();
            var meshes = new List<Mesh>();
            GameObject lightGo = null;
            try
            {
                var verts = new List<Vector3>();
                MakeTemps(renderers, temps, meshes, verts);
                if (temps.Count == 0 || verts.Count == 0) return null;

                // 2) ライト（このアイコン撮影の層だけを照らす）
                var light = MakeLight(out lightGo);

                // 3) 向きを決める
                var root = avatarRoot != null ? avatarRoot : temps[0].transform;
                Vector3 Dir(Angle a)
                {
                    Vector3 local;
                    switch (a)
                    {
                        case Angle.Diagonal: local = new Vector3(0.6f, 0.25f, 0.8f); break;
                        case Angle.Side: local = new Vector3(1f, 0.15f, 0.05f); break;
                        case Angle.Back: local = new Vector3(0f, 0.2f, -1f); break;
                        default: local = new Vector3(0f, 0.2f, 1f); break;
                    }
                    return root.TransformDirection(local).normalized;
                }

                Vector3 dir;
                if (opt.angle == Angle.Auto)
                {
                    // 小さく撮ってみて、写る面積がいちばん大きい向きを選ぶ（正面を少しひいき）
                    var cands = new[] { Angle.Front, Angle.Diagonal, Angle.Side, Angle.Back };
                    var bias = new[] { 1.15f, 1.08f, 1.0f, 0.9f };
                    float best = -1f;
                    dir = Dir(Angle.Front);
                    for (int i = 0; i < cands.Length; i++)
                    {
                        var d = Dir(cands[i]);
                        var px = Render(verts, d, root.up, 64, opt.margin, light);
                        float score = Coverage(px) * bias[i];
                        if (score > best)
                        {
                            best = score;
                            dir = d;
                        }
                    }
                }
                else dir = Dir(opt.angle);

                // 4) 本番：2倍の大きさで撮って縮める（ふちのギザギザを減らす）
                var big = Render(verts, dir, root.up, opt.size * 2, opt.margin, light);
                var px2 = Downsample(big, opt.size * 2);
                if (opt.outline) px2 = AddOutline(px2, opt.size, opt.outlineColor, Mathf.Max(1, opt.size / 128));
                var tex = new Texture2D(opt.size, opt.size, TextureFormat.RGBA32, false);
                tex.SetPixels(px2);
                tex.Apply();
                return tex;
            }
            finally
            {
                foreach (var g in temps) UnityEngine.Object.DestroyImmediate(g);
                foreach (var m in meshes) UnityEngine.Object.DestroyImmediate(m);
                if (lightGo != null) UnityEngine.Object.DestroyImmediate(lightGo);
            }
        }

        /// <summary>撮影用に、今のポーズ・シェイプキーで固めた複製を作る（撮影用の層に置く）</summary>
        static void MakeTemps(IEnumerable<Renderer> renderers, List<GameObject> temps, List<Mesh> meshes, List<Vector3> verts)
        {
                foreach (var r in renderers.Where(r => r != null && r.enabled))
                {
                    Mesh mesh = null;
                    Matrix4x4 m;
                    var smr = r as SkinnedMeshRenderer;
                    if (smr != null)
                    {
                        if (smr.sharedMesh == null) continue;
                        mesh = new Mesh { name = "KaihenKitIconBake" };
                        // useScale=false：拡大縮小をかけた「見たままの大きさ」で固める。
                        // true にすると Transform の Scale で割った形になり、Scale が 1 でない髪などが
                        // 大きさ・位置ずれして飛んで見える（顔は Scale 1 のことが多いので気づきにくい）
                        smr.BakeMesh(mesh, false);
                        mesh.RecalculateBounds(); // 固めた形で範囲を測り直す（元の Bounds がずれていても消えないように）
                        meshes.Add(mesh);
                        m = Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one);
                    }
                    else if (r is MeshRenderer)
                    {
                        var mf = r.GetComponent<MeshFilter>();
                        if (mf == null || mf.sharedMesh == null) continue;
                        mesh = mf.sharedMesh;
                        m = r.transform.localToWorldMatrix;
                    }
                    else continue;

                    var go = new GameObject("KaihenKitIconPart") { hideFlags = HideFlags.HideAndDontSave, layer = Layer };
                    go.transform.position = m.GetColumn(3);
                    go.transform.rotation = m.rotation;
                    go.transform.localScale = m.lossyScale;
                    go.AddComponent<MeshFilter>().sharedMesh = mesh;
                    var mr = go.AddComponent<MeshRenderer>();
                    mr.sharedMaterials = r.sharedMaterials;
                    if (r.HasPropertyBlock()) // keep per-renderer overrides
                    {
                        var mpb = new MaterialPropertyBlock();
                        r.GetPropertyBlock(mpb);
                        mr.SetPropertyBlock(mpb);
                    }
                    mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    mr.receiveShadows = false;
                    mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                    mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
                    temps.Add(go);

                    var vs = mesh.vertices;
                    int step = Mathf.Max(1, vs.Length / 20000); // 大きいメッシュは間引いて範囲を測る
                    for (int i = 0; i < vs.Length; i += step) verts.Add(m.MultiplyPoint3x4(vs[i]));
                }
        }

        static Light MakeLight(out GameObject go)
        {
            go = new GameObject("KaihenKitIconLight") { hideFlags = HideFlags.HideAndDontSave };
            var light = go.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.0f;
            light.color = Color.white;
            light.shadows = LightShadows.None;
            light.cullingMask = 1 << Layer;
            return light;
        }

        /// <summary>
        /// 今の顔（AnimationMode などで表情を当てた状態）を正面から撮る。
        /// 目の位置から顔の範囲を決めて、平行投影・専用ライトで撮るので、暗くなったり髪や体に隠れたりしにくい。
        /// </summary>
        public static Texture2D CaptureFace(GameObject avatar, int size, Color background, float zoom = 1f, bool wholeHead = false)
        {
            var anim = avatar != null ? avatar.GetComponent<Animator>() : null;
            if (anim == null || !anim.isHuman) return null;
            var head = anim.GetBoneTransform(HumanBodyBones.Head);
            if (head == null) return null;
            var up = avatar.transform.up;
            var fwd = avatar.transform.forward;
            var eyeL = anim.GetBoneTransform(HumanBodyBones.LeftEye);
            var eyeR = anim.GetBoneTransform(HumanBodyBones.RightEye);
            var neck = anim.GetBoneTransform(HumanBodyBones.Neck);
            Vector3 center;
            float half;
            if (eyeL != null && eyeR != null && Vector3.Distance(eyeL.position, eyeR.position) > 0.005f)
            {
                float d = Vector3.Distance(eyeL.position, eyeR.position);
                center = (eyeL.position + eyeR.position) * 0.5f - up * d * 0.35f;
                half = d * 2.1f;
            }
            else
            {
                float len = neck != null ? Mathf.Max(0.05f, Vector3.Distance(head.position, neck.position)) : 0.09f;
                center = head.position + up * len * 0.9f;
                half = len * 1.5f;
            }

            if (wholeHead)
            {
                // 頭全体（髪型まで）が入るように、少し上・広めに
                center += up * half * 0.45f;
                half *= 1.65f;
            }
            half /= Mathf.Max(0.3f, zoom);

            var temps = new List<GameObject>();
            var meshes = new List<Mesh>();
            GameObject lightGo = null;
            try
            {
                // 頭に付いているもの（顔・髪・帽子・アクセ）と、頭の骨で動くメッシュを写す。
                // 範囲（Bounds）だけで選ぶと、Bounds がずれている髪が抜けてしまうため、骨のつながりで選ぶ
                bool NearHead(Renderer r)
                {
                    if (r.transform.IsChildOf(head)) return true;
                    if (r is SkinnedMeshRenderer smr)
                    {
                        if (smr.rootBone != null && smr.rootBone.IsChildOf(head)) return true;
                        var bones = smr.bones;
                        for (int i = 0; i < bones.Length; i++)
                            if (bones[i] != null && bones[i].IsChildOf(head)) return true;
                    }
                    return r.bounds.SqrDistance(center) < half * half * 16f;
                }
                var near = avatar.GetComponentsInChildren<Renderer>(false)
                    .Where(r => r.enabled && (r is SkinnedMeshRenderer || r is MeshRenderer))
                    .Where(NearHead).ToList();
                MakeTemps(near, temps, meshes, new List<Vector3>());
                if (temps.Count == 0) return null;
                var light = MakeLight(out lightGo);
                var rot = Quaternion.LookRotation(-fwd, up);
                light.transform.rotation = Quaternion.LookRotation(-fwd + rot * new Vector3(0.25f, -0.35f, 0f), up);

                var camGo = new GameObject("KaihenKitFaceCamera") { hideFlags = HideFlags.HideAndDontSave };
                var cam = camGo.AddComponent<Camera>();
                var rt = RenderTexture.GetTemporary(size * 2, size * 2, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                var prev = RenderTexture.active;
                try
                {
                    cam.enabled = false;
                    cam.orthographic = true;
                    cam.orthographicSize = half;
                    cam.cullingMask = 1 << Layer;
                    cam.clearFlags = CameraClearFlags.SolidColor;
                    cam.backgroundColor = background;
                    cam.allowHDR = false;
                    cam.allowMSAA = false;
                    // 顔の前 0.6m から。手前は前髪より前、奥は後頭部まで
                    cam.transform.position = center + fwd * 1.0f;
                    cam.transform.rotation = rot;
                    cam.nearClipPlane = 0.5f;          // 顔の 0.5m 手前より近い物（構えた手など）は写さない
                    cam.farClipPlane = 1.0f + 1.0f;    // 後ろ髪まで
                    cam.targetTexture = rt;
                    var big = Shot(cam, rt, size * 2, background);
                    var px = Downsample(big, size * 2);
                    var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
                    tex.SetPixels(px);
                    tex.Apply();
                    return tex;
                }
                finally
                {
                    cam.targetTexture = null;
                    RenderTexture.active = prev;
                    RenderTexture.ReleaseTemporary(rt);
                    UnityEngine.Object.DestroyImmediate(camGo);
                }
            }
            finally
            {
                foreach (var g in temps) UnityEngine.Object.DestroyImmediate(g);
                foreach (var m in meshes) UnityEngine.Object.DestroyImmediate(m);
                if (lightGo != null) UnityEngine.Object.DestroyImmediate(lightGo);
            }
        }

        /// <summary>dir 方向から平行投影で撮る。黒背景と白背景の差から透明度を出す</summary>
        static Color[] Render(List<Vector3> verts, Vector3 dir, Vector3 up, int size, float margin, Light light)
        {
            if (Mathf.Abs(Vector3.Dot(dir, up)) > 0.98f) up = Vector3.forward;
            var rot = Quaternion.LookRotation(-dir, up);
            var inv = Quaternion.Inverse(rot);
            Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
            foreach (var v in verts)
            {
                var p = inv * v;
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }
            var centerCam = (min + max) * 0.5f;
            float half = Mathf.Max(max.x - min.x, max.y - min.y, 0.01f) * 0.5f * (1f + margin * 2f);
            float depth = Mathf.Max(max.z - min.z, 0.01f);

            var camGo = new GameObject("KaihenKitIconCamera") { hideFlags = HideFlags.HideAndDontSave };
            var cam = camGo.AddComponent<Camera>();
            var rt = RenderTexture.GetTemporary(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            rt.antiAliasing = 1;
            var prev = RenderTexture.active;
            try
            {
                cam.enabled = false;
                cam.orthographic = true;
                cam.orthographicSize = half;
                cam.cullingMask = 1 << Layer;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.allowHDR = false;
                cam.allowMSAA = false;
                cam.transform.rotation = rot;
                cam.transform.position = rot * new Vector3(centerCam.x, centerCam.y, min.z - 1f);
                cam.nearClipPlane = 0.01f;
                cam.farClipPlane = depth + 2f;
                cam.targetTexture = rt;
                // 光は撮る方向の左上から当てる（光の向き＝進む方向）
                light.transform.rotation = Quaternion.LookRotation(-dir + rot * new Vector3(0.3f, -0.4f, 0f), up);

                var black = Shot(cam, rt, size, new Color(0, 0, 0, 1));
                var white = Shot(cam, rt, size, new Color(1, 1, 1, 1));
                var outPx = new Color[black.Length];
                for (int i = 0; i < black.Length; i++)
                {
                    var b = black[i];
                    var w = white[i];
                    float a = 1f - ((w.r - b.r) + (w.g - b.g) + (w.b - b.b)) / 3f;
                    a = Mathf.Clamp01(a);
                    outPx[i] = a > 0.002f
                        ? new Color(Mathf.Clamp01(b.r / a), Mathf.Clamp01(b.g / a), Mathf.Clamp01(b.b / a), a)
                        : new Color(0, 0, 0, 0);
                }
                return outPx;
            }
            finally
            {
                cam.targetTexture = null;
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.DestroyImmediate(camGo);
            }
        }

        static Color[] Shot(Camera cam, RenderTexture rt, int size, Color bg)
        {
            cam.backgroundColor = bg;
            // Scene lights with shadows make Unity render a depth texture for this camera too.
            // Shaders that read depth (Poiyomi contact shadows / depth rim) then paint the face black
            // in this setup, so keep the scene lights off the capture layer and give them a "far" depth.
            var lights = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None)
                .Where(l => (l.cullingMask & (1 << Layer)) != 0 && l.gameObject.name != "KaihenKitIconLight").ToList();
            var masks = lights.Select(l => l.cullingMask).ToList();
            try
            {
                foreach (var l in lights) l.cullingMask &= ~(1 << Layer);
                cam.depthTextureMode = DepthTextureMode.None;
                Shader.SetGlobalTexture("_CameraDepthTexture", Texture2D.blackTexture); // reversed-Z: 0 = far
                cam.Render();
            }
            finally
            {
                for (int i = 0; i < lights.Count; i++) if (lights[i] != null) lights[i].cullingMask = masks[i];
            }
            RenderTexture.active = rt;
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false, false);
            t.ReadPixels(new Rect(0, 0, size, size), 0, 0);
            t.Apply();
            var px = t.GetPixels();
            UnityEngine.Object.DestroyImmediate(t);
            return px;
        }

        static float Coverage(Color[] px)
        {
            if (px.Length == 0) return 0f;
            int n = 0;
            foreach (var c in px)
                if (c.a > 0.5f) n++;
            return n / (float)px.Length;
        }

        static Color[] Downsample(Color[] src, int srcSize)
        {
            int s = srcSize / 2;
            var dst = new Color[s * s];
            for (int y = 0; y < s; y++)
            for (int x = 0; x < s; x++)
            {
                // 透明度で重みを付けて平均（ふちが黒くにじまないように）
                float r = 0, g = 0, b = 0, a = 0;
                for (int dy = 0; dy < 2; dy++)
                for (int dx = 0; dx < 2; dx++)
                {
                    var c = src[(y * 2 + dy) * srcSize + x * 2 + dx];
                    r += c.r * c.a;
                    g += c.g * c.a;
                    b += c.b * c.a;
                    a += c.a;
                }
                dst[y * s + x] = a > 0 ? new Color(r / a, g / a, b / a, a / 4f) : new Color(0, 0, 0, 0);
            }
            return dst;
        }

        /// <summary>形のまわりに縁取りを付ける（画像の下に敷く）</summary>
        static Color[] AddOutline(Color[] px, int size, Color col, int radius)
        {
            var ring = new float[px.Length];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float m = 0f;
                for (int dy = -radius; dy <= radius; dy++)
                for (int dx = -radius; dx <= radius; dx++)
                {
                    if (dx * dx + dy * dy > radius * radius + radius) continue;
                    int xx = x + dx, yy = y + dy;
                    if (xx < 0 || yy < 0 || xx >= size || yy >= size) continue;
                    m = Mathf.Max(m, px[yy * size + xx].a);
                }
                ring[y * size + x] = m;
            }
            var outPx = new Color[px.Length];
            for (int i = 0; i < px.Length; i++)
            {
                var top = px[i];
                float ba = ring[i] * col.a;
                float a = top.a + ba * (1f - top.a);
                if (a <= 0f)
                {
                    outPx[i] = new Color(0, 0, 0, 0);
                    continue;
                }
                outPx[i] = new Color(
                    (top.r * top.a + col.r * ba * (1f - top.a)) / a,
                    (top.g * top.a + col.g * ba * (1f - top.a)) / a,
                    (top.b * top.a + col.b * ba * (1f - top.a)) / a,
                    a);
            }
            return outPx;
        }

        /// <summary>同じ名前のファイルがあれば上書き保存する（撮り直すたびに増えないように）</summary>
        public static string SaveOverwrite(Texture2D tex, string folder, string name)
        {
            KitUtil.EnsureFolder(folder);
            string path = folder + "/" + KitUtil.SafeFileName(name) + ".png";
            System.IO.File.WriteAllBytes(path, tex.EncodeToPNG());
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var imp = AssetImporter.GetAtPath(path) as TextureImporter;
            if (imp != null)
            {
                bool dirty = false;
                if (!imp.alphaIsTransparency) { imp.alphaIsTransparency = true; dirty = true; }
                if (imp.mipmapEnabled) { imp.mipmapEnabled = false; dirty = true; }
                if (imp.maxTextureSize != 256) { imp.maxTextureSize = 256; dirty = true; }
                if (imp.textureCompression != TextureImporterCompression.Compressed) { imp.textureCompression = TextureImporterCompression.Compressed; dirty = true; }
                if (dirty) imp.SaveAndReimport();
            }
            return path;
        }

        static readonly Regex s_numbered = new Regex(@"^(.+) \d+\.png$");

        /// <summary>
        /// 古い版が撮り直すたびに作っていた「名前 1.png」「名前 2.png」を片付ける。
        /// 同じフォルダに元の「名前.png」があり、開いているシーンにも、保存済みのシーン・Prefab・アセットにも
        /// 使われていない物だけを、OS のゴミ箱へ移す（戻せる）。戻り値は移した数。
        /// </summary>
        public static int TrashUnusedNumberedCopies(string folder)
        {
            if (string.IsNullOrEmpty(folder) || !AssetDatabase.IsValidFolder(folder)) return 0;
            var files = AssetDatabase.FindAssets("t:Texture2D", new[] { folder })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => p.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                            && System.IO.Path.GetDirectoryName(p).Replace('\\', '/') == folder)
                .ToList();
            var names = new HashSet<string>(files);
            var candidates = files.Where(p =>
            {
                var m = s_numbered.Match(System.IO.Path.GetFileName(p));
                return m.Success && names.Contains(folder + "/" + m.Groups[1].Value + ".png");
            }).ToList();
            if (candidates.Count == 0) return 0;

            var used = new HashSet<string>();
            // 開いているシーン（未保存の変更も含む）
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded) continue;
                var deps = EditorUtility.CollectDependencies(scene.GetRootGameObjects().Cast<UnityEngine.Object>().ToArray());
                foreach (var d in deps)
                {
                    if (d == null) continue;
                    var p = AssetDatabase.GetAssetPath(d);
                    if (!string.IsNullOrEmpty(p)) used.Add(p);
                }
            }
            // 保存済みのシーン・Prefab・アセット（メニューやコントローラー）
            var owners = AssetDatabase.GetAllAssetPaths()
                .Where(p => p.StartsWith("Assets/", StringComparison.Ordinal)
                            && (p.EndsWith(".unity") || p.EndsWith(".prefab") || p.EndsWith(".asset")
                                || p.EndsWith(".controller") || p.EndsWith(".anim")))
                .ToArray();
            if (owners.Length > 0)
                foreach (var d in AssetDatabase.GetDependencies(owners, false)) used.Add(d);

            int n = 0;
            foreach (var p in candidates)
                if (!used.Contains(p) && AssetDatabase.MoveAssetToTrash(p)) n++;
            return n;
        }
    }
}
#endif
