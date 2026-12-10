using System;
using System.Collections.Generic;
using UnityEngine;

namespace KaihenKit.FaceAnim
{
    /// <summary>
    /// MMD 対応の設定。MMD ワールドで表情が動かない原因を、アップロード時に直す（元のファイルは変えない）。
    /// アップロードには含まれない。
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("改変キット/MMD 対応の設定")]
    public class KaihenMmdSetup : MonoBehaviour, VRC.SDKBase.IEditorOnly
    {
        [Serializable]
        public class Morph
        {
            public string mmd;          // MMD のキー名（あ・まばたき …）
            public string source = "";  // 元にするアバターのキー（空なら作らない）
            [Range(0f, 1f)] public float weight = 1f;
        }

        public List<Morph> morphs = new List<Morph>();
        public bool addMissing = false;     // 無い MMD のキーを、似たキーから作る（キーがあるアバターでは不要）
        public bool faceAsBody = true;      // 顔メッシュがアバター直下の「Body」でなければ、アップロード時にそうする
        public bool stopFaceLayers = true;  // 顔を動かす FX レイヤーを、MMD ワールドでは止める
        public bool splitTracking = true;   // 口パク・まばたきが MMD のキーそのものを使っていたら、別のキー（コピー）に分ける
    }
}
