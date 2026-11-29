using System;
using System.Collections.Generic;
using UnityEngine;

namespace KaihenKit.Parts
{
    /// <summary>
    /// パーツ組み合わせで「使わない」にした物の元の状態を覚えておく（いつでも元に戻せるように）。
    /// アップロードには含まれない。
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("改変キット/パーツ組み合わせの記録")]
    public class KaihenPartsMix : MonoBehaviour, VRC.SDKBase.IEditorOnly
    {
        [Serializable]
        public class ChangedObject
        {
            public GameObject target;
            public string tag;
            public bool active;
        }

        [Serializable]
        public class ChangedComponent
        {
            public Behaviour target;
            public bool enabled;
        }

        [Serializable]
        public class ChangedRenderer
        {
            public Renderer target;
            public bool enabled;
        }

        [Tooltip("残したパーツ")]
        public List<Renderer> kept = new List<Renderer>();

        public List<ChangedObject> objects = new List<ChangedObject>();
        public List<ChangedComponent> components = new List<ChangedComponent>();
        public List<ChangedRenderer> renderers = new List<ChangedRenderer>();
    }
}
