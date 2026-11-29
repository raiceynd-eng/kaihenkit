// バウンズ・明るさ統一：角度によってメッシュが消える／パーツごとに明るさが違う、を MA Mesh Settings でまとめて直す
#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using KaihenKit.Core;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.Body
{
    public class BoundsWindow : EditorWindow
    {
        class Row
        {
            public Renderer r;
            public string problem;
        }

        GameObject _avatar;
        List<Row> _rows = new List<Row>();
        List<ModularAvatarMeshSettings> _overrides = new List<ModularAvatarMeshSettings>();
        Vector2 _scroll;
        float _margin = 0.15f;
        int _anchorBone = 1;
        static readonly string[] AnchorNames = { "Hips（腰）", "Chest（胸）", "Head（頭）" };

        [MenuItem(KitUtil.MenuRoot + "バウンズ・明るさ統一", priority = 70)]
        static void Open()
        {
            var w = GetWindow<BoundsWindow>();
            w.titleContent = new GUIContent("バウンズ・明るさ");
            w.minSize = new Vector2(360, 300);
            if (w._avatar == null) w._avatar = KitUtil.GuessAvatar();
            w.Scan();
        }

        Animator Anim
        {
            get { return _avatar != null ? _avatar.GetComponent<Animator>() : null; }
        }

        Transform Bone(HumanBodyBones b)
        {
            var a = Anim;
            return a != null && a.isHuman ? a.GetBoneTransform(b) : null;
        }

        Transform AnchorTarget()
        {
            switch (_anchorBone)
            {
                case 0: return Bone(HumanBodyBones.Hips);
                case 2: return Bone(HumanBodyBones.Head);
            }
            return Bone(HumanBodyBones.Chest) ?? Bone(HumanBodyBones.Hips);
        }

        void Scan()
        {
            _rows.Clear();
            _overrides.Clear();
            if (_avatar == null) return;
            var root = _avatar.GetComponent<ModularAvatarMeshSettings>();
            foreach (var ms in _avatar.GetComponentsInChildren<ModularAvatarMeshSettings>(true))
                if (ms != root && (ms.InheritBounds != ModularAvatarMeshSettings.InheritMode.Inherit ||
                                   ms.InheritProbeAnchor != ModularAvatarMeshSettings.InheritMode.Inherit))
                    _overrides.Add(ms);

            var hips = Bone(HumanBodyBones.Hips);
            var anchors = new HashSet<Transform>();
            foreach (var r in _avatar.GetComponentsInChildren<Renderer>(true))
            {
                if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
                var probs = new List<string>();
                if (r is SkinnedMeshRenderer smr)
                {
                    var e = smr.localBounds.extents;
                    if (smr.rootBone == null) probs.Add("ルートボーンなし");
                    else if (hips != null && smr.rootBone != hips) probs.Add("ルートボーンが " + smr.rootBone.name);
                    if (Mathf.Min(e.x, Mathf.Min(e.y, e.z)) < 0.03f) probs.Add("バウンズが小さい");
                }
                if (r.probeAnchor == null) probs.Add("アンカーなし");
                anchors.Add(r.probeAnchor);
                _rows.Add(new Row { r = r, problem = string.Join("・", probs.ToArray()) });
            }
        }

        void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                _avatar = (GameObject)EditorGUILayout.ObjectField("アバター", _avatar, typeof(GameObject), true);
                if (EditorGUI.EndChangeCheck()) { if (_avatar != null) _avatar = KitUtil.FindAvatarRoot(_avatar); Scan(); }
                if (GUILayout.Button("再チェック", GUILayout.Width(70))) Scan();
            }

            EditorGUILayout.HelpBox(
                "【なぜズレるの？】\n" +
                "・メッシュの「バウンズ」は、Unity が「このメッシュはこの箱の中にある」とみなす範囲です。箱が画面外になると描画を省きます。\n" +
                "・箱はモデル読み込み時に1回決まるだけなので、髪の位置を動かす・Scale Adjuster で体型を変える・揺れ物で大きく動く、" +
                "などで実際のメッシュが箱からはみ出すと、角度によってメッシュが消えたりチラついたりします。\n" +
                "・パーツごとに「アンカー（明るさを決める基準点）」がバラバラだと、同じ場所でも服と体で明るさが違って見えます。\n" +
                "【直し方】アバターに MA Mesh Settings を付けて、全メッシュのバウンズとアンカーを1つにそろえます（非破壊）。",
                MessageType.None);

            if (_avatar == null) { EditorGUILayout.HelpBox("アバターを指定してください。", MessageType.Info); return; }

            int bad = _rows.Count(r => r.problem.Length > 0);
            var anchorSet = new HashSet<Transform>(_rows.Select(r => r.r != null ? r.r.probeAnchor : null));
            GUILayout.Label("メッシュ " + _rows.Count + " 個 ／ 気になる点あり " + bad + " 個 ／ アンカーの種類 " + anchorSet.Count, EditorStyles.boldLabel);
            if (_overrides.Count > 0)
            {
                EditorGUILayout.HelpBox("衣装側にも独自の Mesh Settings が " + _overrides.Count + " 個あります（アバターの設定より優先されます）。\n" +
                                        "下の「衣装側の設定も Inherit にそろえる」にチェックすると、まとめてそろえます。", MessageType.Warning);
            }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                _anchorBone = EditorGUILayout.Popup("明るさの基準（アンカー）", _anchorBone, AnchorNames);
                _margin = EditorGUILayout.Slider("バウンズの余裕", _margin, 0f, 0.5f);
                _fixOverrides = EditorGUILayout.ToggleLeft("衣装側の設定も Inherit にそろえる", _fixOverrides);
                if (GUILayout.Button("MA Mesh Settings でまとめて統一する", GUILayout.Height(30))) Apply();
            }

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            int i = 0;
            foreach (var row in _rows.OrderByDescending(r => r.problem.Length))
            {
                if (row.r == null) continue;
                var rect = EditorGUILayout.BeginHorizontal();
                if (i++ % 2 == 0) EditorGUI.DrawRect(rect, new Color(0, 0, 0, 0.06f));
                if (GUILayout.Button(row.r.name, EditorStyles.label, GUILayout.Width(180))) { Selection.activeObject = row.r; EditorGUIUtility.PingObject(row.r); }
                GUILayout.Label(row.problem.Length > 0 ? row.problem : "OK", EditorStyles.miniLabel);
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();
        }

        bool _fixOverrides = true;

        void Apply()
        {
            var hips = Bone(HumanBodyBones.Hips);
            if (hips == null)
            {
                EditorUtility.DisplayDialog("バウンズ", "ヒューマノイドの Hips ボーンが見つかりません。", "OK");
                return;
            }

            // 全メッシュの今の範囲を合わせた箱を、Hips から見た座標で作る
            var renderers = _rows.Select(r => r.r).Where(r => r != null && r.gameObject.activeInHierarchy).ToList();
            if (renderers.Count == 0) renderers = _rows.Select(r => r.r).Where(r => r != null).ToList();
            var world = renderers[0].bounds;
            foreach (var r in renderers) world.Encapsulate(r.bounds);
            var corners = new List<Vector3>();
            for (int x = -1; x <= 1; x += 2)
            for (int y = -1; y <= 1; y += 2)
            for (int z = -1; z <= 1; z += 2)
                corners.Add(hips.InverseTransformPoint(world.center + Vector3.Scale(world.extents, new Vector3(x, y, z))));
            var local = new Bounds(corners[0], Vector3.zero);
            foreach (var c in corners) local.Encapsulate(c);
            local.extents *= 1f + _margin;

            var ms = _avatar.GetComponent<ModularAvatarMeshSettings>();
            if (ms == null) ms = Undo.AddComponent<ModularAvatarMeshSettings>(_avatar);
            Undo.RecordObject(ms, "バウンズ統一");
            ms.InheritBounds = ModularAvatarMeshSettings.InheritMode.Set;
            ms.InheritProbeAnchor = ModularAvatarMeshSettings.InheritMode.Set;
            var rootRef = new AvatarObjectReference();
            rootRef.Set(hips.gameObject);
            ms.RootBone = rootRef;
            ms.Bounds = local;
            var anchorRef = new AvatarObjectReference();
            anchorRef.Set((AnchorTarget() ?? hips).gameObject);
            ms.ProbeAnchor = anchorRef;
            EditorUtility.SetDirty(ms);

            int fixedCount = 0;
            if (_fixOverrides)
            {
                foreach (var o in _overrides)
                {
                    if (o == null) continue;
                    Undo.RecordObject(o, "バウンズ統一");
                    o.InheritBounds = ModularAvatarMeshSettings.InheritMode.Inherit;
                    o.InheritProbeAnchor = ModularAvatarMeshSettings.InheritMode.Inherit;
                    EditorUtility.SetDirty(o);
                    fixedCount++;
                }
            }
            Scan();
            ShowNotification(new GUIContent("統一しました" + (fixedCount > 0 ? "（衣装側 " + fixedCount + " 個もそろえました）" : "")));
            Selection.activeObject = ms;
        }
    }
}
#endif
