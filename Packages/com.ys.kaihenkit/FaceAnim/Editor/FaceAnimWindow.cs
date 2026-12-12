// 表情メニュー作成：アニメーションを入れていくだけで、ジェスチャー表情・メニューの表情選択・表情パターン切り替えを作る
// 作った物は MA（Merge Animator / Parameters / Menu）で入るので、元の FX やメニューは変えない（非破壊）。
#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using KaihenKit.Core;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.FaceAnim
{
    public partial class FaceAnimWindow : EditorWindow
    {
        const string RootName = "表情アニメーター"; // object name in scenes: keep, or existing setups are not found
        static readonly string[] Tabs = { "✋ ジェスチャー", "📋 メニューで選ぶ表情", "😑 まばたき", "👄 口パク", "⚙ 設定" };

        GameObject _avatar;
        KaihenFaceSetup _setup;
        int _tab, _pat;
        Vector2 _scroll;
        string _status = "";
        MessageType _statusType = MessageType.Info;
        AnimationClip _previewing;

        [MenuItem(KitUtil.MenuRoot + "表情改変/表情メニュー作成", priority = 31)]
        public static void Open()
        {
            var w = GetWindow<FaceAnimWindow>();
            w.titleContent = new GUIContent("表情メニュー作成");
            w.minSize = new Vector2(420, 420);
            if (w._avatar == null) w.SetAvatar(KitUtil.GuessAvatar());
        }

        void OnEnable() => KitPreview.EndAll += StopPreview;

        void OnDisable()
        {
            KitPreview.EndAll -= StopPreview;
            StopPreview();
            ClearBlinkThumbs();
            ClearLipThumbs();
        }

        void SetAvatar(GameObject a)
        {
            StopPreview();
            ClearBlinkThumbs();
            ClearLipThumbs();
            _snapFor = null;
            _avatar = a != null ? KitUtil.FindAvatarRoot(a) ?? a : null;
            _setup = null;
            if (_avatar == null) return;
            var t = _avatar.transform.Find(RootName);
            if (t != null) _setup = t.GetComponent<KaihenFaceSetup>();
        }

        KaihenFaceSetup EnsureSetup()
        {
            if (_setup != null) return _setup;
            var go = new GameObject(RootName);
            Undo.RegisterCreatedObjectUndo(go, "表情メニュー作成");
            go.transform.SetParent(_avatar.transform, false);
            _setup = Undo.AddComponent<KaihenFaceSetup>(go);
            return _setup;
        }

        // ───── プレビュー（シーンの顔を一時的にその表情にする。やめると元に戻る） ─────
        void Preview(AnimationClip clip)
        {
            if (clip == null || _avatar == null) return;
            if (_previewing == clip)
            {
                StopPreview();
                return;
            }
            if (!FacePose.Apply(_avatar, clip))
            {
                ShowNotification(new GUIContent("Animation ウィンドウのプレビュー中は使えません"));
                return;
            }
            _previewing = clip;
            _previewLip = -1;
        }

        void StopPreview()
        {
            if (_previewing != null) FacePose.Stop();
            _previewing = null;
            _previewBlink = false;
            _previewLip = -1;
        }

        bool ClipField(string label, ref AnimationClip clip, float labelW = 120f)
        {
            bool changed = false;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (label != null) GUILayout.Label(label, GUILayout.Width(labelW));
                EditorGUI.BeginChangeCheck();
                var c = (AnimationClip)EditorGUILayout.ObjectField(clip, typeof(AnimationClip), false);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(_setup, "表情メニュー作成");
                    clip = c;
                    EditorUtility.SetDirty(_setup);
                    changed = true;
                }
                using (new EditorGUI.DisabledScope(clip == null))
                {
                    bool on = clip != null && _previewing == clip;
                    if (GUILayout.Button(new GUIContent(on ? "■" : "▶", on ? "見るのをやめる" : "シーンの顔で見てみる"), EditorStyles.miniButton, GUILayout.Width(22)))
                        Preview(clip);
                }
            }
            return changed;
        }

        /// <summary>
        /// The descriptor's lip sync / eyelid mesh is EditorOnly (a chimera that hid the old face): it is gone after upload,
        /// so lip sync and blink stop. Offer to point both at the face mesh that stays
        /// </summary>
        void DrawEditorOnlyFace()
        {
            var d = _avatar.GetComponent<VRC.SDK3.Avatars.Components.VRCAvatarDescriptor>();
            if (d == null) return;
            var el = d.customEyeLookSettings;
            bool vis = d.VisemeSkinnedMesh != null && KitUtil.IsEditorOnly(d.VisemeSkinnedMesh.transform);
            bool lid = el.eyelidsSkinnedMesh != null && KitUtil.IsEditorOnly(el.eyelidsSkinnedMesh.transform);
            if (!vis && !lid) return;
            var face = KitUtil.FindFaceMesh(_avatar);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.HelpBox("Descriptor の" + (vis ? "口パク" : "") + (vis && lid ? "・" : "") + (lid ? "まぶた" : "") +
                    "が、EditorOnly の（アップロードで消える）メッシュを使っています。このままだとゲームで口パク・まばたきが動きません。" +
                    (face != null ? "\n→ 顔のメッシュ「" + AnimationUtility.CalculateTransformPath(face.transform, _avatar.transform) + "」に付け替えられます。" : ""), MessageType.Warning);
                if (face != null && face.sharedMesh != null && GUILayout.Button("付け替える", GUILayout.Width(80), GUILayout.Height(38)))
                {
                    Undo.RecordObject(d, "顔のメッシュを付け替え");
                    if (vis) d.VisemeSkinnedMesh = face;
                    if (lid)
                    {
                        var old = el.eyelidsSkinnedMesh.sharedMesh;
                        var arr = el.eyelidsBlendshapes != null ? (int[])el.eyelidsBlendshapes.Clone() : new int[0];
                        for (int i = 0; i < arr.Length; i++)
                            arr[i] = old != null && arr[i] >= 0 && arr[i] < old.blendShapeCount ? face.sharedMesh.GetBlendShapeIndex(old.GetBlendShapeName(arr[i])) : -1;
                        el.eyelidsSkinnedMesh = face;
                        el.eyelidsBlendshapes = arr;
                        d.customEyeLookSettings = el;
                    }
                    EditorUtility.SetDirty(d);
                    ClearBlinkThumbs();
                    ClearLipThumbs();
                }
            }
        }

        void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                var a = (GameObject)EditorGUILayout.ObjectField("アバター", _avatar, typeof(GameObject), true);
                if (EditorGUI.EndChangeCheck()) SetAvatar(a);
            }
            if (_avatar == null)
            {
                EditorGUILayout.HelpBox("アバターを選んでください。", MessageType.Info);
                return;
            }
            DrawEditorOnlyFace();
            if (_setup == null)
            {
                EditorGUILayout.HelpBox(
                    "表情のアニメーションを入れていくだけで、次の物を作ります。\n" +
                    "・手のジェスチャーで変わる表情（左右別々・両手の組み合わせ・Fist の握り具合）\n" +
                    "・メニューから選んで固定する表情\n" +
                    "・表情パターンの切り替え（例: 通常／照れ／怒り で、同じジェスチャーでも別の顔）\n" +
                    "・表情が切り替わるときのなめらかな遷移\n\n" +
                    "作った物は Modular Avatar で入るので、元の FX やメニューは書き換えません。", MessageType.Info);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("新しく作る", GUILayout.Height(28))) EnsureSetup();
                    if (GUILayout.Button(new GUIContent("今の FX から読み込んで作る", "アバターの FX にある手の表情を読み取って入れます"), GUILayout.Height(28)))
                    {
                        var s = EnsureSetup();
                        int n = FaceAnimBuilder.LoadFromFx(_avatar, s.patterns[0], out var sep);
                        s.separateHands = sep;
                        _status = n > 0 ? $"FX から表情を {n} 個読み込みました。足りない所を入れて「作成」を押してください。" : "FX から表情を読み取れませんでした。手で入れてください。";
                        _statusType = n > 0 ? MessageType.Info : MessageType.Warning;
                    }
                }
                return;
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                _tab = GUILayout.Toolbar(_tab, Tabs, GUILayout.Height(24));
                if (GUILayout.Button(new GUIContent("👀 フェイスビューアー", "表情アニメーションを顔のサムネで一覧。そこから欄へドラッグして入れられます"), GUILayout.Width(120), GUILayout.Height(24)))
                    EditorApplication.ExecuteMenuItem(KitUtil.MenuRoot + "表情改変/フェイスビューアー");
            }
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            switch (_tab)
            {
                case 0: DrawGesture(); break;
                case 1: DrawMenuFaces(); break;
                case 2: DrawBlink(); break;
                case 3: DrawLip(); break;
                case 4: DrawSettings(); break;
            }
            EditorGUILayout.EndScrollView();

            if (!string.IsNullOrEmpty(_status)) EditorGUILayout.HelpBox(_status, _statusType);
            DrawFooter();
        }

        // ───── ジェスチャー ─────
        void DrawGesture()
        {
            var s = _setup;
            // パターンのタブ
            using (new EditorGUILayout.HorizontalScope())
            {
                _pat = Mathf.Clamp(_pat, 0, s.patterns.Count - 1);
                _pat = GUILayout.Toolbar(_pat, s.patterns.Select((p, i) => (i + 1) + ". " + p.name).ToArray(), EditorStyles.miniButton);
                using (new EditorGUI.DisabledScope(s.patterns.Count >= 8))
                    if (GUILayout.Button(new GUIContent("＋", "表情パターンを追加（今のパターンをコピー）"), EditorStyles.miniButton, GUILayout.Width(24)))
                    {
                        Undo.RecordObject(s, "パターン追加");
                        var src = s.patterns[_pat];
                        s.patterns.Add(new KaihenFaceSetup.Pattern
                        {
                            name = "パターン" + (s.patterns.Count + 1), idle = src.idle,
                            left = (AnimationClip[])src.left.Clone(), right = (AnimationClip[])src.right.Clone(),
                            combos = src.combos.Select(c => new KaihenFaceSetup.Combo { left = c.left, right = c.right, clip = c.clip }).ToList(),
                        });
                        _pat = s.patterns.Count - 1;
                        EditorUtility.SetDirty(s);
                    }
                using (new EditorGUI.DisabledScope(s.patterns.Count <= 1))
                    if (GUILayout.Button(new GUIContent("－", "このパターンを消す"), EditorStyles.miniButton, GUILayout.Width(24)) &&
                        EditorUtility.DisplayDialog("パターンを消す", $"「{s.patterns[_pat].name}」を消しますか？", "消す", "やめる"))
                    {
                        Undo.RecordObject(s, "パターン削除");
                        s.patterns.RemoveAt(_pat);
                        _pat = Mathf.Max(0, _pat - 1);
                        EditorUtility.SetDirty(s);
                        GUIUtility.ExitGUI();
                    }
            }
            var p = s.patterns[_pat];
            if (s.patterns.Count > 1)
                GUILayout.Label("パターンはメニューの「パターン」で切り替えます。同じジェスチャーでも、パターンごとに別の表情にできます。", EditorStyles.wordWrappedMiniLabel);

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                var name = EditorGUILayout.TextField("パターン名", p.name);
                var icon = (Texture2D)EditorGUILayout.ObjectField(p.icon, typeof(Texture2D), false, GUILayout.Width(40), GUILayout.Height(40));
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(s, "表情メニュー作成");
                    p.name = name;
                    p.icon = icon;
                    EditorUtility.SetDirty(s);
                }
            }

            ClipField("いつもの顔（手が何もしていない時）", ref p.idle, 200f);
            GUILayout.Space(4);

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("手のジェスチャー", EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                EditorGUI.BeginChangeCheck();
                bool sep = GUILayout.Toggle(s.separateHands, "左右で別の表情にする", EditorStyles.miniButton);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(s, "表情メニュー作成");
                    s.separateHands = sep;
                    if (sep)
                        foreach (var pp in s.patterns)
                            for (int g = 1; g <= 7; g++)
                                if (pp.left[g] == null) pp.left[g] = pp.right[g];
                    EditorUtility.SetDirty(s);
                }
            }
            if (p.left == null || p.left.Length < 8) p.left = new AnimationClip[8];
            if (p.right == null || p.right.Length < 8) p.right = new AnimationClip[8];

            if (s.separateHands)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label("", GUILayout.Width(120));
                    GUILayout.Label("左手", EditorStyles.centeredGreyMiniLabel);
                    GUILayout.Label("右手", EditorStyles.centeredGreyMiniLabel);
                }
                for (int g = 1; g <= 7; g++)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Label(FaceAnimBuilder.GestureNames[g], GUILayout.Width(120));
                        ClipField(null, ref p.left[g]);
                        ClipField(null, ref p.right[g]);
                    }
                }
            }
            else
            {
                for (int g = 1; g <= 7; g++) ClipField(FaceAnimBuilder.GestureNames[g], ref p.right[g]);
            }
            GUILayout.Label("空のところは、もう片方の手の表情（どちらも空ならいつもの顔）になります。", EditorStyles.wordWrappedMiniLabel);

            // 両手で違うジェスチャーをしたとき
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                GUILayout.Label("両手で違うジェスチャーをしたとき（組み合わせが無い場合）", EditorStyles.miniBoldLabel);
                EditorGUI.BeginChangeCheck();
                int pr = GUILayout.Toolbar(s.handPriority, new[] { "右手の表情を優先", "左手の表情を優先" });
                bool pm = EditorGUILayout.ToggleLeft(new GUIContent("ゲーム内のメニューでも切り替えられるようにする", "メニューに「左手を優先」が増えます（ON で左手優先、OFF で右手優先）。ここで選んだ方が最初の状態になります"), s.priorityMenu);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(s, "表情メニュー作成");
                    s.handPriority = pr;
                    s.priorityMenu = pm;
                    EditorUtility.SetDirty(s);
                }
            }

            // 両手の組み合わせ
            GUILayout.Space(6);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label("両手の組み合わせ（あれば優先）", EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("＋ 追加", EditorStyles.miniButton, GUILayout.Width(60)))
                {
                    Undo.RecordObject(s, "組み合わせ追加");
                    p.combos.Add(new KaihenFaceSetup.Combo());
                    EditorUtility.SetDirty(s);
                }
            }
            var names = FaceAnimBuilder.GestureNames.Skip(1).ToArray();
            for (int i = 0; i < p.combos.Count; i++)
            {
                var c = p.combos[i];
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUI.BeginChangeCheck();
                    GUILayout.Label("左", GUILayout.Width(14));
                    int l = EditorGUILayout.Popup(c.left - 1, names, GUILayout.Width(110)) + 1;
                    GUILayout.Label("右", GUILayout.Width(14));
                    int r = EditorGUILayout.Popup(c.right - 1, names, GUILayout.Width(110)) + 1;
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(s, "表情メニュー作成");
                        c.left = l;
                        c.right = r;
                        EditorUtility.SetDirty(s);
                    }
                    ClipField(null, ref c.clip);
                    if (GUILayout.Button("×", EditorStyles.miniButton, GUILayout.Width(20)))
                    {
                        Undo.RecordObject(s, "組み合わせ削除");
                        p.combos.RemoveAt(i);
                        EditorUtility.SetDirty(s);
                        GUIUtility.ExitGUI();
                    }
                }
            }
            var dup = p.combos.GroupBy(c => (c.left, c.right)).Where(g => g.Count() > 1).ToList();
            if (dup.Count > 0) EditorGUILayout.HelpBox("同じ組み合わせが2つあります。上のほうが使われます。", MessageType.Warning);
        }

        // ───── メニューで選ぶ表情 ─────
        void DrawMenuFaces()
        {
            var s = _setup;
            EditorGUILayout.HelpBox("メニューの「表情を選ぶ」から選ぶと、手の形に関係なくその表情で固定されます。もう一度押すと、ジェスチャーの表情に戻ります。", MessageType.None);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("＋ 表情を追加"))
                {
                    Undo.RecordObject(s, "表情追加");
                    s.menuFaces.Add(new KaihenFaceSetup.MenuFace { name = "表情" + (s.menuFaces.Count + 1) });
                    EditorUtility.SetDirty(s);
                }
                if (GUILayout.Button(new GUIContent("ジェスチャーの表情を全部入れる", "ジェスチャーに入れた表情を、メニューからも選べるようにします")))
                {
                    Undo.RecordObject(s, "表情追加");
                    foreach (var c in FaceAnimBuilder.AllClips(s).ToList())
                        if (s.menuFaces.All(m => m.clip != c))
                            s.menuFaces.Add(new KaihenFaceSetup.MenuFace { name = c.name, clip = c });
                    EditorUtility.SetDirty(s);
                }
            }
            GUILayout.Label("アニメーションを下の枠にまとめてドラッグしても追加できます。", EditorStyles.miniLabel);
            var drop = GUILayoutUtility.GetRect(0, 28, GUILayout.ExpandWidth(true));
            GUI.Box(drop, "ここにアニメーションをドロップ", EditorStyles.helpBox);
            var ev = Event.current;
            if ((ev.type == EventType.DragUpdated || ev.type == EventType.DragPerform) && drop.Contains(ev.mousePosition))
            {
                DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
                if (ev.type == EventType.DragPerform)
                {
                    DragAndDrop.AcceptDrag();
                    Undo.RecordObject(s, "表情追加");
                    foreach (var c in DragAndDrop.objectReferences.OfType<AnimationClip>())
                        s.menuFaces.Add(new KaihenFaceSetup.MenuFace { name = c.name, clip = c });
                    EditorUtility.SetDirty(s);
                }
                ev.Use();
            }

            for (int i = 0; i < s.menuFaces.Count; i++)
            {
                var m = s.menuFaces[i];
                using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    EditorGUI.BeginChangeCheck();
                    var icon = (Texture2D)EditorGUILayout.ObjectField(m.icon, typeof(Texture2D), false, GUILayout.Width(40), GUILayout.Height(40));
                    using (new EditorGUILayout.VerticalScope())
                    {
                        var name = EditorGUILayout.TextField(m.name);
                        if (EditorGUI.EndChangeCheck())
                        {
                            Undo.RecordObject(s, "表情メニュー作成");
                            m.name = name;
                            m.icon = icon;
                            EditorUtility.SetDirty(s);
                        }
                        ClipField(null, ref m.clip);
                    }
                    using (new EditorGUILayout.VerticalScope(GUILayout.Width(22)))
                    {
                        using (new EditorGUI.DisabledScope(i == 0))
                            if (GUILayout.Button("↑", EditorStyles.miniButton)) Swap(i, i - 1);
                        if (GUILayout.Button("×", EditorStyles.miniButton))
                        {
                            Undo.RecordObject(s, "表情削除");
                            s.menuFaces.RemoveAt(i);
                            EditorUtility.SetDirty(s);
                            GUIUtility.ExitGUI();
                        }
                    }
                }
            }
        }

        void Swap(int a, int b)
        {
            Undo.RecordObject(_setup, "並べ替え");
            var t = _setup.menuFaces[a];
            _setup.menuFaces[a] = _setup.menuFaces[b];
            _setup.menuFaces[b] = t;
            EditorUtility.SetDirty(_setup);
        }

        // ───── 設定 ─────
        void DrawSettings()
        {
            var s = _setup;
            EditorGUI.BeginChangeCheck();
            float tr = EditorGUILayout.Slider(new GUIContent("表情の切り替わり（秒）", "0 だとパッと切り替わります。0.1〜0.2 くらいがなめらかです"), s.transition, 0f, 1f);
            bool fw = EditorGUILayout.Toggle(new GUIContent("Fist は握り具合で強さを変える", "トリガーを握るほど表情が強くなり、半分くらいで全部出ます。OFF にすると、握った瞬間から全部出ます"), s.fistWeight);
            EditorGUILayout.LabelField("まばたき", "「😑 まばたき」タブで設定します", EditorStyles.miniLabel);
            bool mmd = EditorGUILayout.Toggle(new GUIContent("MMD ワールドでは止める", "MMD ワールドで踊るときは、表情とまばたきをダンス側に任せます（こちらの表情・まばたきが重ならないように）"), s.mmdOff);
            bool sm = EditorGUILayout.Toggle(new GUIContent("口を動かす表情では口パクを止める", "口の形を変える表情のときだけ、しゃべったときの口パクを止めて、口の形が崩れないようにします"), s.stopMouth);
            int wd = EditorGUILayout.Popup(new GUIContent("Write Defaults", "自動にすると、アバターの FX に合わせます"), s.writeDefaults,
                new[] { "自動（今は " + (FaceAnimBuilder.DetectWriteDefaults(_avatar) ? "ON" : "OFF") + "）", "ON", "OFF" });
            bool fk = EditorGUILayout.Toggle(new GUIContent("元の表情を上書きする", "アバターに元からある表情（FX）で動くシェイプキーも、こちらの表情で上書きします。元の表情と混ざるのを防ぎます"), s.includeFxFaceKeys);
            string mn = EditorGUILayout.TextField("メニューの名前", s.menuName);
            bool mi = EditorGUILayout.Toggle(new GUIContent("メニューに顔のアイコンを付ける", "作成するときに、それぞれの表情の顔を撮ってアイコンにします（自分でアイコンを入れた所はそのまま）"), s.menuIcons);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(s, "表情メニュー作成");
                s.transition = tr;
                s.fistWeight = fw;
                s.stopMouth = sm;
                s.mmdOff = mmd;
                s.writeDefaults = wd;
                s.includeFxFaceKeys = fk;
                s.menuName = mn;
                s.menuIcons = mi;
                EditorUtility.SetDirty(s);
            }
            GUILayout.Space(6);
            EditorGUILayout.HelpBox(
                "元の FX に手の表情のレイヤーがあっても、こちらが後から上書きするので消さなくて大丈夫です。\n" +
                "Write Defaults が OFF のときは、表情が残らないよう、足りないシェイプキーを補ったコピーを作って使います（元のアニメーションは変えません）。",
                MessageType.None);
        }

        // ───── 作成 ─────
        void DrawFooter()
        {
            var s = _setup;
            int n = FaceAnimBuilder.AllClips(s).Count();
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(n == 0))
                    if (GUILayout.Button(s.generated == null ? $"作成（表情 {n} 個）" : $"作り直す（表情 {n} 個）", GUILayout.Height(30)))
                        Build();
                if (GUILayout.Button(new GUIContent("外す", "表情メニューをアバターから外します（作ったファイルは残ります）"), GUILayout.Width(50), GUILayout.Height(30)) &&
                    EditorUtility.DisplayDialog("表情メニューを外す", "アバターから外しますか？（Undo で戻せます）", "外す", "やめる"))
                {
                    StopPreview();
                    Undo.DestroyObjectImmediate(s.gameObject);
                    _setup = null;
                    _status = "外しました。";
                    GUIUtility.ExitGUI();
                }
            }
        }

        void Build()
        {
            StopPreview();
            FacePose.Stop(); // also previews from other windows, so the plain face is read
            var s = _setup;
            Undo.SetCurrentGroupName("表情メニュー作成作成");
            int group = Undo.GetCurrentGroup();
            try
            {
                string folder = FaceAnimBuilder.AvatarFolder(_avatar);
                if (s.menuIcons) MakeIcons(s, folder);
                var msg = FaceAnimBuilder.Build(s, _avatar, folder);
                _status = msg ?? "表情が1つも入っていません。";
                _statusType = msg != null ? MessageType.Info : MessageType.Warning;
                EditorUtility.SetDirty(s);
            }
            catch (System.Exception ex)
            {
                _status = "作れませんでした: " + ex.Message;
                _statusType = MessageType.Error;
                Debug.LogException(ex);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            Undo.CollapseUndoOperations(group);
        }

        void MakeIcons(KaihenFaceSetup s, string avatarFolder)
        {
            string folder = avatarFolder + "/Icons";
            var jobs = new List<(string name, AnimationClip clip, System.Action<Texture2D> set)>();
            foreach (var m in s.menuFaces)
                if (m.clip != null && (m.icon == null || AssetDatabase.GetAssetPath(m.icon).StartsWith(folder)))
                {
                    var mm = m;
                    jobs.Add(("Menu_" + (m.name ?? m.clip.name), m.clip, t => mm.icon = t));
                }
            if (s.patterns.Count > 1)
                foreach (var p in s.patterns)
                    if (p.idle != null && (p.icon == null || AssetDatabase.GetAssetPath(p.icon).StartsWith(folder)))
                    {
                        var pp = p;
                        jobs.Add(("Pattern_" + p.name, p.idle, t => pp.icon = t));
                    }
            for (int i = 0; i < jobs.Count; i++)
            {
                EditorUtility.DisplayProgressBar("表情メニュー作成", "アイコンを撮影中: " + jobs[i].name, i / (float)jobs.Count);
                var tex = FaceAnimBuilder.CaptureFace(_avatar, jobs[i].clip);
                if (tex == null) continue;
                var path = IconCapture.SaveOverwrite(tex, folder, jobs[i].name);
                DestroyImmediate(tex);
                Undo.RecordObject(s, "アイコン");
                jobs[i].set(AssetDatabase.LoadAssetAtPath<Texture2D>(path));
            }
            IconCapture.TrashUnusedNumberedCopies(folder);
        }
    }

    [CustomEditor(typeof(KaihenFaceSetup))]
    class KaihenFaceSetupEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            EditorGUILayout.HelpBox("表情メニュー作成の設定です。編集は専用の画面で行ってください。", MessageType.Info);
            if (GUILayout.Button("表情メニュー作成を開く")) FaceAnimWindow.Open();
        }
    }
}
#endif
