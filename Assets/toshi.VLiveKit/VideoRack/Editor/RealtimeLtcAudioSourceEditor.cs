#if UNITY_EDITOR
using UnityEditor;
using VLiveKit.VideoRack;

namespace VLiveKit.VideoRack.Editor
{
    [CustomEditor(typeof(RealtimeLtcAudioSource))]
    internal sealed class RealtimeLtcAudioSourceEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();

            var source = (RealtimeLtcAudioSource)target;
            EditorGUILayout.Space(6);
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.TextField("Current LTC", source.CurrentTimecode);
                EditorGUILayout.DoubleField("Resolved FPS", source.FrameRate);
                EditorGUILayout.Toggle("Resolved Drop Frame", source.IsDropFrame);
                EditorGUILayout.Toggle("Audio Playing", source.IsPlaying);
            }

            if (EditorApplication.isPlaying)
                Repaint();
        }
    }
}
#endif
