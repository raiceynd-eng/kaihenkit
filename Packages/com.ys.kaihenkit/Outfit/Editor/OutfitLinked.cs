// 衣装セットアップ：パーツと別の場所にある Mesh Cutter・Shape Changer を、パーツのトグルと連動させる
#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using KaihenKit.Core;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.Outfit
{
    public partial class OutfitToggleGeneratorWindow
    {
        class Linked
        {
            public ReactiveComponent comp;
            public int part = -1; // -1: 連動しない（「全部」を消した時だけ消える）
            public string Kind => comp is ModularAvatarMeshCutter ? "Mesh Cutter" : comp is ModularAvatarShapeChanger ? "Shape Changer" : comp.GetType().Name;
        }

        readonly List<Linked> linked = new List<Linked>();

        /// <summary>パーツの外にある、ON/OFF に反応する MA の部品を探す</summary>
        void RefreshLinked()
        {
            var prev = linked.Where(l => l.comp != null).ToDictionary(l => l.comp, l => l.part >= 0 && l.part < parts.Count ? parts[l.part].go : null);
            linked.Clear();
            if (outfitRoot == null) return;
            var partTs = parts.Where(p => p.go != null).Select(p => p.go.transform).ToList();
            foreach (var c in outfitRoot.GetComponentsInChildren<ReactiveComponent>(true))
            {
                if (c is ModularAvatarObjectToggle) continue;
                if (!(c is ModularAvatarMeshCutter) && !(c is ModularAvatarShapeChanger)) continue;
                if (IsUnderGenerated(c.transform)) continue;
                if (partTs.Any(t => c.transform == t || c.transform.IsChildOf(t))) continue; // パーツの中なら勝手に一緒に消える
                var l = new Linked { comp = c };
                if (prev.TryGetValue(c, out var was) && was != null) l.part = parts.FindIndex(p => p.go == was);
                else l.part = GuessPart(c.gameObject.name);
                linked.Add(l);
            }
        }

        int GuessPart(string name)
        {
            string n = name.ToLowerInvariant();
            int best = -1, bestLen = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                if (parts[i].go == null) continue;
                string pn = parts[i].go.name.ToLowerInvariant();
                if (pn.Length < 2) continue;
                if ((n.Contains(pn) || pn.Contains(n)) && pn.Length > bestLen)
                {
                    best = i;
                    bestLen = pn.Length;
                }
            }
            return best;
        }

        List<GameObject> LinkedFor(Part p)
        {
            int idx = parts.IndexOf(p);
            return linked.Where(l => l.comp != null && l.part == idx && l.comp.gameObject != outfitRoot).Select(l => l.comp.gameObject).ToList();
        }

        void DrawLinked()
        {
            if (linked.Count == 0) return;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                GUILayout.Label("パーツと一緒に ON/OFF する MA の部品", EditorStyles.boldLabel);
                GUILayout.Label("パーツの外にある Mesh Cutter・Shape Changer は、そのままだとパーツを消しても体が欠けたまま・縮んだままになります。どのパーツと連動させるか選んでください。",
                    EditorStyles.wordWrappedMiniLabel);
                var options = new[] { "連動しない（「全部」を消した時だけ）" }.Concat(parts.Select(p => p.go != null ? p.label : "?")).ToArray();
                foreach (var l in linked.ToList())
                {
                    if (l.comp == null) continue;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button(l.comp.gameObject.name, EditorStyles.label, GUILayout.MinWidth(80))) EditorGUIUtility.PingObject(l.comp.gameObject);
                        GUILayout.Label(l.Kind, EditorStyles.miniLabel, GUILayout.Width(80));
                        if (l.comp.gameObject == outfitRoot)
                        {
                            GUILayout.Label("衣装の一番上に付いています", EditorStyles.miniLabel);
                            if (GUILayout.Button(new GUIContent("子へ移す", "パーツごとに連動できるよう、専用の子オブジェクトへ移します"), EditorStyles.miniButton, GUILayout.Width(60)))
                            {
                                MoveToChild(l.comp);
                                RefreshParts();
                                GUIUtility.ExitGUI();
                            }
                            continue;
                        }
                        l.part = EditorGUILayout.Popup(l.part + 1, options, GUILayout.MinWidth(120)) - 1;
                    }
                }
            }
        }

        void MoveToChild(ReactiveComponent c)
        {
            var go = new GameObject(c.GetType().Name.Replace("ModularAvatar", "") + "_" + c.GetInstanceID());
            Undo.RegisterCreatedObjectUndo(go, "部品を子へ移す");
            go.transform.SetParent(c.transform, false);
            if (UnityEditorInternal.ComponentUtility.CopyComponent(c) && UnityEditorInternal.ComponentUtility.PasteComponentAsNew(go))
                Undo.DestroyObjectImmediate(c);
        }
    }
}
#endif
