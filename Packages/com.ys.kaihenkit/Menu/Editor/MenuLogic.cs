using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VRC.SDK3.Avatars.ScriptableObjects;
using Ctl = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control;

namespace KaihenKit.MenuTools
{
    /// <summary>メニューの「見た目上の並び」を扱う共通処理</summary>
    public static class MenuLogic
    {
        /// <summary>MA が 8 個を超えたページに自動で付ける「次のページ」ボタンの名前</summary>
        public const string MoreName = "More";
        public const int PageMax = 8;

        /// <summary>このページの i 番目が、自動で作られた「次のページ」ボタンか</summary>
        public static bool IsOverflow(VRCExpressionsMenu m, int i)
        {
            if (m == null || m.controls == null) return false;
            var c = m.controls[i];
            return c != null && c.type == Ctl.ControlType.SubMenu && c.subMenu != null && c.name == MoreName
                   && i == m.controls.Count - 1 && m.controls.Count == PageMax;
        }

        /// <summary>「次のページ」を辿って、1つのメニューに並ぶ項目を全部返す</summary>
        public static List<Ctl> Logical(VRCExpressionsMenu m, out Texture2D moreIcon)
        {
            moreIcon = null;
            var list = new List<Ctl>();
            var seen = new HashSet<VRCExpressionsMenu>();
            while (m != null && m.controls != null && seen.Add(m))
            {
                VRCExpressionsMenu next = null;
                for (int i = 0; i < m.controls.Count; i++)
                {
                    var c = m.controls[i];
                    if (c == null) continue;
                    if (IsOverflow(m, i))
                    {
                        next = c.subMenu;
                        if (moreIcon == null) moreIcon = c.icon;
                        continue;
                    }
                    list.Add(c);
                }
                m = next;
            }
            return list;
        }

        public static Ctl Copy(Ctl c)
        {
            return new Ctl
            {
                name = c.name,
                icon = c.icon,
                type = c.type,
                parameter = c.parameter == null ? null : new Ctl.Parameter { name = c.parameter.name },
                value = c.value,
                style = c.style,
                subMenu = c.subMenu,
                subParameters = c.subParameters?.Select(p => p == null ? null : new Ctl.Parameter { name = p.name }).ToArray(),
                labels = c.labels?.ToArray(),
            };
        }

        /// <summary>
        /// メニューを複製しつつ、hidden に入っているパスの項目を取り除く。
        /// 取り除いた後は 8 個ごとに「次のページ」を付け直す。元のアセットは変更しない。
        /// created には新しく作ったメニューが入る（呼び出し側で保存する）。
        /// </summary>
        public static VRCExpressionsMenu CloneFiltered(VRCExpressionsMenu src, ICollection<string> hidden,
            List<VRCExpressionsMenu> created, out int removed)
        {
            var done = new Dictionary<VRCExpressionsMenu, VRCExpressionsMenu>();
            int r = 0;
            var result = Build(src, "", hidden, done, created, ref r);
            removed = r;
            return result;
        }

        static VRCExpressionsMenu Build(VRCExpressionsMenu src, string prefix, ICollection<string> hidden,
            Dictionary<VRCExpressionsMenu, VRCExpressionsMenu> done, List<VRCExpressionsMenu> created, ref int removed)
        {
            if (src == null) return null;
            if (done.TryGetValue(src, out var exist)) return exist;

            var page = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
            page.name = src.name;
            page.Parameters = src.Parameters;
            done[src] = page;
            created.Add(page);

            var items = new List<Ctl>();
            var all = Logical(src, out var moreIcon);
            foreach (var c in all)
            {
                var key = prefix + c.name;
                if (hidden.Contains(key))
                {
                    removed++;
                    continue;
                }
                var cc = Copy(c);
                if (c.type == Ctl.ControlType.SubMenu && c.subMenu != null)
                    cc.subMenu = Build(c.subMenu, key + "/", hidden, done, created, ref removed);
                items.Add(cc);
            }
            Pack(page, items, moreIcon, created, src.Parameters);
            return page;
        }

        static void Pack(VRCExpressionsMenu page, List<Ctl> items, Texture2D moreIcon, List<VRCExpressionsMenu> created,
            VRCExpressionParameters prms)
        {
            var cur = page;
            int idx = 0;
            while (true)
            {
                cur.controls = new List<Ctl>();
                int remain = items.Count - idx;
                if (remain <= PageMax)
                {
                    cur.controls.AddRange(items.Skip(idx));
                    return;
                }
                cur.controls.AddRange(items.Skip(idx).Take(PageMax - 1));
                idx += PageMax - 1;
                var next = ScriptableObject.CreateInstance<VRCExpressionsMenu>();
                next.name = page.name + "_" + MoreName;
                next.Parameters = prms;
                created.Add(next);
                cur.controls.Add(new Ctl { name = MoreName, icon = moreIcon, type = Ctl.ControlType.SubMenu, subMenu = next });
                cur = next;
            }
        }
    }
}
