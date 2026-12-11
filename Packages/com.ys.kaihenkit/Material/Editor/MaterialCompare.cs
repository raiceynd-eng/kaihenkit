// マテリアル：前後の見比べ
// 変える直前の見た目を覚えておき、ボタンを押している間だけシーンをその見た目に戻す（離すと今の見た目に戻る）。
// 覚えるのはメモリ上の複製だけで、ファイルやシーンには何も残さない。
#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.MaterialTool
{
    public partial class MaterialWindow
    {
        class CompareState
        {
            public string label;
            public readonly Dictionary<Renderer, Material[]> before = new Dictionary<Renderer, Material[]>();
            public readonly List<Material> clones = new List<Material>();
        }

        CompareState _cmp;
        Dictionary<Renderer, Material[]> _cmpAfter; // set while the old look is shown

        bool ComparingNow => _cmpAfter != null;

        /// <summary>Remember how these rows look right now, before they are changed. more = add to the last change</summary>
        void Snapshot(IEnumerable<MatRow> rows, string label, bool more = false)
        {
            EndCompareView();
            if (!more || _cmp == null || _cmp.label != label) ClearCompare(); // "more" only adds to the same kind of change
            var st = _cmp ?? new CompareState { label = label };
            var had = new HashSet<Renderer>(st.before.Keys); // remembered by the earlier part: keep their old look
            foreach (var row in rows)
            {
                if (row == null || row.mat == null) continue;
                // An in-memory copy: the material itself may be changed in place (protect off)
                var clone = new Material(row.mat) { name = row.mat.name, hideFlags = HideFlags.HideAndDontSave };
                st.clones.Add(clone);
                foreach (var r in row.users)
                {
                    if (r == null) continue;
                    if (had.Contains(r)) continue;
                    if (!st.before.TryGetValue(r, out var arr)) st.before[r] = arr = r.sharedMaterials;
                    for (int i = 0; i < arr.Length; i++)
                        if (arr[i] == row.mat) arr[i] = clone;
                }
            }
            if (st.before.Count > 0) _cmp = st;
            else foreach (var c in st.clones) DestroyImmediate(c);
        }

        void BeginCompareView()
        {
            if (_cmp == null || ComparingNow) return;
            EndMenuPreview(false);
            _cmpAfter = new Dictionary<Renderer, Material[]>();
            foreach (var kv in _cmp.before)
            {
                if (kv.Key == null) continue;
                _cmpAfter[kv.Key] = kv.Key.sharedMaterials;
                kv.Key.sharedMaterials = kv.Value;
            }
            SceneView.RepaintAll();
        }

        void EndCompareView()
        {
            if (_cmpAfter == null) return;
            foreach (var kv in _cmpAfter)
                if (kv.Key != null) kv.Key.sharedMaterials = kv.Value;
            _cmpAfter = null;
            SceneView.RepaintAll();
        }

        void ClearCompare()
        {
            EndCompareView();
            if (_cmp == null) return;
            foreach (var c in _cmp.clones) if (c != null) DestroyImmediate(c);
            _cmp = null;
        }

        static readonly Color CompareColor = new Color(0.55f, 0.45f, 0.95f);

        /// <summary>The "hold to see the old look" bar (only after a change)</summary>
        void DrawCompareBar()
        {
            if (_cmp == null) return;
            var r = GUILayoutUtility.GetRect(10, 24, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(r, new Color(CompareColor.r, CompareColor.g, CompareColor.b, 0.20f));
            EditorGUI.DrawRect(new Rect(r.x, r.y, 3, r.height), CompareColor);
            var btn = new Rect(r.x + 8, r.y + 2, 210, r.height - 4);
            int id = GUIUtility.GetControlID(FocusType.Passive, btn);
            var e = Event.current;
            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (e.button == 0 && btn.Contains(e.mousePosition))
                    {
                        GUIUtility.hotControl = id;
                        BeginCompareView();
                        e.Use();
                    }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == id) e.Use();
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == id)
                    {
                        GUIUtility.hotControl = 0;
                        EndCompareView();
                        e.Use();
                    }
                    break;
                case EventType.Repaint:
                    // Safety: the button was let go somewhere we did not see
                    if (ComparingNow && GUIUtility.hotControl != id) EndCompareView();
                    GUI.skin.button.Draw(btn, new GUIContent(ComparingNow ? "👁 前の見た目を表示中（離すと戻る）" : "👁 押している間だけ、前の見た目"), id, ComparingNow);
                    break;
            }
            var lab = new Rect(btn.xMax + 8, r.y + 4, r.width - btn.width - 46, r.height - 6);
            GUI.Label(lab, "直前の「" + _cmp.label + "」の前と後を、シーンで見比べられます", EditorStyles.miniLabel);
            if (GUI.Button(new Rect(r.xMax - 24, r.y + 3, 20, r.height - 6), new GUIContent("✕", "見比べをやめる"), EditorStyles.miniButton)) ClearCompare();
            if (ComparingNow) Repaint();
        }
    }
}
#endif
