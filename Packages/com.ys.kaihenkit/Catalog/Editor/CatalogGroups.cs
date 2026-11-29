// 同じ BOOTH 商品から入ったフォルダを1枚のカードにまとめる
//   例) Assets/ショップ/商品名（Prefab）と Assets/ショップ/matcap & normal_map（テクスチャ）が同じ商品 → 1枚に
//   ・まとめるのは「同じ商品に紐付いていて、同じ親フォルダに並んでいる」フォルダだけ
//   ・複数の商品で共有しているフォルダ（共通素材）はまとめず、「共通」の印を付けて別カードのまま
//   ・登録データは変えず、表示のときにまとめるだけ（「別カードにする」で戻せる）
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace KaihenKit.Catalog
{
    internal static class Groups
    {
        static int _rev = -1;
        static Dictionary<string, List<Entry>> _members = new Dictionary<string, List<Entry>>(); // 代表の guid → 代表を含む全員
        static Dictionary<string, Entry> _primaryOf = new Dictionary<string, Entry>();          // guid → 代表

        static void Ensure()
        {
            if (_rev == Catalog.Revision) return;
            _rev = Catalog.Revision;
            _members = new Dictionary<string, List<Entry>>();
            _primaryOf = new Dictionary<string, Entry>();

            var buckets = new Dictionary<string, List<Entry>>();
            foreach (var en in Catalog.Data.entries)
            {
                if (en.noMerge || !string.IsNullOrEmpty(en.sharedIds)) continue;
                string id = Blm.IdOf(en.boothUrl);
                string path = Catalog.PathOf(en);
                if (id == null || string.IsNullOrEmpty(path)) continue;
                // 移動して親が違っても、元の場所が同じならまとめる
                string parent = Catalog.Parent(string.IsNullOrEmpty(en.originalPath) ? path : en.originalPath);
                string key = id + "|" + parent;
                List<Entry> l;
                if (!buckets.TryGetValue(key, out l)) buckets[key] = l = new List<Entry>();
                l.Add(en);
            }

            foreach (var l in buckets.Values)
            {
                if (l.Count < 2) continue;
                // 代表は Prefab・モデルが一番多いフォルダ（同じなら名前が長い＝商品名らしい方）
                var primary = l.OrderByDescending(e => ModelCount(Catalog.PathOf(e)))
                    .ThenByDescending(e => Path.GetFileName(Catalog.PathOf(e)).Length).First();
                var ordered = new List<Entry> { primary };
                ordered.AddRange(l.Where(e => e != primary));
                _members[primary.guid] = ordered;
                foreach (var e in ordered) _primaryOf[e.guid] = primary;
            }
        }

        static int ModelCount(string path)
        {
            try
            {
                return Directory.EnumerateFiles(path, "*.prefab", SearchOption.AllDirectories).Count() * 10 +
                       Directory.EnumerateFiles(path, "*.fbx", SearchOption.AllDirectories).Count();
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>ほかのカードにまとめられていて、一覧に出さないもの</summary>
        public static bool IsHidden(Entry e)
        {
            Ensure();
            Entry p;
            return _primaryOf.TryGetValue(e.guid, out p) && p != e;
        }

        /// <summary>このカードに含まれるフォルダ（自分を先頭に）</summary>
        public static List<Entry> Members(Entry e)
        {
            Ensure();
            List<Entry> l;
            return _members.TryGetValue(e.guid, out l) ? l : new List<Entry> { e };
        }

        public static Entry PrimaryOf(Entry e)
        {
            Ensure();
            Entry p;
            return _primaryOf.TryGetValue(e.guid, out p) ? p : e;
        }

        /// <summary>その商品の共通素材として登録されているフォルダ</summary>
        public static List<Entry> SharedFor(string boothId)
        {
            if (string.IsNullOrEmpty(boothId)) return new List<Entry>();
            return Catalog.Data.entries
                .Where(e => !string.IsNullOrEmpty(e.sharedIds) && e.sharedIds.Split(',').Contains(boothId))
                .ToList();
        }
    }
}
#endif
