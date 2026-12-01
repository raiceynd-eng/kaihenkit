// 改変キットの版と、新しい版があるかの確認（GitHub の VPM リポジトリを1日1回見る。失敗しても何も出さない）
#if UNITY_EDITOR
using System;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;

namespace KaihenKit.Core
{
    public static class KitVersion
    {
        public const string RepoUrl = "https://raw.githubusercontent.com/raiceynd-eng/kaihenkit/main/index.json";
        const string PrefLast = "KaihenKit.UpdateCheck.Last";
        const string PrefLatest = "KaihenKit.UpdateCheck.Latest";
        const string PackageName = "com.ys.kaihenkit";

        static string s_current;
        static bool s_currentDone;
        static UnityWebRequestAsyncOperation s_op;

        /// <summary>今入っている版（VCC で入れていない場合は null）</summary>
        public static string Current
        {
            get
            {
                if (s_currentDone) return s_current;
                s_currentDone = true;
                try
                {
                    var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(KitVersion).Assembly);
                    s_current = info != null ? info.version : null;
                }
                catch
                {
                    s_current = null;
                }
                return s_current;
            }
        }

        /// <summary>前回確認したときの最新版</summary>
        public static string Latest => EditorPrefs.GetString(PrefLatest, "");

        /// <summary>新しい版がある</summary>
        public static bool HasUpdate => !string.IsNullOrEmpty(Current) && !string.IsNullOrEmpty(Latest) && Compare(Latest, Current) > 0;

        public static event Action Checked;

        /// <summary>1日1回（force なら今すぐ）確認する</summary>
        public static void CheckIfDue(bool force = false)
        {
            if (s_op != null) return;
            if (!force)
            {
                long.TryParse(EditorPrefs.GetString(PrefLast, "0"), out var last);
                if (DateTime.UtcNow.Ticks - last < TimeSpan.TicksPerDay) return;
            }
            EditorPrefs.SetString(PrefLast, DateTime.UtcNow.Ticks.ToString());
            try
            {
                var req = UnityWebRequest.Get(RepoUrl);
                req.timeout = 10;
                s_op = req.SendWebRequest();
                s_op.completed += _ =>
                {
                    try
                    {
                        if (req.result == UnityWebRequest.Result.Success)
                        {
                            var best = FindLatest(req.downloadHandler.text);
                            if (!string.IsNullOrEmpty(best)) EditorPrefs.SetString(PrefLatest, best);
                        }
                    }
                    catch
                    {
                        // 確認できなくても気にしない
                    }
                    finally
                    {
                        req.Dispose();
                        s_op = null;
                        Checked?.Invoke();
                    }
                };
            }
            catch
            {
                s_op = null;
            }
        }

        static string FindLatest(string json)
        {
            // "com.ys.kaihenkit" の "versions" の中の "x.y.z": { を全部拾って、いちばん新しいもの
            int i = json.IndexOf("\"" + PackageName + "\"", StringComparison.Ordinal);
            if (i < 0) return null;
            string best = null;
            foreach (Match m in Regex.Matches(json.Substring(i), "\"(\\d+\\.\\d+\\.\\d+)\"\\s*:\\s*\\{"))
            {
                var v = m.Groups[1].Value;
                if (best == null || Compare(v, best) > 0) best = v;
            }
            return best;
        }

        /// <summary>a が新しければ正、同じなら 0</summary>
        public static int Compare(string a, string b)
        {
            var pa = Parts(a);
            var pb = Parts(b);
            for (int i = 0; i < 3; i++)
                if (pa[i] != pb[i]) return pa[i].CompareTo(pb[i]);
            return 0;
        }

        static int[] Parts(string v)
        {
            var r = new int[3];
            var m = Regex.Match(v ?? "", "(\\d+)(?:\\.(\\d+))?(?:\\.(\\d+))?");
            for (int i = 0; i < 3; i++)
                if (m.Success && m.Groups[i + 1].Success) int.TryParse(m.Groups[i + 1].Value, out r[i]);
            return r;
        }
    }
}
#endif
