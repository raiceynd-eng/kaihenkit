using System;
using System.Collections.Generic;
using UnityEngine;

namespace KaihenKit.FaceAnim
{
    /// <summary>
    /// MMD 対応の設定。アップロード時に、顔メッシュのコピーへ MMD 用のシェイプキー（あ・まばたき など）を足す。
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
        public bool faceAsBody = true;      // 顔メッシュがアバター直下の「Body」でなければ、アップロード時にそうする
        public bool stopFaceLayers = true;  // 顔を動かす FX レイヤーを、MMD ワールドでは止める
    }
}
