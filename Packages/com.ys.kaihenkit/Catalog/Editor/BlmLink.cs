// BOOTH Library Manager との紐付け（Unity 側）
//  1. BLM のデータベース（data.db）から商品情報を読む … BOOTH に問い合わせなくても名前・カテゴリ・サムネURLが分かる
//  2. BLM フォルダの unitypackage の中身（アセットの GUID）を裏で読んで索引にする
//     → 取り込んだフォルダの GUID と照らし合わせて、どの商品から来たかを推測なしで特定する（移動・改名しても分かる）
//  3. 索引で分からないものだけ、名前・ショップ名で推定する（自信がないときは付けない）
//  4. どうしても違うものは「候補から選ぶ」で手で直す（手で決めたものは自動で上書きしない）
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace KaihenKit.Catalog
{
    // ───────────────────────── BLM のデータベース ─────────────────────────
    internal static class BlmData
    {
        static BlmDb _db;
        static DateTime _stamp;
        static string _error = "";
        static double _nextCheck;

        public static string Error
        {
            get { return _error; }
        }

        public static BlmDb Db
        {
            get
            {
                Ensure();
                return _db;
            }
        }

        public static bool Available
        {
            get { return Db != null; }
        }

        public static BlmItem Item(string id)
        {
            var db = Db;
            if (db == null || string.IsNullOrEmpty(id)) return null;
            BlmItem it;
            return db.Items.TryGetValue(id, out it) ? it : null;
        }

        static void Ensure()
        {
            // ファイルの更新確認は数秒に1回だけ
            if (_db != null && EditorApplication.timeSinceStartup < _nextCheck) return;
            _nextCheck = EditorApplication.timeSinceStartup + 5;
            string path = BlmDb.DefaultPath();
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    _error = "BOOTH Library Manager のデータが見つかりません";
                    return;
                }
                var t = File.GetLastWriteTimeUtc(path);
                if (_db != null && t == _stamp) return;
                _db = BlmDb.Load(path, Titles.Clean);
                _stamp = t;
                _error = "";
                foreach (var it in _db.Items.Values)
                    BlmMeta.SetIfChanged(it.id, it.name, it.category, it.tags, it.shop);
                BlmMeta.SaveIfDirty();
            }
            catch (Exception ex)
            {
                _error = "BOOTH Library Manager のデータを読めませんでした: " + ex.Message;
                Debug.LogWarning("[アセットカタログ] " + _error);
            }
        }
    }

    // ───────────────────────── unitypackage の中身の索引（裏で作る） ─────────────────────────
    internal static class GuidIndex
    {
        struct Key : IEquatable<Key>
        {
            public ulong a, b;

            public bool Equals(Key o)
            {
                return a == o.a && b == o.b;
            }

            public override int GetHashCode()
            {
                return (a ^ (b * 397)).GetHashCode();
            }

            public static bool TryParse(string g, out Key k)
            {
                k = default(Key);
                if (string.IsNullOrEmpty(g) || g.Length != 32) return false;
                return ulong.TryParse(g.Substring(0, 16), System.Globalization.NumberStyles.HexNumber, null, out k.a) &&
                       ulong.TryParse(g.Substring(16, 16), System.Globalization.NumberStyles.HexNumber, null, out k.b);
            }
        }

        class Rec
        {
            public string path, id;
            public long size, ticks;
            public List<string> guids;
        }

        const int Version = 1;
        static readonly object Lock = new object();
        static Dictionary<string, Rec> _recs;
        static Dictionary<Key, List<string>> _map;
        static Thread _thread;
        static volatile bool _cancel;
        static volatile int _done, _total;
        static volatile string _current = "";
        static Action _onDone;

        static string FilePath
        {
            get { return Shared.Dir + "/pkg_guids.bin"; }
        }

        public static bool Building
        {
            get { return _thread != null; }
        }

        public static string Status
        {
            get { return Building ? "BLM の中身を読み込み中… " + _done + " / " + _total : ""; }
        }

        public static float Progress
        {
            get { return _total == 0 ? 0f : (float)_done / _total; }
        }

        static void Load()
        {
            if (_recs != null) return;
            _recs = new Dictionary<string, Rec>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(FilePath))
                {
                    using (var r = new BinaryReader(File.OpenRead(FilePath)))
                    {
                        if (r.ReadInt32() == Version)
                        {
                            int n = r.ReadInt32();
                            for (int i = 0; i < n; i++)
                            {
                                var rec = new Rec { path = r.ReadString(), id = r.ReadString(), size = r.ReadInt64(), ticks = r.ReadInt64() };
                                int c = r.ReadInt32();
                                rec.guids = new List<string>(c);
                                for (int j = 0; j < c; j++) rec.guids.Add(r.ReadString());
                                _recs[rec.path] = rec;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] BLM 索引の読み込みに失敗（作り直します）: " + ex.Message);
                _recs.Clear();
            }
            BuildMap();
        }

        static void BuildMap()
        {
            var map = new Dictionary<Key, List<string>>();
            lock (Lock)
            {
                foreach (var rec in _recs.Values)
                {
                    foreach (var g in rec.guids)
                    {
                        Key k;
                        if (!Key.TryParse(g, out k)) continue;
                        List<string> l;
                        if (!map.TryGetValue(k, out l)) map[k] = l = new List<string>(1);
                        if (!l.Contains(rec.id)) l.Add(rec.id);
                    }
                }
            }
            _map = map;
        }

        static void Save()
        {
            try
            {
                lock (Lock)
                {
                    using (var w = new BinaryWriter(File.Create(FilePath)))
                    {
                        w.Write(Version);
                        w.Write(_recs.Count);
                        foreach (var rec in _recs.Values)
                        {
                            w.Write(rec.path);
                            w.Write(rec.id);
                            w.Write(rec.size);
                            w.Write(rec.ticks);
                            w.Write(rec.guids.Count);
                            foreach (var g in rec.guids) w.Write(g);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[アセットカタログ] BLM 索引の保存に失敗: " + ex.Message);
            }
        }

        /// <summary>まだ読んでいない（または更新された）unitypackage の数</summary>
        public static int Missing()
        {
            Load();
            int n = 0;
            foreach (var p in Blm.AllPackages())
            {
                Rec rec;
                if (!_recs.TryGetValue(p.Value, out rec)) { n++; continue; }
                try
                {
                    var fi = new FileInfo(p.Value);
                    if (!fi.Exists) continue;
                    if (fi.Length != rec.size || fi.LastWriteTimeUtc.Ticks != rec.ticks) n++;
                }
                catch
                {
                    // 読めないファイルは数えない
                }
            }
            return n;
        }

        public static void Start(Action onDone)
        {
            Load();
            if (Building)
            {
                _onDone += onDone;
                return;
            }
            var todo = new List<KeyValuePair<string, string>>();
            foreach (var p in Blm.AllPackages())
            {
                Rec rec;
                try
                {
                    var fi = new FileInfo(p.Value);
                    if (!fi.Exists) continue;
                    if (_recs.TryGetValue(p.Value, out rec) && rec.size == fi.Length && rec.ticks == fi.LastWriteTimeUtc.Ticks) continue;
                }
                catch
                {
                    continue;
                }
                todo.Add(p);
            }
            if (todo.Count == 0)
            {
                if (onDone != null) onDone();
                return;
            }

            _onDone = onDone;
            _cancel = false;
            _done = 0;
            _total = todo.Count;
            _thread = new Thread(() => Work(todo)) { IsBackground = true, Name = "KaihenKit BLM index" };
            _thread.Start();
            EditorApplication.update -= Poll;
            EditorApplication.update += Poll;
        }

        public static void Cancel()
        {
            _cancel = true;
        }

        static void Work(List<KeyValuePair<string, string>> todo)
        {
            int sinceSave = 0;
            foreach (var p in todo)
            {
                if (_cancel) break;
                _current = Path.GetFileName(p.Value);
                try
                {
                    var fi = new FileInfo(p.Value);
                    var guids = PackageGuids.Read(p.Value, () => _cancel);
                    if (guids == null) break; // 中止
                    lock (Lock)
                    {
                        _recs[p.Value] = new Rec { path = p.Value, id = p.Key, size = fi.Length, ticks = fi.LastWriteTimeUtc.Ticks, guids = guids };
                    }
                }
                catch (Exception)
                {
                    // 壊れたファイル・読めないファイルは飛ばす（空として覚えておく）
                    try
                    {
                        var fi = new FileInfo(p.Value);
                        lock (Lock)
                        {
                            _recs[p.Value] = new Rec { path = p.Value, id = p.Key, size = fi.Length, ticks = fi.LastWriteTimeUtc.Ticks, guids = new List<string>() };
                        }
                    }
                    catch
                    {
                        // 何もしない
                    }
                }
                _done++;
                if (++sinceSave >= 30)
                {
                    sinceSave = 0;
                    Save();
                }
            }
            Save();
        }

        static void Poll()
        {
            AssetCatalogWindow.RepaintIfOpen();
            if (_thread == null || _thread.IsAlive) return;
            _thread = null;
            EditorApplication.update -= Poll;
            BuildMap();
            var cb = _onDone;
            _onDone = null;
            if (!_cancel && cb != null) cb();
        }

        /// <summary>GUID を含んでいる商品ID（複数ありうる）</summary>
        public static List<string> ItemsFor(string guid)
        {
            Load();
            Key k;
            List<string> l;
            if (_map == null || !Key.TryParse(guid, out k) || !_map.TryGetValue(k, out l)) return null;
            return l;
        }

        public static bool HasAny
        {
            get
            {
                Load();
                return _map != null && _map.Count > 0;
            }
        }
    }

    // ───────────────────────── 照合と紐付け ─────────────────────────
    internal static class BlmLink
    {
        public const int ConfNone = 0, ConfGuess = 1, ConfSure = 2;

        /// <summary>直前の Match で、複数の商品が同じだけ当たった（共有素材）ときの商品ID</summary>
        public static List<string> LastShared = new List<string>();

        /// <summary>BLM の「未導入」からインポートしたときの商品ID（インポート直後の登録で使う）</summary>
        public static string PendingImportId;

        static readonly string[] Skip =
        {
            "Assets/ZZZ_GeneratedAssets", "Assets/_LockedShaderCache", "Assets/KaihenKit", "Assets/OutfitToggleGenerator", "Assets/Editor"
        };

        public static bool Skippable(string path)
        {
            if (string.IsNullOrEmpty(path)) return true;
            foreach (var s in Skip)
                if (path.StartsWith(s, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static string ShopFolder(Entry en, string path)
        {
            if (!string.IsNullOrEmpty(en.shop)) return en.shop;
            string parent = Catalog.Parent(path);
            string pn = Path.GetFileName(parent);
            if (parent == "Assets" || Cats.RootCategory(pn) >= 0 || pn.StartsWith("@", StringComparison.Ordinal)) return "";
            return pn;
        }

        /// <summary>
        /// 商品フォルダがどの BOOTH 商品から来たかを調べる。
        /// sure = true なら unitypackage の中身（GUID）で確かめた結果
        /// </summary>
        public static MatchResult Match(Entry en, out bool sure, out List<MatchResult> ranking)
        {
            sure = false;
            ranking = new List<MatchResult>();
            LastShared = new List<string>();
            string path = Catalog.PathOf(en);
            if (string.IsNullOrEmpty(path) || Skippable(path)) return null;

            // 1) GUID で照合（いちばん確実）
            if (GuidIndex.HasAny)
            {
                var votes = new Dictionary<string, int>();
                bool folderHit = false;
                var folderIds = GuidIndex.ItemsFor(en.guid);
                if (folderIds != null)
                {
                    folderHit = true;
                    foreach (var id in folderIds) votes[id] = 50;
                }
                int sampled = 0;
                foreach (var g in AssetDatabase.FindAssets("", new[] { path }))
                {
                    if (++sampled > 400) break;
                    var ids = GuidIndex.ItemsFor(g);
                    if (ids == null) continue;
                    foreach (var id in ids)
                    {
                        int v;
                        votes.TryGetValue(id, out v);
                        votes[id] = v + 1;
                    }
                }
                if (votes.Count > 0)
                {
                    var order = votes.OrderByDescending(kv => kv.Value).ToList();
                    int best = order[0].Value, second = order.Count > 1 ? order[1].Value : 0;
                    // 中身がまったく同じだけ複数の商品に入っている → 共有素材（共通テクスチャなど）
                    var tied = order.Where(kv => kv.Value == best).Select(kv => kv.Key).ToList();
                    if (tied.Count > 1 && folderHit) LastShared = tied;
                    foreach (var kv in order)
                        ranking.Add(new MatchResult { id = kv.Key, score = 500 + kv.Value, reason = "パッケージの中身が一致（" + kv.Value + "）" });
                    if ((folderHit && best > second) || (best >= 3 && best >= second * 2))
                    {
                        sure = true;
                        return ranking[0];
                    }
                    // 同じファイルが複数の商品に入っている（セット商品と単品など）→ 今の紐付けがその中にあれば、それを残す
                    string cur = Blm.IdOf(en.boothUrl);
                    if (cur != null && order.Any(kv => kv.Key == cur && kv.Value == best))
                    {
                        sure = true;
                        return ranking.First(r => r.id == cur);
                    }
                }
            }

            // 2) 名前・ショップ名で推定
            var db = BlmData.Db;
            if (db == null) return null;
            List<MatchResult> rank;
            var r = NameMatch.Best(db, Path.GetFileName(path), ShopFolder(en, path), en.package, Blm.NormNamesOf, out rank);
            foreach (var x in rank)
                if (!ranking.Any(y => y.id == x.id)) ranking.Add(x);
            return r;
        }

        /// <summary>商品を BOOTH 商品に紐付ける。conf は自信の度合い、manual は手で選んだか</summary>
        public static void SetLink(Entry en, string id, int conf, bool manual)
        {
            if (en == null || string.IsNullOrEmpty(id)) return;
            string old = Blm.IdOf(en.boothUrl);
            if (old != id)
            {
                // 前の（間違っていたかもしれない）サムネのコピーを消す。手で設定した画像は残す
                if (!en.thumbManual) Thumbs.Clear(en.guid);
                if (old != null) UnapplyBooth(en);
                en.blmSeen = Blm.LiveNames(id);
            }
            en.boothUrl = "https://booth.pm/ja/items/" + id;
            en.boothConf = conf;
            en.boothManual = manual;
            Catalog.ApplyBooth(en, id);
            if (!Thumbs.Exists("blm_" + id)) BoothFetcher.EnqueueEntry(en);
        }

        public static void Unlink(Entry en)
        {
            if (!en.thumbManual) Thumbs.Clear(en.guid);
            UnapplyBooth(en);
            en.boothUrl = "";
            en.boothConf = ConfNone;
            en.boothManual = false;
            en.blmSeen = new List<string>();
        }

        /// <summary>BOOTH から付けた名前を外して、フォルダ名に戻す（手で付けた名前はそのまま）</summary>
        static void UnapplyBooth(Entry en)
        {
            string path = Catalog.PathOf(en);
            string folder = string.IsNullOrEmpty(path) ? en.alias : Path.GetFileName(path);
            if (!string.IsNullOrEmpty(en.boothTitle) &&
                (en.alias == en.boothTitle || en.alias == Titles.Clean(en.boothTitle)))
                en.alias = folder;
            en.boothTitle = "";
        }

        public class Report
        {
            public int fixedLinks, newLinks, dropped, sure, guess, untouched;
        }

        /// <summary>全商品を照合し直す。手で選んだものは触らない</summary>
        public static Report RelinkAll()
        {
            var rep = new Report();
            Blm.Refresh();
            var entries = Catalog.Data.entries.ToList();
            try
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    var en = entries[i];
                    if (i % 20 == 0) EditorUtility.DisplayProgressBar("BLM と照合中", en.alias, (float)i / entries.Count);
                    string path = Catalog.PathOf(en);
                    if (string.IsNullOrEmpty(path)) continue;
                    if (en.boothManual) { rep.untouched++; continue; }
                    string old = Blm.IdOf(en.boothUrl);

                    bool sure;
                    List<MatchResult> rank;
                    var r = Match(en, out sure, out rank);
                    en.sharedIds = LastShared.Count > 1 ? string.Join(",", LastShared.ToArray()) : "";
                    var prev = old == null ? null : rank.FirstOrDefault(x => x.id == old);
                    // 前の紐付けに根拠があるか（BLM にない商品＝BOOTH の URL を手で入れた物などは、根拠ありとみなす）
                    bool prevOk = old != null && (BlmData.Item(old) == null || (prev != null && prev.score >= 60f));

                    if (r != null && (sure || old == null || old == r.id || !prevOk))
                    {
                        if (old == null) rep.newLinks++;
                        else if (old != r.id) rep.fixedLinks++;
                        SetLink(en, r.id, sure ? ConfSure : ConfGuess, false);
                        if (sure) rep.sure++;
                        else rep.guess++;
                        continue;
                    }
                    if (old == null) continue;
                    if (!prevOk)
                    {
                        // 根拠のない紐付けは外す（間違ったサムネや名前を出し続けないため）
                        Unlink(en);
                        rep.dropped++;
                    }
                    else
                    {
                        en.boothConf = ConfGuess;
                        rep.guess++;
                    }
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            Catalog.Save();
            return rep;
        }

        /// <summary>インポート直後に登録された商品を紐付ける</summary>
        public static void LinkImported(List<Entry> created, string package)
        {
            string pending = PendingImportId;
            foreach (var en in created)
            {
                if (!string.IsNullOrEmpty(en.boothUrl)) continue;
                bool sure;
                List<MatchResult> rank;
                var r = Match(en, out sure, out rank);
                en.sharedIds = LastShared.Count > 1 ? string.Join(",", LastShared.ToArray()) : "";
                if (r != null && sure) { SetLink(en, r.id, ConfSure, false); continue; }
                if (!string.IsNullOrEmpty(pending)) { SetLink(en, pending, ConfSure, false); continue; }
                if (r != null) SetLink(en, r.id, ConfGuess, false);
            }
        }
    }

    // ───────────────────────── 手で選ぶ画面 ─────────────────────────
    internal class BoothPickWindow : EditorWindow
    {
        Entry _en;
        List<MatchResult> _ranking = new List<MatchResult>();
        string _search = "";
        Vector2 _scroll;

        public static void Open(Entry en)
        {
            var w = GetWindow<BoothPickWindow>(true, "BOOTH 商品を選ぶ");
            w.minSize = new Vector2(460, 420);
            w._en = en;
            bool sure;
            BlmLink.Match(en, out sure, out w._ranking);
            w._search = "";
            w.Show();
        }

        void OnGUI()
        {
            if (_en == null) { Close(); return; }
            var db = BlmData.Db;
            string path = Catalog.PathOf(_en);
            GUILayout.Label(_en.alias, EditorStyles.boldLabel);
            GUILayout.Label(path, EditorStyles.miniLabel);
            string cur = Blm.IdOf(_en.boothUrl);
            if (cur != null)
            {
                var it = BlmData.Item(cur);
                GUILayout.Label("今の紐付け: " + (it != null ? it.name : cur) +
                                (_en.boothManual ? "（手で選択）" : _en.boothConf == BlmLink.ConfSure ? "（中身で確認済み）" : "（推定）"), EditorStyles.wordWrappedMiniLabel);
            }
            if (db == null)
            {
                EditorGUILayout.HelpBox(BlmData.Error, MessageType.Warning);
                return;
            }

            _search = EditorGUILayout.TextField("商品名・ショップで探す", _search);
            IEnumerable<KeyValuePair<BlmItem, string>> rows;
            if (string.IsNullOrEmpty(_search))
            {
                rows = _ranking.Take(15).Select(r => new KeyValuePair<BlmItem, string>(BlmData.Item(r.id), r.reason)).Where(r => r.Key != null);
                GUILayout.Label(_ranking.Count == 0 ? "候補が見つかりません。上の欄で探してください。" : "候補（それらしい順）", EditorStyles.miniBoldLabel);
            }
            else
            {
                string s = _search;
                rows = db.Items.Values
                    .Where(it => Core.KitUtil.Has(it.name, s) || Core.KitUtil.Has(it.shop, s) || it.id == s)
                    .Take(60)
                    .Select(it => new KeyValuePair<BlmItem, string>(it, ""));
            }

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            foreach (var row in rows)
            {
                var it = row.Key;
                using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    var tex = Thumbs.Get("blm_" + it.id);
                    if (tex == null) BoothFetcher.EnqueueBlm(it.id);
                    GUILayout.Label(tex, GUILayout.Width(56), GUILayout.Height(56));
                    using (new EditorGUILayout.VerticalScope())
                    {
                        GUILayout.Label(it.name, EditorStyles.wordWrappedLabel);
                        GUILayout.Label(it.shop + "　" + it.category + (string.IsNullOrEmpty(row.Value) ? "" : "　" + row.Value), EditorStyles.miniLabel);
                    }
                    if (GUILayout.Button(it.id == cur ? "選択中" : "これにする", GUILayout.Width(76), GUILayout.Height(40)))
                    {
                        BlmLink.SetLink(_en, it.id, BlmLink.ConfSure, true);
                        Catalog.Save();
                        AssetCatalogWindow.RepaintIfOpen();
                        Close();
                        GUIUtility.ExitGUI();
                    }
                }
            }
            EditorGUILayout.EndScrollView();

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("BOOTH の商品ではない（紐付けを外す）"))
                {
                    BlmLink.Unlink(_en);
                    _en.boothManual = true; // 自動で付け直さない
                    Catalog.Save();
                    AssetCatalogWindow.RepaintIfOpen();
                    Close();
                    GUIUtility.ExitGUI();
                }
                if (GUILayout.Button("自動に任せる", GUILayout.Width(100)))
                {
                    _en.boothManual = false;
                    bool sure;
                    List<MatchResult> rank;
                    var r = BlmLink.Match(_en, out sure, out rank);
                    if (r != null) BlmLink.SetLink(_en, r.id, sure ? BlmLink.ConfSure : BlmLink.ConfGuess, false);
                    else BlmLink.Unlink(_en);
                    Catalog.Save();
                    AssetCatalogWindow.RepaintIfOpen();
                    Close();
                    GUIUtility.ExitGUI();
                }
            }
        }
    }
}
#endif
