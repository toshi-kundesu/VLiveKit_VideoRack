#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace VLiveKit.VideoRack.Editor
{
    public sealed class LtcAudioGeneratorWindow : EditorWindow
    {
        private const string WindowTitle = "LTC Audio Generator";
        private const string DefaultFolder = "Assets/VLiveKitGenerated/VideoRack/LTC";

        private static readonly RateOption[] RateOptions =
        {
            new RateOption("23.976 fps", 24000f / 1001f, false),
            new RateOption("24 fps", 24f, false),
            new RateOption("25 fps", 25f, false),
            new RateOption("29.97 fps DF", 30000f / 1001f, true),
            new RateOption("29.97 fps NDF", 30000f / 1001f, false),
            new RateOption("30 fps", 30f, false)
        };

        private static readonly int[] SampleRates = { 48000, 44100 };
        private static readonly string[] SampleRateNames = { "48 kHz", "44.1 kHz" };
        private static readonly string[] ChannelNames = { "Mono", "Stereo" };

        private string startTimecode = "00:00:00:00";
        private float durationSeconds = 60f;
        private int rateIndex = 5;
        private int sampleRateIndex;
        private int channelIndex;
        private float level = 0.8f;
        private string outputPath = string.Empty;
        private bool overwrite = true;
        private bool revealOnComplete = true;
        private Vector2 scroll;
        private string statusMessage = "Ready";
        private readonly List<string> logLines = new List<string>();

        [MenuItem("toshi/VLiveKit/VideoRack/LTC Audio Generator")]
        public static void Open()
        {
            GetWindow<LtcAudioGeneratorWindow>(WindowTitle);
        }

        private void OnEnable()
        {
            if (string.IsNullOrEmpty(outputPath))
                outputPath = BuildDefaultOutputPath();
        }

        private void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);
            DrawHeader();

            using (new EditorGUILayout.VerticalScope(VideoRackEditorUI.Panel))
            {
                DrawSectionTitle("Timecode");
                rateIndex = EditorGUILayout.Popup(new GUIContent("Frame Rate", "LTC codeword rate."), rateIndex, GetRateNames());
                startTimecode = EditorGUILayout.TextField(new GUIContent("Start", "HH:MM:SS:FF or HH:MM:SS;FF."), startTimecode);
                durationSeconds = Mathf.Max(1f / CurrentRate.FrameRate, EditorGUILayout.FloatField(new GUIContent("Duration Seconds", "The output is rounded up to complete LTC frames."), durationSeconds));
                DrawHint("Drop-frame is enabled by the selected frame-rate preset. User bits are written as zero.");
            }

            using (new EditorGUILayout.VerticalScope(VideoRackEditorUI.Panel))
            {
                DrawSectionTitle("Audio");
                sampleRateIndex = EditorGUILayout.Popup(new GUIContent("Sample Rate", "WAV PCM sample rate."), sampleRateIndex, SampleRateNames);
                channelIndex = EditorGUILayout.Popup(new GUIContent("Channels", "Stereo writes the same LTC signal to both channels."), channelIndex, ChannelNames);
                level = EditorGUILayout.Slider(new GUIContent("Level", "Peak sample level before 16-bit PCM conversion."), level, 0.05f, 1f);
            }

            using (new EditorGUILayout.VerticalScope(VideoRackEditorUI.Panel))
            {
                DrawSectionTitle("Output");
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.TextField("WAV", outputPath);
                    if (GUILayout.Button("Change", GUILayout.Width(86)))
                        SelectOutput();
                }

                overwrite = EditorGUILayout.Toggle("Overwrite Output", overwrite);
                revealOnComplete = EditorGUILayout.Toggle("Reveal On Complete", revealOnComplete);
                VideoRackEditorUI.DrawStatus(statusMessage);

                GUILayout.Space(6);
                if (GUILayout.Button("Generate LTC WAV", VideoRackEditorUI.PrimaryButton, GUILayout.Height(30)))
                    Generate();
            }

            using (new EditorGUILayout.VerticalScope(VideoRackEditorUI.Panel))
            {
                DrawSectionTitle("Log");
                EditorGUILayout.TextArea(string.Join("\n", logLines), VideoRackEditorUI.Log, GUILayout.MinHeight(140));
            }

            EditorGUILayout.EndScrollView();
        }

        private void SelectOutput()
        {
            var directory = string.IsNullOrEmpty(outputPath)
                ? Path.GetDirectoryName(BuildDefaultOutputPath())
                : Path.GetDirectoryName(outputPath);
            var fileName = string.IsNullOrEmpty(outputPath)
                ? Path.GetFileNameWithoutExtension(BuildDefaultOutputPath())
                : Path.GetFileNameWithoutExtension(outputPath);

            var path = EditorUtility.SaveFilePanel("Save LTC WAV", directory, fileName, "wav");
            if (!string.IsNullOrEmpty(path))
            {
                outputPath = path;
                statusMessage = "Output path set.";
            }
        }

        private void Generate()
        {
            var rate = CurrentRate;
            if (!LtcTimecode.TryParse(startTimecode, rate.FrameRate, rate.DropFrame, out var parsedStart))
            {
                statusMessage = "Start timecode is invalid for the selected frame rate.";
                VideoRackEditorUI.ShowNotification(this, "Invalid timecode");
                return;
            }

            if (string.IsNullOrEmpty(outputPath))
                outputPath = BuildDefaultOutputPath();

            if (File.Exists(outputPath) && !overwrite)
            {
                statusMessage = "Output already exists and overwrite is disabled.";
                VideoRackEditorUI.ShowNotification(this, "Output exists");
                return;
            }

            var directory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            try
            {
                var sampleRate = SampleRates[Mathf.Clamp(sampleRateIndex, 0, SampleRates.Length - 1)];
                var channels = channelIndex + 1;
                var encoder = new LtcEncoder();
                var samples = encoder.GenerateSamples(
                    parsedStart,
                    rate.FrameRate,
                    durationSeconds,
                    sampleRate,
                    channels,
                    level,
                    out var generatedFrames,
                    out var endTimecode);

                WavPcmWriter.Write16Bit(outputPath, samples, sampleRate, channels);
                RefreshAssetDatabaseIfNeeded(outputPath);

                var actualSeconds = generatedFrames / (double)rate.FrameRate;
                var decoded = new LtcDecoder().Decode(samples, sampleRate, channels, rate.FrameRate, Mathf.Max(0.01f, level * 0.1f), 8);

                logLines.Clear();
                logLines.Add("Generated: " + outputPath);
                logLines.Add("Start LTC: " + parsedStart);
                logLines.Add("End LTC: " + endTimecode);
                logLines.Add("Frames: " + generatedFrames.ToString(CultureInfo.InvariantCulture));
                logLines.Add("Duration: " + actualSeconds.ToString("0.###", CultureInfo.InvariantCulture) + " sec");
                logLines.Add("Audio: " + sampleRate.ToString(CultureInfo.InvariantCulture) + " Hz, " + channels + " ch, 16-bit PCM");
                logLines.Add(decoded.Count > 0
                    ? "Self-check decoded first LTC: " + decoded[0].Timecode
                    : "Self-check did not decode an LTC frame.");

                statusMessage = "LTC WAV generated.";
                if (revealOnComplete)
                    EditorUtility.RevealInFinder(outputPath);
            }
            catch (Exception exception)
            {
                statusMessage = "Generate failed. See the Console for details.";
                Debug.LogException(exception);
                VideoRackEditorUI.ShowNotification(this, "Generate failed");
            }
        }

        private static void RefreshAssetDatabaseIfNeeded(string path)
        {
            var projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            var fullPath = Path.GetFullPath(path);
            if (fullPath.StartsWith(projectRoot, StringComparison.OrdinalIgnoreCase))
                AssetDatabase.Refresh();
        }

        private static string BuildDefaultOutputPath()
        {
            var projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            return Path.Combine(projectRoot, DefaultFolder, "LTC_00-00-00-00.wav");
        }

        private void DrawHeader()
        {
            VideoRackEditorUI.DrawHeader("LTC Audio Generator", "SMPTE LTC WAV writer", statusMessage);
        }

        private static void DrawSectionTitle(string title)
        {
            VideoRackEditorUI.DrawSectionTitle(title);
        }

        private static void DrawHint(string text)
        {
            VideoRackEditorUI.DrawHint(text);
        }

        private RateOption CurrentRate
        {
            get { return RateOptions[Mathf.Clamp(rateIndex, 0, RateOptions.Length - 1)]; }
        }

        private static string[] GetRateNames()
        {
            var names = new string[RateOptions.Length];
            for (var i = 0; i < RateOptions.Length; i++)
                names[i] = RateOptions[i].Name;

            return names;
        }

        private readonly struct RateOption
        {
            public readonly string Name;
            public readonly float FrameRate;
            public readonly bool DropFrame;

            public RateOption(string name, float frameRate, bool dropFrame)
            {
                Name = name;
                FrameRate = frameRate;
                DropFrame = dropFrame;
            }
        }
    }
}
#endif
