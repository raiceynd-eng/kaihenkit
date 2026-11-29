// 試着室：カタログの商品から「今のアバター用」の Prefab を探して、Modular Avatar で着せてみる
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KaihenKit.Catalog;
using KaihenKit.Core;
using nadena.dev.modular_avatar.core;
using nadena.dev.modular_avatar.core.editor;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.TryOn
{
    [InitializeOnLoad]
    static class TryOnHook
    {
        static TryOnHook()
        {
            CatalogHooks.ProductMenu += (menu, folder, label) =>
            {
                menu.AddItem(new GUIContent("👗 試着室で着せてみる"), false, () => TryOnWindow.Open(folder, label));
            };
        }
    }

    public class TryOnWindow : EditorWindow
    {
        class Candidate
        {
            public string path;
            public GameObject asset;
            public int score;
            public string reason;
            public bool isAvatar;
        }

        GameObject _avatar;
        string _folder;
        string _label;
        List<Candidate> _cands = new List<Candidate>();
        int _current = -1;
        GameObject _trial;
        bool _hideOthers = true;
        readonly List<GameObject> _hidden = new List<GameObject>();
        Vector2 _scroll;
        string _status = "";

        [MenuItem(KitUtil.MenuRoot + "試着室", priority = 20)]
        static void OpenMenu()
        {
            Open(null, null);
        }

        public static void Open(string folder, string label)
        {
            var w = GetWindow<TryOnWindow>();
            w.titleContent = new GUIContent("試着室");
            w.minSize = new Vector2(340, 300);
            if (w._avatar == null) w._avatar = KitUtil.GuessAvatar();
            if (!string.IsNullOrEmpty(folder))
            {
                w.Finish(false);
                w._folder = folder;
                w._label = label;
                w.Scan();
            }
        }

        void OnDestroy()
        {
            // 閉じたときに試着中のものが残っていたら聞く
            if (_trial == null) return;
            if (EditorUtility.DisplayDialog("試着室", "試着中の衣装があります。どうしますか？", "そのまま残す", "外す"))
                Finish(true);
            else
                Finish(false);
        }

        void Scan()
        {
            _cands.Clear();
            _current = -1;
            if (string.IsNullOrEmpty(_folder) || !AssetDatabase.IsValidFolder(_folder)) return;

            var keys = _avatar != null ? CatalogHooks.AvatarKeys(_avatar.name) : new List<string>();
            var guids = AssetDatabase.FindAssets("t:Prefab", new[] { _folder })
                .Concat(AssetDatabase.FindAssets("t:Model", new[] { _folder })).Distinct();
            foreach (var g in guids)
            {
                string p = AssetDatabase.GUIDToAssetPath(g);
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(p);
                if (go == null) continue;
                var c = new Candidate { path = p, asset = go };
                var why = new List<string>();
                if (KitUtil.HasAny(p, keys) && keys.Count > 0)
                {
                    c.score += 100;
                    why.Add("アバター名が一致");
                }
                if (p.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                {
                    c.score += 20;
                    why.Add("Prefab");
                }
                if (go.GetComponentInChildren<SkinnedMeshRenderer>(true) != null) c.score += 10;
                if (go.GetComponent("VRCAvatarDescriptor") != null)
                {
                    c.isAvatar = true;
                    c.score -= 60;
                    why.Add("アバター丸ごと（衣装単体ではない）");
                }
                if (go.GetComponentInChildren<ModularAvatarMergeArmature>(true) != null)
                {
                    c.score += 15;
                    why.Add("MA設定済み");
                }
                if (KitUtil.HasAny(Path.GetFileName(p), new[] { "sample", "サンプル", "preview", "ポーズ", "pose" })) c.score -= 20;
                c.reason = string.Join("・", why.ToArray());
                _cands.Add(c);
            }
            _cands = _cands.OrderByDescending(c => c.score).ThenBy(c => c.path.Length).ToList();
            _status = _cands.Count == 0 ? "この商品には Prefab / モデルがありません" : "";
        }

        void Wear(int index)
        {
            if (_avatar == null)
            {
                _status = "先にアバターを指定してください";
                return;
            }
            if (index < 0 || index >= _cands.Count) return;
            RemoveTrial();

            var c = _cands[index];
            var go = (GameObject)PrefabUtility.InstantiatePrefab(c.asset, _avatar.transform);
            if (go == null) go = (GameObject)Instantiate(c.asset, _avatar.transform);
            Undo.RegisterCreatedObjectUndo(go, "試着");

            if (_hideOthers) HideOthers(go);

            try
            {
                if (go.GetComponentInChildren<ModularAvatarMergeArmature>(true) == null)
                    SetupOutfit.SetupOutfitUI(go);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[試着室] Setup Outfit に失敗: " + ex.Message);
            }

            _trial = go;
            _current = index;
            Selection.activeGameObject = go;
            _status = "試着中: " + go.name;
            SceneView.lastActiveSceneView?.FrameSelected();
        }

        void HideOthers(GameObject keep)
        {
            RestoreHidden();
            foreach (Transform t in _avatar.transform)
            {
                if (t.gameObject == keep || !t.gameObject.activeSelf) continue;
                if (t.GetComponentInChildren<ModularAvatarMergeArmature>(true) == null) continue;
                Undo.RecordObject(t.gameObject, "試着");
                t.gameObject.SetActive(false);
                _hidden.Add(t.gameObject);
            }
        }

        void RestoreHidden()
        {
            foreach (var g in _hidden)
            {
                if (g == null) continue;
                Undo.RecordObject(g, "試着");
                g.SetActive(true);
            }
            _hidden.Clear();
        }

        void RemoveTrial()
        {
            if (_trial != null) Undo.DestroyObjectImmediate(_trial);
            _trial = null;
        }

        /// <summary>keep = true なら着たまま確定、false なら外して元に戻す</summary>
        void Finish(bool keep)
        {
            if (!keep) RemoveTrial();
            RestoreHidden();
            if (keep && _trial != null)
            {
                Selection.activeGameObject = _trial;
                _status = "確定しました: " + _trial.name;
            }
            _trial = null;
            _current = -1;
        }

        void OnGUI()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUI.BeginChangeCheck();
                _avatar = (GameObject)EditorGUILayout.ObjectField("アバター", _avatar, typeof(GameObject), true);
                if (EditorGUI.EndChangeCheck())
                {
                    if (_avatar != null) _avatar = KitUtil.FindAvatarRoot(_avatar);
                    Scan();
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label("商品", GUILayout.Width(EditorGUIUtility.labelWidth - 4));
                    var folderObj = string.IsNullOrEmpty(_folder) ? null : AssetDatabase.LoadAssetAtPath<DefaultAsset>(_folder);
                    EditorGUI.BeginChangeCheck();
                    var nf = (DefaultAsset)EditorGUILayout.ObjectField(folderObj, typeof(DefaultAsset), false);
                    if (EditorGUI.EndChangeCheck() && nf != null)
                    {
                        string p = AssetDatabase.GetAssetPath(nf);
                        if (AssetDatabase.IsValidFolder(p))
                        {
                            Finish(false);
                            _folder = p;
                            _label = nf.name;
                            Scan();
                        }
                    }
                }
                _hideOthers = EditorGUILayout.ToggleLeft("試着中は、ほかの衣装を一時的に隠す", _hideOthers);
            }

            if (string.IsNullOrEmpty(_folder))
            {
                EditorGUILayout.HelpBox("アセットカタログで商品カードを右クリック →「試着室で着せてみる」か、\n上の「商品」に商品フォルダをドラッグしてください。", MessageType.Info);
                return;
            }

            GUILayout.Label((_label ?? Path.GetFileName(_folder)) + "　候補 " + _cands.Count + " 個（おすすめ順）", EditorStyles.boldLabel);
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            for (int i = 0; i < _cands.Count; i++)
            {
                var c = _cands[i];
                var r = EditorGUILayout.BeginHorizontal(EditorStyles.helpBox, GUILayout.Height(52));
                if (i == _current) EditorGUI.DrawRect(r, new Color(0.3f, 0.6f, 1f, 0.25f));
                var tex = AssetPreview.GetAssetPreview(c.asset) ?? AssetPreview.GetMiniThumbnail(c.asset);
                GUILayout.Label(tex, GUILayout.Width(48), GUILayout.Height(48));
                using (new EditorGUILayout.VerticalScope())
                {
                    GUILayout.Label((i == 0 && c.score >= 100 ? "★ " : "") + c.asset.name, EditorStyles.boldLabel);
                    GUILayout.Label(c.path.Substring(_folder.Length).TrimStart('/'), EditorStyles.miniLabel);
                    if (!string.IsNullOrEmpty(c.reason)) GUILayout.Label(c.reason, EditorStyles.miniLabel);
                }
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(c.isAvatar))
                {
                    if (GUILayout.Button(i == _current ? "着ています" : "着せる", GUILayout.Width(72), GUILayout.Height(40)))
                        Wear(i);
                }
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();
            if (AssetPreview.IsLoadingAssetPreviews()) Repaint();

            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(_cands.Count == 0))
                {
                    if (GUILayout.Button("次の候補", GUILayout.Height(30)))
                        Wear((_current + 1) % Mathf.Max(1, _cands.Count));
                }
                using (new EditorGUI.DisabledScope(_trial == null))
                {
                    if (GUILayout.Button("これに決める", GUILayout.Height(30)))
                    {
                        Finish(true);
                        if (EditorUtility.DisplayDialog("試着室", "衣装セットアップ（トグル作成など）を開きますか？", "開く", "あとで"))
                            EditorApplication.ExecuteMenuItem(KitUtil.MenuRoot + "衣装セットアップ");
                    }
                    if (GUILayout.Button("外す", GUILayout.Height(30), GUILayout.Width(60))) Finish(false);
                }
            }
            if (!string.IsNullOrEmpty(_status)) EditorGUILayout.HelpBox(_status, MessageType.None);
        }
    }
}
#endif
