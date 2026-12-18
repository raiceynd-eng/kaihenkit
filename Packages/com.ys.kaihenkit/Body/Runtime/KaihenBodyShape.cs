using System;
using System.Collections.Generic;
using UnityEngine;

namespace KaihenKit.Body
{
    /// <summary>
    /// かんたん体型の設定と、変える前の状態（いつでも元に戻せるように）。アップロードには含まれない。
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("改変キット/かんたん体型の記録")]
    public class KaihenBodyShape : MonoBehaviour, VRC.SDKBase.IEditorOnly
    {
        [Serializable]
        public class Value
        {
            public string id;
            public float v;
        }

        [Serializable]
        public class OrigTransform
        {
            public Transform t;
            public Vector3 pos;
            public Vector3 scale;
        }

        [Serializable]
        public class OrigAdjuster
        {
            public Transform t;
            public bool existed;
            public Vector3 scale;
        }

        public List<Value> values = new List<Value>();
        public List<OrigTransform> transforms = new List<OrigTransform>();
        public List<OrigAdjuster> adjusters = new List<OrigAdjuster>();

        public bool floorFix = true;      // 脚の長さなどを変えたら、足を床に合わせる
        public bool viewFix = true;       // 目の高さが変わったら、ビューポイントも合わせる
        public bool syncOutfits = true;   // 着せている衣装の骨にも同じ変更をする

        public List<Transform> followFitted = new List<Transform>();   // 体型に合わせ済みの衣装・髪（MA Merge Armature / Bone Proxy）
        public int followVer;             // 1: followFitted を使う版

        public bool hasBase;
        public float baseFloorY;          // 変える前の足の一番下（アバターのローカル Y）
        public Vector3 baseEyeLocal;      // 変える前の目の位置（アバターのローカル）
        public Vector3 baseView;          // 変える前のビューポイント
    }
}
