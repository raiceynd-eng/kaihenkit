// BOOTH Library Manager 連携の中核（Unity に依存しない部分）
//  ・BlmDb        … BLM の data.db から、商品ID・商品名・ショップ・カテゴリ・タグ・サムネURL を読む
//  ・PackageGuids … unitypackage の中のアセットID（GUID）を読む。Unity に取り込むと同じ GUID になるので、
//                   「このフォルダはどの商品から来たか」を推測なしで特定できる
//  ・NameMatch    … GUID で分からないときの、名前・ショップ名による推定（自信の度合いつき）
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace KaihenKit.Catalog
{
    internal class BlmItem
    {
        public string id;          // BOOTH 商品ID（数字）
        public string name = "";
        public string shop = "";
        public string subdomain = "";
        public string thumbUrl = "";
        public string category = "";
        public string tags = "";
        public bool adult;
        // 照合用（正規化済み）
        public string nName, nClean, nShop, nSub;
    }

    internal class BlmDb
    {
        public readonly Dictionary<string, BlmItem> Items = new Dictionary<string, BlmItem>();
        public readonly Dictionary<string, List<BlmItem>> ByShop = new Dictionary<string, List<BlmItem>>();
        public string ItemDirectory = "";

        public static string DefaultPath()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return string.IsNullOrEmpty(appData) ? "" : Path.Combine(appData, "pm.booth.library-manager", "data.db");
        }

        public static BlmDb Load(string path, Func<string, string> cleanTitle)
        {
            var db = new BlmDb();
            var sq = SqliteMini.Open(path);

            var shops = new Dictionary<string, string>();
            foreach (var r in sq.Read("shops"))
                shops[Str(r, "subdomain")] = Str(r, "name").Trim();
            var subs = new Dictionary<long, string>();
            foreach (var r in sq.Read("sub_categories"))
                subs[Long(r, "id")] = Str(r, "name");
            var tags = new Dictionary<long, List<string>>();
            foreach (var r in sq.Read("booth_item_tag_relations"))
            {
                long id = Long(r, "booth_item_id");
                List<string> l;
                if (!tags.TryGetValue(id, out l)) tags[id] = l = new List<string>();
                l.Add(Str(r, "tag"));
            }
            var overwritten = new Dictionary<long, string>();
            if (sq.HasTable("overwritten_booth_items"))
                foreach (var r in sq.Read("overwritten_booth_items"))
                    if (!string.IsNullOrEmpty(Str(r, "name"))) overwritten[Long(r, "booth_item_id")] = Str(r, "name");

            foreach (var r in sq.Read("booth_items"))
            {
                long id = Long(r, "id");
                string sub = Str(r, "shop_subdomain");
                string shopName;
                shops.TryGetValue(sub, out shopName);
                string cat;
                subs.TryGetValue(Long(r, "sub_category"), out cat);
                List<string> tl;
                tags.TryGetValue(id, out tl);
                string name;
                if (!overwritten.TryGetValue(id, out name)) name = Str(r, "name");
                var it = new BlmItem
                {
                    id = id.ToString(),
                    name = name,
                    shop = shopName ?? "",
                    subdomain = sub,
                    thumbUrl = Str(r, "thumbnail_url"),
                    category = cat ?? "",
                    tags = tl != null ? string.Join(",", tl.ToArray()) : "",
                    adult = Long(r, "adult") != 0
                };
                it.nName = Norm(it.name);
                it.nClean = Norm(cleanTitle != null ? cleanTitle(it.name) : it.name);
                it.nShop = Norm(it.shop);
                it.nSub = Norm(it.subdomain);
                db.Items[it.id] = it;
                List<BlmItem> sl;
                if (!db.ByShop.TryGetValue(it.subdomain, out sl)) db.ByShop[it.subdomain] = sl = new List<BlmItem>();
                sl.Add(it);
            }

            try
            {
                var pref = sq.Read("preferences").FirstOrDefault();
                var blob = pref != null ? pref["item_directory_path"] : null;
                if (blob is byte[] b && b.Length > 0) db.ItemDirectory = Encoding.Unicode.GetString(b).TrimEnd('\0');
                else if (blob is string s) db.ItemDirectory = s;
            }
            catch
            {
                // 保存先が読めなくても、商品情報は使える
            }
            return db;
        }

        static string Str(Dictionary<string, object> r, string k)
        {
            object v;
            return r.TryGetValue(k, out v) && v != null ? v.ToString() : "";
        }

        static long Long(Dictionary<string, object> r, string k)
        {
            object v;
            if (!r.TryGetValue(k, out v) || v == null) return 0;
            if (v is long l) return l;
            long p;
            return long.TryParse(v.ToString(), out p) ? p : 0;
        }

        // ───── 名前の正規化（全角→半角・小文字・記号除去） ─────
        public static string Norm(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            try
            {
                s = s.Normalize(NormalizationForm.FormKC);
            }
            catch
            {
                // 正規化できない文字列はそのまま
            }
            var sb = new StringBuilder(s.Length);
            foreach (char c in s.ToLowerInvariant())
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            return sb.ToString();
        }
    }

    // ───────────────────────── unitypackage の中の GUID を読む ─────────────────────────
    internal static class PackageGuids
    {
        /// <summary>unitypackage（tar.gz）を最後まで読み、入っているアセットの GUID を返す。cancel が true になったら途中でやめる</summary>
        public static List<string> Read(string path, Func<bool> cancel)
        {
            var result = new HashSet<string>();
            var header = new byte[512];
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
            using (var gz = new GZipStream(fs, CompressionMode.Decompress))
            using (var bs = new BufferedStream(gz, 1 << 20))
            {
                var skipBuf = new byte[1 << 16];
                while (true)
                {
                    if (cancel != null && cancel()) return null;
                    if (!ReadFull(bs, header, 512)) break;
                    bool empty = true;
                    for (int i = 0; i < 512; i++)
                        if (header[i] != 0) { empty = false; break; }
                    if (empty) break;

                    string name = Ascii(header, 0, 100);
                    string prefix = Ascii(header, 345, 155);
                    if (prefix.Length > 0 && header[257] == 'u') name = prefix + "/" + name;
                    long size = Octal(header, 124, 12);
                    byte type = header[156];

                    long padded = (size + 511) / 512 * 512;
                    if (type == 'L')
                    {
                        // GNU の長い名前（次のエントリの名前）。中身は読み飛ばすだけでよい
                    }
                    string g = GuidOf(name);
                    if (g != null) result.Add(g);
                    Skip(bs, padded, skipBuf);
                }
            }
            return result.ToList();
        }

        static string GuidOf(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (name.StartsWith("./")) name = name.Substring(2);
            int slash = name.IndexOf('/');
            string head = slash < 0 ? name : name.Substring(0, slash);
            if (head.Length != 32) return null;
            foreach (char c in head)
                if (!Uri.IsHexDigit(c)) return null;
            return head.ToLowerInvariant();
        }

        static bool ReadFull(Stream s, byte[] buf, int n)
        {
            int read = 0;
            while (read < n)
            {
                int r = s.Read(buf, read, n - read);
                if (r <= 0) return false;
                read += r;
            }
            return true;
        }

        static void Skip(Stream s, long n, byte[] buf)
        {
            while (n > 0)
            {
                int r = s.Read(buf, 0, (int)Math.Min(buf.Length, n));
                if (r <= 0) return;
                n -= r;
            }
        }

        static string Ascii(byte[] b, int off, int len)
        {
            int end = off;
            while (end < off + len && b[end] != 0) end++;
            return Encoding.UTF8.GetString(b, off, end - off);
        }

        static long Octal(byte[] b, int off, int len)
        {
            if ((b[off] & 0x80) != 0)
            {
                // base-256（大きいファイル）
                long v = 0;
                for (int i = off + 1; i < off + len; i++) v = (v << 8) | b[i];
                return v;
            }
            long r = 0;
            for (int i = off; i < off + len; i++)
            {
                byte c = b[i];
                if (c == 0 || c == ' ') continue;
                if (c < '0' || c > '7') break;
                r = r * 8 + (c - '0');
            }
            return r;
        }
    }

    // ───────────────────────── 名前・ショップによる推定 ─────────────────────────
    internal class MatchResult
    {
        public string id;
        public float score;
        public string reason = "";
    }

    internal static class NameMatch
    {
        // 単独では手がかりにならない、ありふれたフォルダ名
        static readonly HashSet<string> Generic = new HashSet<string>
        {
            "texture", "textures", "tex", "material", "materials", "mat", "prefab", "prefabs", "fbx", "model", "models",
            "common", "commontextures", "shader", "shaders", "animation", "animations", "anim", "hair", "outfit", "costume",
            "accessory", "accessories", "matcapnormalmap", "matcap", "normalmap", "generated", "generatedresources",
            "editor", "scripts", "ver1", "ver2", "ver3", "v1", "v2", "v3", "new", "data", "assets", "fullset", "set",
            "free", "sample", "readme", "lumina", "ルミナ", "velnica", "shinra", "森羅"
        };

        /// <summary>文字の2文字組（bigram）での一致度（0〜1）</summary>
        public static float Dice(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return 0f;
            if (a == b) return 1f;
            if (a.Length < 2 || b.Length < 2) return a == b ? 1f : 0f;
            var ga = new Dictionary<int, int>();
            for (int i = 0; i < a.Length - 1; i++)
            {
                int k = (a[i] << 16) | a[i + 1];
                int c;
                ga.TryGetValue(k, out c);
                ga[k] = c + 1;
            }
            int hit = 0;
            for (int i = 0; i < b.Length - 1; i++)
            {
                int k = (b[i] << 16) | b[i + 1];
                int c;
                if (ga.TryGetValue(k, out c) && c > 0)
                {
                    hit++;
                    ga[k] = c - 1;
                }
            }
            return 2f * hit / (a.Length - 1 + b.Length - 1);
        }

        /// <summary>a が b に（またはその逆に）十分な長さで含まれるか</summary>
        static float Contain(string a, string b)
        {
            string shortS = a.Length <= b.Length ? a : b, longS = a.Length <= b.Length ? b : a;
            if (shortS.Length < 5 || !longS.Contains(shortS)) return 0f;
            float ratio = (float)shortS.Length / longS.Length;
            return Math.Min(1f, 0.6f + 0.4f * ratio);
        }

        static readonly string[] AvatarWords = { "lumina", "ルミナ", "velnica", "ヴェルニカ", "shinra", "森羅", "manuka", "マヌカ", "kikyo", "桔梗" };

        /// <summary>アバター名・数字・バージョン表記を除くと何も残らないような名前は、手がかりにならない</summary>
        public static bool IsGeneric(string norm)
        {
            if (norm.Length < 4 || Generic.Contains(norm)) return true;
            string t = norm;
            foreach (var w in AvatarWords) t = t.Replace(w, "");
            t = Regex.Replace(t, @"ver\d*|v\d+|\d+", "");
            return t.Length < 3;
        }

        public static float NameSim(string nFolder, BlmItem it, IEnumerable<string> nPackageNames)
        {
            float s = Math.Max(Dice(nFolder, it.nName), Dice(nFolder, it.nClean));
            s = Math.Max(s, Math.Max(Contain(nFolder, it.nName), Contain(nFolder, it.nClean)));
            if (nPackageNames != null)
                foreach (var p in nPackageNames)
                {
                    if (IsGeneric(p)) continue;
                    s = Math.Max(s, Math.Max(Dice(nFolder, p), Contain(nFolder, p)));
                }
            return s;
        }

        static readonly string[] ShopWords =
            { "officialshop", "official", "shop", "store", "booth", "studio", "house", "tools", "tool", "works", "factory", "ショップ", "のお店", "の店", "工房", "製作所", "屋" };

        /// <summary>ショップ名から「shop」「store」などのありふれた語を除く（「TL Shop」と「33SHOP」を同じとみなさないため）</summary>
        public static string ShopCore(string norm)
        {
            if (string.IsNullOrEmpty(norm)) return "";
            string t = norm;
            foreach (var w in ShopWords) t = t.Replace(w, "");
            return t.Length >= 2 ? t : norm;
        }

        public static float ShopSim(string nShopFolder, BlmItem it)
        {
            string a = ShopCore(nShopFolder);
            string b1 = ShopCore(it.nShop), b2 = ShopCore(it.nSub);
            if (a.Length == 0) return 0f;
            if (a == b1 || a == b2) return 1f;
            float s = Math.Max(Dice(a, b1), Dice(a, b2));
            s = Math.Max(s, Math.Max(Contain(a, b1), Contain(a, b2)));
            return s;
        }

        /// <summary>
        /// フォルダ名・ショップ名（親フォルダ）・取り込んだ unitypackage 名から、いちばんそれらしい商品を選ぶ。
        /// 自信がないときは null（間違えて付けるより、付けないほうがよい）。ranking は候補の一覧（手動で選ぶとき用）
        /// </summary>
        public static MatchResult Best(BlmDb db, string folderName, string shopFolder, string packageName,
            Func<string, List<string>> packageNamesOf, out List<MatchResult> ranking)
        {
            ranking = new List<MatchResult>();
            string nf = BlmDb.Norm(folderName);
            string ns = BlmDb.Norm(shopFolder);
            string np = BlmDb.Norm(packageName);

            // フォルダ名そのものが「b1234567」（BLM の商品フォルダ名）
            var m = Regex.Match(folderName ?? "", @"^b(\d{5,})$");
            if (m.Success && db.Items.ContainsKey(m.Groups[1].Value))
            {
                var r = new MatchResult { id = m.Groups[1].Value, score = 1000, reason = "フォルダ名が商品ID" };
                ranking.Add(r);
                return r;
            }

            bool generic = IsGeneric(nf);
            bool shopKnown = ns.Length >= 3 && !IsGeneric(ns);
            // 親フォルダの名前が、BLM で買ったどれかのショップに当たるか（当たらなければ、ブランド名など別の名前とみなす）
            bool shopInBlm = shopKnown && db.Items.Values.Any(it => ShopSim(ns, it) >= 0.7f);

            foreach (var it in db.Items.Values)
            {
                var pk = packageNamesOf != null ? packageNamesOf(it.id) : null;
                float name = generic ? 0f : NameSim(nf, it, pk);
                float shop = shopKnown ? ShopSim(ns, it) : -1f;
                bool pkgHit = np.Length >= 4 && !IsGeneric(np) && pk != null && pk.Contains(np);
                bool single = db.ByShop[it.subdomain].Count == 1;
                bool shopOnly = shop >= 0.7f && single && (name >= 0.25f || nf.Length <= 4);
                if (name < 0.4f && !pkgHit && !shopOnly) continue;

                float score = name * 100f;
                var why = new List<string>();
                if (name >= 0.4f) why.Add("名前 " + (int)(name * 100) + "%");
                if (pkgHit)
                {
                    score += 60f;
                    why.Add("パッケージ名が一致");
                }
                if (shop >= 0.7f)
                {
                    score += 30f;
                    why.Add("ショップ一致");
                    if (single)
                    {
                        score += 25f;
                        why.Add("このショップの購入品は1つ");
                    }
                }
                else if (shopInBlm && shop < 0.3f)
                {
                    // 親フォルダは「買ったことのある別のショップ」→ たぶん違う商品
                    score -= 40f;
                    why.Add("ショップが違う");
                }
                ranking.Add(new MatchResult { id = it.id, score = score, reason = string.Join("・", why.ToArray()) });
            }
            ranking = ranking.OrderByDescending(r => r.score).ToList();
            if (ranking.Count == 0) return null;
            var best = ranking[0];
            float second = ranking.Count > 1 ? ranking[1].score : 0f;
            if (best.score >= 75f && best.score - second >= 12f) return best;
            return null;
        }
    }
}
