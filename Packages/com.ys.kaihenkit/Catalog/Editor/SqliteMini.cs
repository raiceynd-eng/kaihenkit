// SQLite のファイルを「読むだけ」の小さな読み取り器（BOOTH Library Manager の data.db を読むため）
// 書き込み・SQL の実行はしません。テーブルを丸ごと行のリストとして取り出すだけです。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace KaihenKit.Catalog
{
    internal class SqliteMini
    {
        readonly byte[] _db;
        readonly int _pageSize;
        readonly int _usable;
        readonly Encoding _enc;
        readonly Dictionary<string, KeyValuePair<int, string>> _tables = new Dictionary<string, KeyValuePair<int, string>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>開いているアプリがあっても読めるよう、共有モードで丸ごと読み込む</summary>
        public static SqliteMini Open(string path)
        {
            byte[] bytes;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                bytes = new byte[fs.Length];
                int read = 0;
                while (read < bytes.Length)
                {
                    int n = fs.Read(bytes, read, bytes.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
            }
            return new SqliteMini(bytes);
        }

        public SqliteMini(byte[] db)
        {
            _db = db;
            if (db.Length < 100 || Encoding.ASCII.GetString(db, 0, 15) != "SQLite format 3")
                throw new InvalidDataException("SQLite のファイルではありません");
            int ps = (db[16] << 8) | db[17];
            _pageSize = ps == 1 ? 65536 : ps;
            _usable = _pageSize - db[20];
            int e = (int)U32(56);
            _enc = e == 2 ? Encoding.Unicode : e == 3 ? Encoding.BigEndianUnicode : Encoding.UTF8;

            // sqlite_master（1ページ目）からテーブルの場所と定義を読む
            foreach (var row in ReadTree(1))
            {
                var v = row.Value;
                if (v.Length < 5 || !"table".Equals(v[0] as string)) continue;
                string name = v[1] as string;
                long root = v[3] is long l ? l : 0;
                if (name != null && root > 0) _tables[name] = new KeyValuePair<int, string>((int)root, v[4] as string ?? "");
            }
        }

        public bool HasTable(string name)
        {
            return _tables.ContainsKey(name);
        }

        /// <summary>テーブルの全行を「列名 → 値」で返す。値は long / double / string / byte[] / null</summary>
        public List<Dictionary<string, object>> Read(string table)
        {
            var result = new List<Dictionary<string, object>>();
            KeyValuePair<int, string> t;
            if (!_tables.TryGetValue(table, out t)) return result;
            var cols = Columns(t.Value, out int ipk);
            foreach (var row in ReadTree(t.Key))
            {
                var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < cols.Count; i++)
                {
                    object val = i < row.Value.Length ? row.Value[i] : null;
                    if (i == ipk && val == null) val = row.Key; // INTEGER PRIMARY KEY は rowid に入っている
                    d[cols[i]] = val;
                }
                result.Add(d);
            }
            return result;
        }

        // ───── CREATE TABLE から列名を取り出す ─────
        static List<string> Columns(string sql, out int ipk)
        {
            ipk = -1;
            var cols = new List<string>();
            int open = sql.IndexOf('(');
            int close = sql.LastIndexOf(')');
            if (open < 0 || close <= open) return cols;
            string body = sql.Substring(open + 1, close - open - 1);
            var parts = new List<string>();
            int depth = 0, start = 0;
            bool quote = false;
            for (int i = 0; i < body.Length; i++)
            {
                char c = body[i];
                if (c == '\'' ) quote = !quote;
                if (quote) continue;
                if (c == '(') depth++;
                else if (c == ')') depth--;
                else if (c == ',' && depth == 0)
                {
                    parts.Add(body.Substring(start, i - start));
                    start = i + 1;
                }
            }
            parts.Add(body.Substring(start));
            foreach (var raw in parts)
            {
                string p = raw.Trim();
                if (p.Length == 0) continue;
                string upper = p.ToUpperInvariant();
                if (upper.StartsWith("FOREIGN ") || upper.StartsWith("UNIQUE") || upper.StartsWith("PRIMARY ") ||
                    upper.StartsWith("CHECK") || upper.StartsWith("CONSTRAINT ")) continue;
                string name = p.Split(new[] { ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)[0].Trim('"', '`', '[', ']');
                if (upper.Contains("INTEGER PRIMARY KEY")) ipk = cols.Count;
                cols.Add(name);
            }
            return cols;
        }

        // ───── B-tree をたどる ─────
        IEnumerable<KeyValuePair<long, object[]>> ReadTree(int page)
        {
            var stack = new Stack<int>();
            stack.Push(page);
            var visited = new HashSet<int>();
            while (stack.Count > 0)
            {
                int pg = stack.Pop();
                if (pg <= 0 || !visited.Add(pg)) continue;
                int off = (pg - 1) * _pageSize;
                int hdr = pg == 1 ? off + 100 : off;
                if (hdr + 8 > _db.Length) continue;
                byte type = _db[hdr];
                int cellCount = (_db[hdr + 3] << 8) | _db[hdr + 4];
                if (type == 0x05)
                {
                    // 内部ページ：右端の子 → 各セルの子（逆順に積んで、左から順に読む）
                    int right = (int)U32(hdr + 8);
                    var children = new List<int>();
                    for (int i = 0; i < cellCount; i++)
                    {
                        int cp = off + ((_db[hdr + 12 + i * 2] << 8) | _db[hdr + 13 + i * 2]);
                        children.Add((int)U32(cp));
                    }
                    children.Add(right);
                    for (int i = children.Count - 1; i >= 0; i--) stack.Push(children[i]);
                }
                else if (type == 0x0D)
                {
                    for (int i = 0; i < cellCount; i++)
                    {
                        int cp = off + ((_db[hdr + 8 + i * 2] << 8) | _db[hdr + 9 + i * 2]);
                        long payload = Varint(ref cp);
                        long rowid = Varint(ref cp);
                        byte[] data = Payload(cp, payload);
                        yield return new KeyValuePair<long, object[]>(rowid, Record(data));
                    }
                }
            }
        }

        byte[] Payload(int pos, long size)
        {
            int x = _usable - 35;
            int local;
            if (size <= x) local = (int)size;
            else
            {
                int m = ((_usable - 12) * 32 / 255) - 23;
                int k = m + (int)((size - m) % (_usable - 4));
                local = k <= x ? k : m;
            }
            var buf = new byte[size];
            Buffer.BlockCopy(_db, pos, buf, 0, local);
            if (local < size)
            {
                int filled = local;
                int next = (int)U32(pos + local);
                while (next > 0 && filled < size)
                {
                    int o = (next - 1) * _pageSize;
                    next = (int)U32(o);
                    int n = (int)Math.Min(_usable - 4, size - filled);
                    Buffer.BlockCopy(_db, o + 4, buf, filled, n);
                    filled += n;
                }
            }
            return buf;
        }

        object[] Record(byte[] d)
        {
            int p = 0;
            long hsize = Varint(d, ref p);
            var types = new List<long>();
            while (p < hsize) types.Add(Varint(d, ref p));
            var vals = new object[types.Count];
            int q = (int)hsize;
            for (int i = 0; i < types.Count; i++)
            {
                long t = types[i];
                switch (t)
                {
                    case 0: vals[i] = null; break;
                    case 1: vals[i] = (long)(sbyte)d[q]; q += 1; break;
                    case 2: vals[i] = (long)(short)((d[q] << 8) | d[q + 1]); q += 2; break;
                    case 3: vals[i] = SignedBE(d, q, 3); q += 3; break;
                    case 4: vals[i] = SignedBE(d, q, 4); q += 4; break;
                    case 5: vals[i] = SignedBE(d, q, 6); q += 6; break;
                    case 6: vals[i] = SignedBE(d, q, 8); q += 8; break;
                    case 7:
                        long bits = SignedBE(d, q, 8);
                        vals[i] = BitConverter.Int64BitsToDouble(bits);
                        q += 8;
                        break;
                    case 8: vals[i] = 0L; break;
                    case 9: vals[i] = 1L; break;
                    default:
                        if (t >= 12 && t % 2 == 0)
                        {
                            int n = (int)((t - 12) / 2);
                            var b = new byte[n];
                            Buffer.BlockCopy(d, q, b, 0, n);
                            vals[i] = b;
                            q += n;
                        }
                        else if (t >= 13)
                        {
                            int n = (int)((t - 13) / 2);
                            vals[i] = _enc.GetString(d, q, n);
                            q += n;
                        }
                        break;
                }
            }
            return vals;
        }

        static long SignedBE(byte[] d, int p, int n)
        {
            long v = 0;
            for (int i = 0; i < n; i++) v = (v << 8) | d[p + i];
            int shift = 64 - n * 8;
            return (v << shift) >> shift;
        }

        uint U32(int p)
        {
            return (uint)((_db[p] << 24) | (_db[p + 1] << 16) | (_db[p + 2] << 8) | _db[p + 3]);
        }

        long Varint(ref int p)
        {
            return Varint(_db, ref p);
        }

        static long Varint(byte[] d, ref int p)
        {
            long v = 0;
            for (int i = 0; i < 9; i++)
            {
                byte b = d[p++];
                if (i == 8) return (v << 8) | b;
                v = (v << 7) | (long)(b & 0x7f);
                if ((b & 0x80) == 0) return v;
            }
            return v;
        }
    }
}
