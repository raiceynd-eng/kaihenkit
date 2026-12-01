// 最近インポートしたファイルに、Project ウィンドウで「NEW」の印を付ける
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.Core
{
    [InitializeOnLoad]
    public static class RecentImportHighlight
    {
        [Serializable]
        class Batch
        {
            public string name;
            public string time;
            public long lastTicks;
            public bool package;
            public bool read;            // 既読（NEW の印を出さない）
            public List<string> guids = new List<string>();
            public List<string> folders = new List<string>();   // このインポートで新しくできたフォルダー
        }

        [Serializable]
        class Store
        {
            public List<Batch> batches = new List<Batch>();
        }

        const string FilePath = "Library/KaihenKit/recent_imports.json";
        const string EnabledKey = "KaihenKit.RecentImport.Enabled";
        const string InPkgKey = "KaihenKit.RecentImport.InPackage";
        const int KeepBatches = 500;   // 履歴に残す回数（NEW の印は直近の ColoredBatches 回分だけ）
        const int ColoredBatches = 3;

        // NEW の色（直近3回分とも同じ色）
        static readonly Color NewColor = new Color(0.92f, 0.33f, 0.30f);

        static readonly string[] Skip =
        {
            "Assets/KaihenKit_Generated", "Assets/ZZZ_GeneratedAssets", "Assets/_LockedShaderCache", "Assets/__Generated",
        };

        static Store _store;
        static Dictionary<string, int> _fileRank = new Dictionary<string, int>();
        static Dictionary<string, int> _folderRank = new Dictionary<string, int>();
        static HashSet<string> _newFolders = new HashSet<string>();
        static bool _saveQueued;

        public static bool Enabled
        {
            get => EditorPrefs.GetBool(EnabledKey, true);
            set
            {
                EditorPrefs.SetBool(EnabledKey, value);
                EditorApplication.RepaintProjectWindow();
            }
        }

        static RecentImportHighlight()
        {
            AssetDatabase.importPackageStarted += n =>
            {
                SetPkg(n);
                StartBatch(n, true);
            };
            AssetDatabase.importPackageCompleted += n => SessionState.EraseString(InPkgKey);
            AssetDatabase.importPackageCancelled += n => SessionState.EraseString(InPkgKey);
            AssetDatabase.importPackageFailed += (n, e) => SessionState.EraseString(InPkgKey);
            EditorApplication.projectWindowItemOnGUI += OnItemGUI;
        }

        // ───── 保存・読み込み ─────
        static Store S
        {
            get
            {
                if (_store != null) return _store;
                _store = new Store();
                try
                {
                    if (File.Exists(FilePath)) _store = JsonUtility.FromJson<Store>(File.ReadAllText(FilePath)) ?? new Store();
                }
                catch
                {
                    _store = new Store();
                }
                Rebuild();
                return _store;
            }
        }

        static void QueueSave()
        {
            Rebuild();
            EditorApplication.RepaintProjectWindow();
            if (_saveQueued) return;
            _saveQueued = true;
            EditorApplication.delayCall += () =>
            {
                _saveQueued = false;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    File.WriteAllText(FilePath, JsonUtility.ToJson(S));
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[改変キット] 最近のインポート記録を保存できません: " + ex.Message);
                }
            };
        }

        static void Rebuild()
        {
            _fileRank = new Dictionary<string, int>();
            _folderRank = new Dictionary<string, int>();
            _newFolders = new HashSet<string>();
            if (_store == null) return;
            for (int i = 0; i < Math.Min(ColoredBatches, _store.batches.Count); i++)
            {
                if (_store.batches[i].read) continue;
                if (_store.batches[i].folders != null)
                    foreach (var g in _store.batches[i].folders) _newFolders.Add(g);
                foreach (var g in _store.batches[i].guids)
                {
                    if (_fileRank.ContainsKey(g)) continue;
                    _fileRank[g] = i;
                    var p = AssetDatabase.GUIDToAssetPath(g);
                    for (var d = Parent(p); !string.IsNullOrEmpty(d) && d != "Assets"; d = Parent(d))
                    {
                        if (_folderRank.TryGetValue(d, out var r) && r <= i) break;
                        _folderRank[d] = i;
                    }
                }
            }
        }

        static string Parent(string p)
        {
            if (string.IsNullOrEmpty(p)) return null;
            int i = p.LastIndexOf('/');
            return i > 0 ? p.Substring(0, i) : null;
        }

        static Batch StartBatch(string name, bool package)
        {
            var b = new Batch { name = name, package = package, time = DateTime.Now.ToString("MM/dd HH:mm"), lastTicks = DateTime.UtcNow.Ticks };
            S.batches.Insert(0, b);
            while (S.batches.Count > KeepBatches) S.batches.RemoveAt(S.batches.Count - 1);
            QueueSave();
            return b;
        }

        // ───── インポートの記録 ─────
        internal static void OnImported(string[] imported)
        {
            if (imported == null || imported.Length == 0) return;
            string pkg = CurrentPkg();
            var now = DateTime.UtcNow;
            var add = new List<string>();
            var addFolders = new List<string>();
            foreach (var p in imported)
            {
                if (!p.StartsWith("Assets/") || Skip.Any(s => p.StartsWith(s))) continue;
                if (AssetDatabase.IsValidFolder(p))
                {
                    // 新しくできたフォルダーだけ（もともとあったフォルダーは、中に新しいファイルがあれば丸だけ）
                    if (IsNewFile(p, now))
                    {
                        var fg = AssetDatabase.AssetPathToGUID(p);
                        if (!string.IsNullOrEmpty(fg)) addFolders.Add(fg);
                    }
                    continue;
                }
                // パッケージ以外は「新しく増えたファイル」だけ（設定変更などの再インポートは除く）
                if (pkg.Length == 0 && !IsNewFile(p, now)) continue;
                var g = AssetDatabase.AssetPathToGUID(p);
                if (!string.IsNullOrEmpty(g)) add.Add(g);
            }
            if (add.Count == 0 && addFolders.Count == 0) return;

            Batch b = S.batches.FirstOrDefault();
            if (pkg.Length > 0)
            {
                SetPkg(pkg); // インポートが続いている間は延長
                if (b == null || !b.package || b.name != pkg) b = StartBatch(pkg, true);
            }
            else if (b == null || b.package || now.Ticks - b.lastTicks > TimeSpan.FromSeconds(30).Ticks)
            {
                b = StartBatch("追加したファイル", false);
            }
            var set = new HashSet<string>(b.guids);
            foreach (var g in add)
                if (set.Add(g)) b.guids.Add(g);
            if (b.folders == null) b.folders = new List<string>();
            foreach (var g in addFolders)
                if (!b.folders.Contains(g)) b.folders.Add(g);
            b.lastTicks = now.Ticks;
            QueueSave();
        }

        // 完了通知が来なかった場合（途中でスクリプトの再読み込みが挟まった等）に備えて、2分で自動的に終わり扱い
        static void SetPkg(string name) => SessionState.SetString(InPkgKey, name + "\t" + DateTime.UtcNow.Ticks);

        static string CurrentPkg()
        {
            var v = SessionState.GetString(InPkgKey, "");
            int t = v.LastIndexOf('\t');
            if (t < 0 || !long.TryParse(v.Substring(t + 1), out var ticks)) return "";
            if (DateTime.UtcNow.Ticks - ticks > TimeSpan.FromMinutes(2).Ticks)
            {
                SessionState.EraseString(InPkgKey);
                return "";
            }
            return v.Substring(0, t);
        }

        static bool IsNewFile(string path, DateTime now)
        {
            try
            {
                var meta = path + ".meta";
                if (!File.Exists(meta)) return true;
                return (now - File.GetCreationTimeUtc(meta)).TotalSeconds < 120;
            }
            catch
            {
                return false;
            }
        }

        // ───── 描画 ─────
        // ファイルと、インポートで新しくできたフォルダー：「NEW」のバッジ
        // もともとあったフォルダー：中に新しいファイルがある印に小さい丸
        static GUIStyle _badge, _dot;

        static void OnItemGUI(string guid, Rect rect)
        {
            if (Event.current.type != EventType.Repaint || !Enabled) return;
            if (S.batches.Count == 0) return;
            int rank;
            bool folder = false;
            if (!_fileRank.TryGetValue(guid, out rank))
            {
                var p = AssetDatabase.GUIDToAssetPath(guid);
                bool isNewFolder = _newFolders.Contains(guid);
                if (string.IsNullOrEmpty(p) || (!_folderRank.TryGetValue(p, out rank) && !isNewFolder)) return;
                folder = true;
            }
            if (_badge == null)
            {
                _badge = new GUIStyle(EditorStyles.miniBoldLabel)
                {
                    fontSize = 8,
                    alignment = TextAnchor.MiddleCenter,
                    padding = new RectOffset(0, 0, 0, 0),
                    normal = { textColor = Color.white },
                };
                _dot = new GUIStyle(EditorStyles.miniLabel) { fontSize = 9, alignment = TextAnchor.MiddleCenter, padding = new RectOffset(0, 0, 0, 0) };
            }
            var c = NewColor;
            bool list = rect.height <= 20f;

            if (folder && !_newFolders.Contains(guid))
            {
                // フォルダー：小さい丸（中に新しいファイルがある）
                var dr = list
                    ? new Rect(rect.xMax - 14f, rect.y, 12f, rect.height)
                    : new Rect(rect.x + rect.width - 13f, rect.y + 1f, 12f, 12f);
                _dot.normal.textColor = c;
                GUI.Label(dr, "●", _dot);
                return;
            }

            // ファイル：NEW のバッジ
            const float w = 26f, h = 11f;
            var r = list
                ? new Rect(rect.xMax - w - 3f, rect.y + (rect.height - h) * 0.5f, w, h)
                : new Rect(rect.x + rect.width - w - 1f, rect.y + 1f, w, h);
            EditorGUI.DrawRect(new Rect(r.x - 1f, r.y - 1f, r.width + 2f, r.height + 2f), new Color(0f, 0f, 0f, 0.35f));
            EditorGUI.DrawRect(r, c);
            GUI.Label(r, "NEW", _badge);
        }

        // ───── メニュー ─────
        const string M = KitUtil.MenuRoot + "最近のインポート/";

        [MenuItem(M + "NEW の印を付ける", priority = 800)]
        static void Toggle() => Enabled = !Enabled;

        [MenuItem(M + "NEW の印を付ける", true)]
        static bool ToggleCheck()
        {
            Menu.SetChecked(M + "NEW の印を付ける", Enabled);
            return true;
        }

        [MenuItem(M + "いちばん新しいインポートを選択", priority = 801)]
        static void SelectNewest()
        {
            var b = S.batches.FirstOrDefault();
            if (b == null) return;
            var objs = b.guids.Select(AssetDatabase.GUIDToAssetPath).Where(p => !string.IsNullOrEmpty(p))
                .Select(AssetDatabase.LoadMainAssetAtPath).Where(o => o != null).ToArray();
            Selection.objects = objs;
            if (objs.Length > 0) EditorGUIUtility.PingObject(objs[0]);
        }

        [MenuItem(M + "NEW の印を消す（全部既読にする）", priority = 820)]
        internal static void MarkAllRead()
        {
            foreach (var b in S.batches) b.read = true;
            QueueSave();
        }

        static void Clear()
        {
            S.batches.Clear();
            QueueSave();
        }

        [MenuItem(M + "履歴を見る", priority = 802)]
        static void ShowHistory() => RecentImportWindow.Open();

        // ───── 履歴の画面用 ─────
        internal static int BatchCount => S.batches.Count;
        internal static (string name, string time, bool package, List<string> guids) GetBatch(int i)
        {
            var b = S.batches[i];
            return (b.name, b.time, b.package, b.guids);
        }
        internal static Color? BatchColor(int i) => i < ColoredBatches && !S.batches[i].read ? NewColor : (Color?)null;

        internal static void ClearAll() => Clear();
    }

    /// <summary>最近のインポートの履歴。ファイルを押すと Project ウィンドウでそのファイルへ飛ぶ</summary>
    class RecentImportWindow : EditorWindow
    {
        Vector2 _scroll;
        readonly HashSet<int> _open = new HashSet<int> { 0 };
        string _search = "";

        public static void Open()
        {
            var w = GetWindow<RecentImportWindow>();
            w.titleContent = new GUIContent("最近のインポート");
            w.minSize = new Vector2(360, 260);
        }

        void OnProjectChange() => Repaint();

        void OnGUI()
        {
            int n = RecentImportHighlight.BatchCount;
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                _search = EditorGUILayout.TextField(_search, EditorStyles.toolbarSearchField);
                if (GUILayout.Button("すべて開く", EditorStyles.toolbarButton, GUILayout.Width(64)))
                    for (int i = 0; i < n; i++) _open.Add(i);
                if (GUILayout.Button("すべて閉じる", EditorStyles.toolbarButton, GUILayout.Width(70))) _open.Clear();
            }
            if (n == 0)
            {
                EditorGUILayout.HelpBox("記録はまだありません。unitypackage をインポートしたり、ファイルをドラッグで追加したりすると、ここに出ます。", MessageType.Info);
                return;
            }
            GUILayout.Label("ファイルを押すと Project ウィンドウでそこへ飛びます。ダブルクリックで開きます。", EditorStyles.wordWrappedMiniLabel);

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            for (int i = 0; i < n; i++)
            {
                var (name, time, package, guids) = RecentImportHighlight.GetBatch(i);
                bool searching = !string.IsNullOrEmpty(_search);
                // 閉じている物はファイルの場所を調べない（履歴が多くても軽く）
                bool need = searching || _open.Contains(i);
                var paths = need ? guids.Select(AssetDatabase.GUIDToAssetPath).Where(p => !string.IsNullOrEmpty(p)).ToList() : null;
                var shown = searching ? paths.Where(p => p.IndexOf(_search, StringComparison.OrdinalIgnoreCase) >= 0).ToList() : paths;
                if (searching && shown.Count == 0) continue;

                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        var col = RecentImportHighlight.BatchColor(i);
                        var dot = GUILayoutUtility.GetRect(10, 16, GUILayout.Width(10));
                        if (col.HasValue) EditorGUI.DrawRect(new Rect(dot.x, dot.y + 4, 8, 8), col.Value);
                        bool open = _open.Contains(i) || searching;
                        bool nopen = EditorGUILayout.Foldout(open, $"{time}　{name}（{guids.Count} ファイル）", true, EditorStyles.foldoutHeader);
                        if (!searching && nopen != open)
                        {
                            if (nopen) _open.Add(i);
                            else _open.Remove(i);
                        }
                        if (GUILayout.Button(new GUIContent("全部選択", "このインポートのファイルを全部選択します"), EditorStyles.miniButton, GUILayout.Width(60)))
                            SelectPaths(paths ?? guids.Select(AssetDatabase.GUIDToAssetPath).Where(p => !string.IsNullOrEmpty(p)).ToList());
                    }
                    if (!(_open.Contains(i) || searching)) continue;
                    if (shown.Count == 0) GUILayout.Label("　（ファイルはもうありません）", EditorStyles.miniLabel);
                    foreach (var p in shown) FileRow(p);
                }
            }
            EditorGUILayout.EndScrollView();

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(new GUIContent("NEW の印を消す（既読にする）", "履歴は残したまま、NEW の印だけ消します"), GUILayout.Width(200)))
                    RecentImportHighlight.MarkAllRead();
                if (GUILayout.Button("履歴を全部消す", GUILayout.Width(100)) &&
                    EditorUtility.DisplayDialog("最近のインポート", "履歴と NEW の印を全部消しますか？", "消す", "やめる"))
                    RecentImportHighlight.ClearAll();
            }
        }

        void FileRow(string path)
        {
            var icon = AssetDatabase.GetCachedIcon(path);
            var content = new GUIContent(System.IO.Path.GetFileName(path), icon, path);
            var r = GUILayoutUtility.GetRect(content, EditorStyles.label, GUILayout.Height(18));
            r.xMin += 14;
            bool hover = r.Contains(Event.current.mousePosition);
            if (Event.current.type == EventType.Repaint && hover) EditorGUI.DrawRect(r, new Color(0.3f, 0.55f, 1f, 0.18f));
            // 名前とフォルダ
            var nameRect = new Rect(r.x, r.y, r.width * 0.55f, r.height);
            var dirRect = new Rect(r.x + r.width * 0.55f, r.y, r.width * 0.45f, r.height);
            GUI.Label(nameRect, content, EditorStyles.label);
            GUI.Label(dirRect, System.IO.Path.GetDirectoryName(path)?.Replace('\\', '/'), EditorStyles.miniLabel);
            if (Event.current.type == EventType.MouseDown && hover && Event.current.button == 0)
            {
                var obj = AssetDatabase.LoadMainAssetAtPath(path);
                if (obj != null)
                {
                    if (Event.current.clickCount >= 2) AssetDatabase.OpenAsset(obj);
                    else
                    {
                        Selection.activeObject = obj;
                        EditorGUIUtility.PingObject(obj);
                        EditorUtility.FocusProjectWindow();
                        Focus();
                    }
                }
                Event.current.Use();
            }
            if (hover) Repaint();
        }

        static void SelectPaths(List<string> paths)
        {
            var objs = paths.Select(AssetDatabase.LoadMainAssetAtPath).Where(o => o != null).ToArray();
            Selection.objects = objs;
            if (objs.Length > 0)
            {
                EditorUtility.FocusProjectWindow();
                EditorGUIUtility.PingObject(objs[0]);
            }
        }
    }

    class RecentImportPostprocessor : AssetPostprocessor
    {
        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            try
            {
                RecentImportHighlight.OnImported(imported);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[改変キット] 最近のインポートの記録に失敗: " + ex.Message);
            }
        }
    }
}
#endif
