using System.Collections.Generic;
using UnityEngine;

namespace KaihenKit.MenuTools
{
    /// <summary>
    /// アップロード時だけメニュー項目を隠す／ギミックを外すための設定。
    /// 元のメニューやオブジェクトは一切書き換えない（ビルド中の複製にだけ適用される）。
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("改変キット/メニュー非表示（非破壊）")]
    public class KaihenMenuHider : MonoBehaviour, VRC.SDKBase.IEditorOnly
    {
        [Tooltip("隠すメニュー項目のパス（例: 衣装/上着）。サブメニューを指定すると中身ごと隠れます。")]
        public List<string> hiddenPaths = new List<string>();

        [Tooltip("アップロード時に丸ごと取り除くギミック（シーン上のオブジェクトはそのまま残ります）")]
        public List<GameObject> removedObjects = new List<GameObject>();
    }
}
