// クレジット（使用アセット一覧）を作る：アバターが実際に使っている商品を、BOOTH の情報付きで一覧にしてコピーする
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.Catalog
{
    internal class CreditWindow : EditorWindow
    {
        class Row
        {
            public Entry en;
            public bool on = true;
            public int count;
        }

        static readonly string[] Formats = { "箇条書き（商品名 / ショップ）", "URL付き", "X投稿向け（短め）" };

        GameObject _avatar;
        List<Row> _rows = new List<Row>();
        int _format = 1;
        bool _groupByCategory = true;
        string _header = "使用アセット";
        Vector2 _scroll, _scrollText;
        int _unknown;

        public static void Open(GameObject avatar)
        {
            var w = GetWindow<CreditWindow>();
            w.titleContent = new GUIContent("クレジット");
            w.minSize = new Vector2(380, 320);
            w._avatar = avatar != null ? avatar : Core.KitUtil.GuessAvatar();
            w.Scan();
        }

        [MenuItem(Core.KitUtil.MenuRoot + "その他/クレジット（使用アセット一覧）", priority = 800)]
        static void OpenMenu()
        {
            Open(null);
        }

        void Scan()
        {
            _rows.Clear();
            _unknown = 0;
            if (_avatar == null) return;

            var byPath = new Dictionary<string, Entry>();
            foreach (var en in Catalog.Data.entries)
            {
                string p = Catalog.PathOf(en);
                if (!string.IsNullOrEmpty(p)) byPath[p] = en;
            }

            var counts = new Dictionary<Entry, int>();
            var seen = new HashSet<string>();
            foreach (var o in EditorUtility.CollectDependencies(new UnityEngine.Object[] { _avatar }))
            {
                if (o == null) continue;
                string p = AssetDatabase.GetAssetPath(o);
                if (string.IsNullOrEmpty(p) || !p.StartsWith("Assets/", StringComparison.Ordinal) || !seen.Add(p)) continue;
                if (p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) continue;
                Entry hit = null;
                for (string d = Catalog.Parent(p); d.Length > 0 && hit == null; d = Catalog.Parent(d))
                    byPath.TryGetValue(d, out hit);
                if (hit == null)
                {
                    _unknown++;
                    continue;
                }
                int c;
                counts.TryGetValue(hit, out c);
                counts[hit] = c + 1;
            }
            _rows = counts.Select(kv => new Row { en = kv.Key, count = kv.Value })
                .OrderBy(r => Cats.IndexOf(r.en.category) == Cats.AvatarBase ? 0 : 1)
                .ThenBy(r => Cats.IndexOf(r.en.category))
                .ThenBy(r => r.en.alias, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        static string NameOf(Entry en)
        {
            if (!string.IsNullOrEmpty(en.boothTitle)) return en.boothTitle;
            return string.IsNullOrEmpty(en.alias) ? Path.GetFileName(Catalog.PathOf(en)) : en.alias;
        }

        static string ShopOf(Entry en)
        {
            if (!string.IsNullOrEmpty(en.shop)) return en.shop;
            var info = BlmMeta.GetInfo(Blm.IdOf(en.boothUrl));
            return info != null ? info.shop : "";
        }

        string BuildText()
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(_header)) sb.AppendLine(_format == 2 ? "【" + _header + "】" : "■ " + _header);
            string lastCat = null;
            foreach (var r in _rows.Where(x => x.on))
            {
                string cat = Cats.Names[Cats.IndexOf(r.en.category)];
                if (_groupByCategory && _format != 2 && cat != lastCat)
                {
                    sb.AppendLine("［" + cat + "］");
                    lastCat = cat;
                }
                string name = _format == 2 ? Titles.Clean(NameOf(r.en)) : NameOf(r.en);
                string shop = ShopOf(r.en);
                string line = "・" + name + (string.IsNullOrEmpty(shop) ? "" : " / " + shop);
                sb.AppendLine(line);
                if (_format == 1 && !string.IsNullOrEmpty(r.en.boothUrl)) sb.AppendLine("  " + r.en.boothUrl);
            }
            return sb.ToString().TrimEnd();
        }

        void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                _avatar = (GameObject)EditorGUILayout.ObjectField("アバター", _avatar, typeof(GameObject), true);
                if (EditorGUI.EndChangeCheck()) Scan();
                if (GUILayout.Button("選択中", GUILayout.Width(52)) && Selection.activeGameObject != null)
                {
                    _avatar = Core.KitUtil.FindAvatarRoot(Selection.activeGameObject);
                    Scan();
                }
                if (GUILayout.Button("再計算", GUILayout.Width(52))) Scan();
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                _format = EditorGUILayout.Popup(_format, Formats);
                _groupByCategory = GUILayout.Toggle(_groupByCategory, "カテゴリ別", GUILayout.Width(80));
            }
            _header = EditorGUILayout.TextField("見出し", _header);

            if (_avatar == null)
            {
                EditorGUILayout.HelpBox("アバターを指定してください。", MessageType.Info);
                return;
            }
            if (_rows.Count == 0)
            {
                EditorGUILayout.HelpBox("カタログに登録された商品が見つかりませんでした。\nアセットカタログの「おまかせ整理」を先に実行してください。", MessageType.Info);
                return;
            }

            GUILayout.Label("載せる商品（" + _rows.Count(r => r.on) + " / " + _rows.Count + "）" +
                            (_unknown > 0 ? "　※カタログ未登録のアセット " + _unknown + " 個は含まれません" : ""), EditorStyles.miniBoldLabel);
            _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.Height(Mathf.Min(220, 20 * _rows.Count + 8)));
            foreach (var r in _rows)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    r.on = EditorGUILayout.Toggle(r.on, GUILayout.Width(16));
                    GUILayout.Label(Cats.Names[Cats.IndexOf(r.en.category)], EditorStyles.miniLabel, GUILayout.Width(80));
                    GUILayout.Label(new GUIContent(NameOf(r.en), Catalog.PathOf(r.en)));
                    if (string.IsNullOrEmpty(r.en.boothUrl)) GUILayout.Label("BOOTH未連携", EditorStyles.miniLabel, GUILayout.Width(72));
                }
            }
            EditorGUILayout.EndScrollView();

            string text = BuildText();
            _scrollText = EditorGUILayout.BeginScrollView(_scrollText);
            EditorGUILayout.TextArea(text, GUILayout.ExpandHeight(true));
            EditorGUILayout.EndScrollView();
            if (GUILayout.Button("コピー", GUILayout.Height(26)))
            {
                EditorGUIUtility.systemCopyBuffer = text;
                ShowNotification(new GUIContent("コピーしました"));
            }
        }
    }
}
#endif
