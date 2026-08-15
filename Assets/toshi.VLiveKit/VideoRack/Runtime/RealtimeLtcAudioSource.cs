using System;
using System.Globalization;
using System.Threading;
using UnityEngine;
using UnityEngine.Playables;

namespace VLiveKit.VideoRack
{
    [RequireComponent(typeof(AudioSource))]
    [AddComponentMenu("VLiveKit/VideoRack/Realtime LTC Audio Source")]
    public sealed class RealtimeLtcAudioSource : MonoBehaviour
    {
        public enum FrameRatePreset
        {
            Fps23976,
            Fps24,
            Fps25,
            Fps2997DropFrame,
            Fps2997NonDrop,
            Fps30
        }

        public enum TimeSourceMode
        {
            FreeRun,
            PlayableDirector
        }

        [Header("Timecode")]
        [SerializeField] private FrameRatePreset frameRate = FrameRatePreset.Fps30;
        [SerializeField] private string startTimecode = "00:00:00:00";
        [SerializeField] private TimeSourceMode timeSource = TimeSourceMode.FreeRun;
        [SerializeField] private PlayableDirector playableDirector;
        [SerializeField] private bool outputOnlyWhenDirectorPlaying = true;

        [Header("Audio")]
        [SerializeField, Range(0.05f, 1f)] private float level = 0.8f;
        [SerializeField] private bool playOnEnable = true;

        private const string SyncWord = "0011111111111101";
        private const int BitsPerFrame = 80;
        private const int GeneratedClipSeconds = 60 * 60 * 12;

        private readonly object syncRoot = new object();
        private readonly bool[] frameBits = new bool[BitsPerFrame];
        private readonly int[] prefixOneCounts = new int[BitsPerFrame + 1];

        private AudioSource audioSource;
        private AudioClip generatedClip;
        private long sampleCursor;
        private int clipSampleRate;
        private int cachedFrameOffset = int.MinValue;
        private int cachedFrameOneCount;
        private int previousFrameOnesParity;
        private string currentTimecode = "00:00:00:00";

        private double cachedFrameRate;
        private int cachedNominalRate;
        private bool cachedDropFrame;
        private int cachedStartFrameNumber;
        private double directorSecondsSnapshot;
        private long directorSampleCursorSnapshot;
        private bool directorOutputEnabled = true;

        public string CurrentTimecode => currentTimecode;
        public double FrameRate => cachedFrameRate;
        public bool IsDropFrame => cachedDropFrame;
        public bool IsPlaying => audioSource != null && audioSource.isPlaying;

        private void OnEnable()
        {
            RefreshConfiguration();
            EnsureAudioSource();
            CreateStreamingClip();

            if (Application.isPlaying && playOnEnable)
                Play();
        }

        private void OnDisable()
        {
            Stop();
            DestroyStreamingClip();
        }

        private void OnValidate()
        {
            level = Mathf.Clamp(level, 0.05f, 1f);
            RefreshConfiguration();
        }

        private void Update()
        {
            var cursor = Interlocked.Read(ref sampleCursor);
            if (timeSource == TimeSourceMode.PlayableDirector)
            {
                lock (syncRoot)
                {
                    if (playableDirector != null)
                    {
                        directorSecondsSnapshot = Math.Max(0d, playableDirector.time);
                        directorSampleCursorSnapshot = cursor;
                        directorOutputEnabled = !outputOnlyWhenDirectorPlaying || playableDirector.state == PlayState.Playing;
                    }
                    else
                    {
                        directorSecondsSnapshot = 0d;
                        directorSampleCursorSnapshot = cursor;
                        directorOutputEnabled = false;
                    }

                    currentTimecode = BuildTimecodeForSeconds(directorSecondsSnapshot);
                }

                return;
            }

            currentTimecode = BuildTimecodeForSeconds(clipSampleRate > 0 ? cursor / (double)clipSampleRate : 0d);
        }

        [ContextMenu("Play LTC")]
        public void Play()
        {
            EnsureAudioSource();
            if (audioSource == null)
                return;

            if (generatedClip == null)
                CreateStreamingClip();

            Interlocked.Exchange(ref sampleCursor, 0);
            cachedFrameOffset = int.MinValue;
            previousFrameOnesParity = 0;
            audioSource.Play();
        }

        [ContextMenu("Stop LTC")]
        public void Stop()
        {
            if (audioSource != null)
                audioSource.Stop();

            Interlocked.Exchange(ref sampleCursor, 0);
            cachedFrameOffset = int.MinValue;
            previousFrameOnesParity = 0;
        }

        [ContextMenu("Restart LTC")]
        public void Restart()
        {
            Stop();
            Play();
        }

        private void EnsureAudioSource()
        {
            if (audioSource == null)
                audioSource = GetComponent<AudioSource>();

            if (audioSource == null)
                return;

            audioSource.playOnAwake = false;
            audioSource.loop = false;
            audioSource.spatialBlend = 0f;
        }

        private void CreateStreamingClip()
        {
            DestroyStreamingClip();

            clipSampleRate = Math.Max(8000, AudioSettings.outputSampleRate);
            var clipSamples = (int)Math.Min((long)GeneratedClipSeconds * clipSampleRate, int.MaxValue - 1L);
            generatedClip = AudioClip.Create("Realtime LTC", clipSamples, 1, clipSampleRate, true, OnAudioRead, OnAudioSetPosition);
            generatedClip.hideFlags = HideFlags.HideAndDontSave;

            EnsureAudioSource();
            if (audioSource != null)
                audioSource.clip = generatedClip;
        }

        private void DestroyStreamingClip()
        {
            if (audioSource != null && audioSource.clip == generatedClip)
                audioSource.clip = null;

            if (generatedClip == null)
                return;

            if (Application.isPlaying)
                Destroy(generatedClip);
            else
                DestroyImmediate(generatedClip);

            generatedClip = null;
        }

        private void OnAudioSetPosition(int newPosition)
        {
            Interlocked.Exchange(ref sampleCursor, newPosition);
            cachedFrameOffset = int.MinValue;
            previousFrameOnesParity = 0;
        }

        private void OnAudioRead(float[] data)
        {
            var localSampleCursor = Interlocked.Read(ref sampleCursor);
            var outputEnabled = true;
            var directorSeconds = 0d;
            var directorSampleCursor = 0L;
            var frameRateSnapshot = cachedFrameRate;
            var nominalRateSnapshot = cachedNominalRate;
            var dropFrameSnapshot = cachedDropFrame;
            var startFrameNumberSnapshot = cachedStartFrameNumber;
            var levelSnapshot = level;

            lock (syncRoot)
            {
                if (timeSource == TimeSourceMode.PlayableDirector)
                {
                    outputEnabled = directorOutputEnabled;
                    directorSeconds = directorSecondsSnapshot;
                    directorSampleCursor = directorSampleCursorSnapshot;
                }
            }

            for (var i = 0; i < data.Length; i++)
            {
                var monoSampleIndex = localSampleCursor + i;
                var seconds = timeSource == TimeSourceMode.PlayableDirector
                    ? directorSeconds + (monoSampleIndex - directorSampleCursor) / (double)Math.Max(1, clipSampleRate)
                    : monoSampleIndex / (double)Math.Max(1, clipSampleRate);

                data[i] = outputEnabled
                    ? EvaluateLtcSample(seconds, frameRateSnapshot, nominalRateSnapshot, dropFrameSnapshot, startFrameNumberSnapshot, levelSnapshot)
                    : 0f;
            }

            Interlocked.Add(ref sampleCursor, data.Length);
        }

        private float EvaluateLtcSample(
            double seconds,
            double frameRateValue,
            int nominalRate,
            bool dropFrame,
            int startFrameNumber,
            float outputLevel)
        {
            if (seconds < 0d || frameRateValue <= 0d)
                return 0f;

            var bitPosition = seconds * frameRateValue * BitsPerFrame;
            var globalBitIndex = (long)Math.Floor(bitPosition);
            var bitFraction = bitPosition - globalBitIndex;
            var frameOffset = (int)Math.Max(0L, globalBitIndex / BitsPerFrame);
            var bitIndex = (int)(globalBitIndex % BitsPerFrame);

            EnsureFrameCache(frameOffset, startFrameNumber, frameRateValue, nominalRate, dropFrame);

            var transitionParity = (int)((globalBitIndex + 1L) & 1L);
            transitionParity ^= previousFrameOnesParity;
            transitionParity ^= prefixOneCounts[bitIndex] & 1;
            if (frameBits[bitIndex] && bitFraction >= 0.5d)
                transitionParity ^= 1;

            return transitionParity == 0 ? -outputLevel : outputLevel;
        }

        private void EnsureFrameCache(int frameOffset, int startFrameNumber, double frameRateValue, int nominalRate, bool dropFrame)
        {
            if (cachedFrameOffset == frameOffset)
                return;

            if (cachedFrameOffset == frameOffset - 1)
            {
                previousFrameOnesParity ^= cachedFrameOneCount & 1;
            }
            else
            {
                // LTC receivers are polarity-insensitive; after a seek we prefer an immediate phase reset over
                // walking every skipped frame on Unity's audio thread.
                previousFrameOnesParity = 0;
            }

            var timecode = LtcRuntimeTimecode.FromFrameNumber(startFrameNumber + frameOffset, frameRateValue, dropFrame);
            BuildFrameBits(timecode, nominalRate, frameBits, prefixOneCounts, out cachedFrameOneCount);
            cachedFrameOffset = frameOffset;
        }

        private string BuildTimecodeForSeconds(double seconds)
        {
            var frameOffset = (int)Math.Max(0d, Math.Floor(seconds * Math.Max(1d, cachedFrameRate)));
            return LtcRuntimeTimecode.FromFrameNumber(cachedStartFrameNumber + frameOffset, cachedFrameRate, cachedDropFrame).ToString();
        }

        private void RefreshConfiguration()
        {
            cachedFrameRate = GetFrameRate(frameRate);
            cachedNominalRate = GetNominalRate(frameRate);
            cachedDropFrame = IsDropFramePreset(frameRate);

            if (!LtcRuntimeTimecode.TryParse(startTimecode, cachedNominalRate, cachedDropFrame, out var parsed))
                parsed = new LtcRuntimeTimecode(0, 0, 0, 0, cachedDropFrame);

            cachedStartFrameNumber = parsed.ToFrameNumber(cachedNominalRate);
            currentTimecode = parsed.ToString();
        }

        private static void BuildFrameBits(
            LtcRuntimeTimecode timecode,
            int nominalRate,
            bool[] bits,
            int[] prefixCounts,
            out int oneCount)
        {
            Array.Clear(bits, 0, bits.Length);

            WriteBcd(bits, 0, 4, timecode.Frames % 10);
            WriteBcd(bits, 8, 2, timecode.Frames / 10);
            bits[10] = timecode.DropFrame;

            WriteBcd(bits, 16, 4, timecode.Seconds % 10);
            WriteBcd(bits, 24, 3, timecode.Seconds / 10);
            WriteBcd(bits, 32, 4, timecode.Minutes % 10);
            WriteBcd(bits, 40, 3, timecode.Minutes / 10);
            WriteBcd(bits, 48, 4, timecode.Hours % 10);
            WriteBcd(bits, 56, 2, timecode.Hours / 10);

            for (var i = 0; i < SyncWord.Length; i++)
                bits[64 + i] = SyncWord[i] == '1';

            ApplyPolarityCorrection(bits, nominalRate);

            oneCount = 0;
            prefixCounts[0] = 0;
            for (var i = 0; i < bits.Length; i++)
            {
                if (bits[i])
                    oneCount++;

                prefixCounts[i + 1] = oneCount;
            }
        }

        private static void ApplyPolarityCorrection(bool[] bits, int nominalRate)
        {
            var correctionBit = nominalRate == 25 ? 59 : 27;
            var zeroCount = 0;
            for (var i = 0; i < 64; i++)
            {
                if (i == correctionBit)
                    continue;

                if (!bits[i])
                    zeroCount++;
            }

            bits[correctionBit] = zeroCount % 2 != 0;
        }

        private static void WriteBcd(bool[] bits, int start, int count, int value)
        {
            for (var i = 0; i < count; i++)
                bits[start + i] = (value & (1 << i)) != 0;
        }

        private static double GetFrameRate(FrameRatePreset preset)
        {
            switch (preset)
            {
                case FrameRatePreset.Fps23976:
                    return 24000d / 1001d;
                case FrameRatePreset.Fps24:
                    return 24d;
                case FrameRatePreset.Fps25:
                    return 25d;
                case FrameRatePreset.Fps2997DropFrame:
                case FrameRatePreset.Fps2997NonDrop:
                    return 30000d / 1001d;
                default:
                    return 30d;
            }
        }

        private static int GetNominalRate(FrameRatePreset preset)
        {
            switch (preset)
            {
                case FrameRatePreset.Fps23976:
                case FrameRatePreset.Fps24:
                    return 24;
                case FrameRatePreset.Fps25:
                    return 25;
                default:
                    return 30;
            }
        }

        private static bool IsDropFramePreset(FrameRatePreset preset)
        {
            return preset == FrameRatePreset.Fps2997DropFrame;
        }

        private readonly struct LtcRuntimeTimecode
        {
            public readonly int Hours;
            public readonly int Minutes;
            public readonly int Seconds;
            public readonly int Frames;
            public readonly bool DropFrame;

            public LtcRuntimeTimecode(int hours, int minutes, int seconds, int frames, bool dropFrame)
            {
                Hours = hours;
                Minutes = minutes;
                Seconds = seconds;
                Frames = frames;
                DropFrame = dropFrame;
            }

            public int ToFrameNumber(int nominalRate)
            {
                var frameNumber = (((Hours * 60 + Minutes) * 60 + Seconds) * nominalRate) + Frames;
                if (!DropFrame)
                    return frameNumber;

                var dropFrames = GetDropFrameCount(nominalRate);
                if (dropFrames == 0)
                    return frameNumber;

                var totalMinutes = Hours * 60 + Minutes;
                return frameNumber - dropFrames * (totalMinutes - totalMinutes / 10);
            }

            public static LtcRuntimeTimecode FromFrameNumber(int frameNumber, double frameRateValue, bool dropFrame)
            {
                var nominalRate = Math.Max(1, (int)Math.Round(frameRateValue));
                frameNumber = Math.Max(0, frameNumber);

                var dropFrames = dropFrame ? GetDropFrameCount(nominalRate) : 0;
                if (dropFrames > 0)
                {
                    var framesPer10Minutes = nominalRate * 60 * 10 - dropFrames * 9;
                    var framesPerMinute = nominalRate * 60 - dropFrames;
                    var framesPer24Hours = nominalRate * 60 * 60 * 24 - dropFrames * 54 * 24;

                    frameNumber %= framesPer24Hours;
                    var tenMinuteBlock = frameNumber / framesPer10Minutes;
                    var remainingFrames = frameNumber % framesPer10Minutes;
                    frameNumber += dropFrames * 9 * tenMinuteBlock;
                    if (remainingFrames > dropFrames)
                        frameNumber += dropFrames * ((remainingFrames - dropFrames) / framesPerMinute);
                }

                var totalSeconds = frameNumber / nominalRate;
                var frames = frameNumber % nominalRate;
                var seconds = totalSeconds % 60;
                var totalMinutes = totalSeconds / 60;
                var minutes = totalMinutes % 60;
                var hours = (totalMinutes / 60) % 24;
                return new LtcRuntimeTimecode(hours, minutes, seconds, frames, dropFrame);
            }

            public static bool TryParse(string value, int nominalRate, bool dropFrame, out LtcRuntimeTimecode timecode)
            {
                timecode = new LtcRuntimeTimecode(0, 0, 0, 0, dropFrame);
                if (string.IsNullOrWhiteSpace(value))
                    return false;

                var parts = value.Trim().Split(':', ';');
                if (parts.Length != 4)
                    return false;

                if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours) ||
                    !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) ||
                    !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) ||
                    !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var frames))
                {
                    return false;
                }

                if (hours < 0 || hours >= 24 ||
                    minutes < 0 || minutes >= 60 ||
                    seconds < 0 || seconds >= 60 ||
                    frames < 0 || frames >= nominalRate)
                {
                    return false;
                }

                var dropFrames = dropFrame ? GetDropFrameCount(nominalRate) : 0;
                if (dropFrames > 0 && seconds == 0 && minutes % 10 != 0 && frames < dropFrames)
                    return false;

                timecode = new LtcRuntimeTimecode(hours, minutes, seconds, frames, dropFrame);
                return true;
            }

            public override string ToString()
            {
                var separator = DropFrame ? ";" : ":";
                return string.Format(CultureInfo.InvariantCulture, "{0:D2}:{1:D2}:{2:D2}{3}{4:D2}", Hours, Minutes, Seconds, separator, Frames);
            }

            private static int GetDropFrameCount(int nominalRate)
            {
                return nominalRate == 30 ? 2 : 0;
            }
        }
    }
}
