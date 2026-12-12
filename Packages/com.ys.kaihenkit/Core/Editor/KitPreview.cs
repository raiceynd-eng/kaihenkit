// Scene previews of every tool (faces, outfits, body shape, materials) are put back before the scene is saved,
// before Play mode starts and before an avatar build, so a preview never ends up in the scene file or in an upload.
using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
#if KAIHEN_VRCBASE
using VRC.SDKBase.Editor.BuildPipeline;
#endif

namespace KaihenKit.Core
{
    public static class KitPreview
    {
        /// <summary>Windows subscribe while they are open and put their scene preview back here</summary>
        public static event Action EndAll;

        [InitializeOnLoadMethod]
        static void Init()
        {
            EditorSceneManager.sceneSaving += OnSceneSaving;
            EditorApplication.playModeStateChanged += OnPlayMode;
        }

        static void OnSceneSaving(UnityEngine.SceneManagement.Scene scene, string path) => End();

        static void OnPlayMode(PlayModeStateChange s)
        {
            if (s == PlayModeStateChange.ExitingEditMode) End();
        }

        /// <summary>Put every preview back (the face preview too, even when no window is open)</summary>
        public static void End()
        {
            var all = EndAll;
            if (all != null)
                foreach (Action a in all.GetInvocationList())
                {
                    try { a(); }
                    catch (Exception e) { Debug.LogException(e); }
                }
            if (FacePose.Current != null) FacePose.Stop();
        }
    }

#if KAIHEN_VRCBASE
    /// <summary>Before an avatar build: end the previews, so the uploaded avatar has the real look</summary>
    class KitPreviewBuildHook : IVRCSDKBuildRequestedCallback
    {
        public int callbackOrder => -2000;

        // Newer SDKs call this overload (with a default body in the interface); implement it so no default is needed
        public bool OnBuildRequested(VRCSDKRequestedBuildType requestedBuildType, BuildTarget buildTarget) => OnBuildRequested(requestedBuildType);

        public bool OnBuildRequested(VRCSDKRequestedBuildType requestedBuildType)
        {
            if (requestedBuildType == VRCSDKRequestedBuildType.Avatar) KitPreview.End();
            return true;
        }
    }
#endif
}
