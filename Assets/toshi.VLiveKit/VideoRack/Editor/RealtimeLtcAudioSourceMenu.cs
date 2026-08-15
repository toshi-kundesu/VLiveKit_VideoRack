#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;
using VLiveKit.VideoRack;

namespace VLiveKit.VideoRack.Editor
{
    internal static class RealtimeLtcAudioSourceMenu
    {
        [MenuItem("toshi/VLiveKit/VideoRack/Create Realtime LTC Audio Source")]
        [MenuItem("GameObject/VLiveKit/VideoRack/Realtime LTC Audio Source", false, 10)]
        private static void CreateRealtimeLtcAudioSource()
        {
            var root = new GameObject("Realtime LTC Audio Source");
            Undo.RegisterCreatedObjectUndo(root, "Create Realtime LTC Audio Source");

            var audioSource = Undo.AddComponent<AudioSource>(root);
            audioSource.playOnAwake = false;
            audioSource.loop = false;
            audioSource.spatialBlend = 0f;

            Undo.AddComponent<RealtimeLtcAudioSource>(root);
            Selection.activeGameObject = root;
        }
    }
}
#endif
