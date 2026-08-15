#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace VLiveKit.VideoRack.Editor
{
    internal struct LtcTimecode
    {
        public readonly int Hours;
        public readonly int Minutes;
        public readonly int Seconds;
        public readonly int Frames;
        public readonly bool DropFrame;

        public LtcTimecode(int hours, int minutes, int seconds, int frames, bool dropFrame)
        {
            Hours = hours;
            Minutes = minutes;
            Seconds = seconds;
            Frames = frames;
            DropFrame = dropFrame;
        }

        public int ToFrameNumber(float frameRate)
        {
            var nominalRate = Mathf.Max(1, Mathf.RoundToInt(frameRate));
            var frameNumber = (((Hours * 60 + Minutes) * 60 + Seconds) * nominalRate) + Frames;
            if (!DropFrame)
                return frameNumber;

            var dropFrames = GetDropFrameCount(nominalRate);
            if (dropFrames == 0)
                return frameNumber;

            var totalMinutes = Hours * 60 + Minutes;
            return frameNumber - dropFrames * (totalMinutes - totalMinutes / 10);
        }

        public static LtcTimecode FromFrameNumber(int frameNumber, float frameRate, bool dropFrame)
        {
            var nominalRate = Mathf.Max(1, Mathf.RoundToInt(frameRate));
            frameNumber = Mathf.Max(0, frameNumber);

            var dropFrames = dropFrame ? GetDropFrameCount(nominalRate) : 0;
            if (dropFrames > 0)
            {
                var framesPer10Minutes = nominalRate * 60 * 10 - dropFrames * 9;
                var framesPerMinute = nominalRate * 60 - dropFrames;
                var framesPer24Hours = (nominalRate * 60 * 60 * 24) - dropFrames * 54 * 24;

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
            return new LtcTimecode(hours, minutes, seconds, frames, dropFrame);
        }

        public static bool TryParse(string value, float frameRate, bool dropFrame, out LtcTimecode timecode)
        {
            timecode = default;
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

            var nominalRate = Mathf.Max(1, Mathf.RoundToInt(frameRate));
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

            timecode = new LtcTimecode(hours, minutes, seconds, frames, dropFrame);
            return true;
        }

        private static int GetDropFrameCount(int nominalRate)
        {
            if (nominalRate == 30)
                return 2;
            if (nominalRate == 60)
                return 4;

            return 0;
        }

        public override string ToString()
        {
            var separator = DropFrame ? ";" : ":";
            return string.Format(CultureInfo.InvariantCulture, "{0:D2}:{1:D2}:{2:D2}{3}{4:D2}", Hours, Minutes, Seconds, separator, Frames);
        }
    }

    internal sealed class LtcEncoder
    {
        private const string SyncWord = "0011111111111101";

        public float[] GenerateSamples(
            LtcTimecode startTimecode,
            float frameRate,
            double durationSeconds,
            int sampleRate,
            int channels,
            float level,
            out int generatedFrames,
            out LtcTimecode endTimecode)
        {
            frameRate = Mathf.Max(1f, frameRate);
            sampleRate = Mathf.Max(8000, sampleRate);
            channels = Mathf.Clamp(channels, 1, 2);
            level = Mathf.Clamp01(level);
            durationSeconds = Math.Max(1d / frameRate, durationSeconds);

            generatedFrames = Math.Max(1, (int)Math.Ceiling(durationSeconds * frameRate));
            var monoSampleCount = Math.Max(1, (int)Math.Round(generatedFrames / (double)frameRate * sampleRate));
            var samples = new float[monoSampleCount * channels];
            var samplesPerBit = sampleRate / ((double)frameRate * 80d);
            var startFrameNumber = startTimecode.ToFrameNumber(frameRate);

            var currentLevel = -level;
            var writeStart = 0;
            endTimecode = startTimecode;

            for (var frameIndex = 0; frameIndex < generatedFrames; frameIndex++)
            {
                var timecode = LtcTimecode.FromFrameNumber(
                    startFrameNumber + frameIndex,
                    frameRate,
                    startTimecode.DropFrame);
                var bits = BuildFrameBits(timecode, Mathf.RoundToInt(frameRate));

                for (var bitIndex = 0; bitIndex < bits.Length; bitIndex++)
                {
                    var globalBitIndex = frameIndex * 80 + bitIndex;
                    currentLevel = -currentLevel;

                    var bitEnd = ClampSampleIndex((globalBitIndex + 1) * samplesPerBit, monoSampleCount);
                    if (bits[bitIndex])
                    {
                        var bitMid = ClampSampleIndex((globalBitIndex + 0.5d) * samplesPerBit, monoSampleCount);
                        Fill(samples, writeStart, bitMid, channels, currentLevel);
                        currentLevel = -currentLevel;
                        Fill(samples, bitMid, bitEnd, channels, currentLevel);
                    }
                    else
                    {
                        Fill(samples, writeStart, bitEnd, channels, currentLevel);
                    }

                    writeStart = bitEnd;
                    if (writeStart >= monoSampleCount)
                        break;
                }

                endTimecode = timecode;
                if (writeStart >= monoSampleCount)
                    break;
            }

            if (writeStart < monoSampleCount)
                Fill(samples, writeStart, monoSampleCount, channels, currentLevel);

            return samples;
        }

        private static bool[] BuildFrameBits(LtcTimecode timecode, int nominalRate)
        {
            var bits = new bool[80];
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
            return bits;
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

        private static int ClampSampleIndex(double sampleIndex, int sampleCount)
        {
            return Mathf.Clamp((int)Math.Round(sampleIndex), 0, sampleCount);
        }

        private static void Fill(float[] samples, int start, int end, int channels, float value)
        {
            start = Mathf.Clamp(start, 0, samples.Length / channels);
            end = Mathf.Clamp(end, start, samples.Length / channels);

            for (var monoIndex = start; monoIndex < end; monoIndex++)
            {
                var sampleIndex = monoIndex * channels;
                for (var channel = 0; channel < channels; channel++)
                    samples[sampleIndex + channel] = value;
            }
        }
    }

    internal static class WavPcmWriter
    {
        public static void Write16Bit(string path, float[] samples, int sampleRate, int channels)
        {
            using (var stream = File.Open(path, FileMode.Create, FileAccess.Write))
            using (var writer = new BinaryWriter(stream))
            {
                var dataSize = samples.Length * 2;
                var byteRate = sampleRate * channels * 2;
                var blockAlign = (short)(channels * 2);

                writer.Write(Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(36 + dataSize);
                writer.Write(Encoding.ASCII.GetBytes("WAVE"));
                writer.Write(Encoding.ASCII.GetBytes("fmt "));
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)channels);
                writer.Write(sampleRate);
                writer.Write(byteRate);
                writer.Write(blockAlign);
                writer.Write((short)16);
                writer.Write(Encoding.ASCII.GetBytes("data"));
                writer.Write(dataSize);

                for (var i = 0; i < samples.Length; i++)
                {
                    var value = Mathf.Clamp(samples[i], -1f, 1f);
                    writer.Write((short)Mathf.RoundToInt(value * 32767f));
                }
            }
        }
    }

    internal struct LtcDecodedFrame
    {
        public readonly LtcTimecode Timecode;
        public readonly long SampleIndex;

        public LtcDecodedFrame(LtcTimecode timecode, long sampleIndex)
        {
            Timecode = timecode;
            SampleIndex = sampleIndex;
        }
    }

    internal sealed class LtcDecoder
    {
        private const string SyncWord = "0011111111111101";

        private readonly StringBuilder bitPattern = new StringBuilder(192);
        private int sameAudioLevelCount;
        private int lastAudioLevel;
        private int lastBitCount;
        private long processedSamples;

        public List<LtcDecodedFrame> Decode(float[] samples, int sampleRate, int channels, float expectedFrameRate, float signalThreshold, int maxFrames)
        {
            var frames = new List<LtcDecodedFrame>();
            if (samples == null || samples.Length == 0 || sampleRate <= 0 || channels <= 0)
                return frames;

            var averageGain = 0f;
            for (var i = 0; i < samples.Length; i += channels)
                averageGain += Mathf.Abs(samples[i]);

            var monoSampleCount = Mathf.Max(1, samples.Length / channels);
            averageGain /= monoSampleCount;
            if (averageGain < signalThreshold)
            {
                processedSamples += monoSampleCount;
                return frames;
            }

            var bitThreshold = Mathf.Max(2, Mathf.RoundToInt(sampleRate / (Mathf.Max(1f, expectedFrameRate) * 103.333f)));
            var pos = 0;
            while (pos < samples.Length)
            {
                var count = CountUntilLevelChange(samples, ref pos, channels);
                if (count <= 0)
                    continue;

                if (count < bitThreshold)
                {
                    if (lastBitCount < bitThreshold)
                    {
                        bitPattern.Append('1');
                        lastBitCount = bitThreshold;
                    }
                    else
                    {
                        lastBitCount = count;
                    }
                }
                else
                {
                    bitPattern.Append('0');
                    lastBitCount = count;
                }

                ExtractFrames(frames, maxFrames);
                if (frames.Count >= maxFrames)
                    break;
            }

            if (bitPattern.Length > 320)
                bitPattern.Remove(0, bitPattern.Length - 160);

            processedSamples += monoSampleCount;
            return frames;
        }

        private int CountUntilLevelChange(float[] data, ref int pos, int channels)
        {
            while (pos < data.Length)
            {
                var sample = data[pos];
                var nowLevel = sample >= 0f ? 1 : -1;
                if (lastAudioLevel != 0 && lastAudioLevel != nowLevel)
                {
                    var count = sameAudioLevelCount;
                    sameAudioLevelCount = 0;
                    lastAudioLevel = nowLevel;
                    return count;
                }

                lastAudioLevel = nowLevel;
                sameAudioLevelCount++;
                pos += channels;
            }

            return -1;
        }

        private void ExtractFrames(List<LtcDecodedFrame> frames, int maxFrames)
        {
            while (bitPattern.Length >= 80 && frames.Count < maxFrames)
            {
                var pattern = bitPattern.ToString();
                var syncPos = pattern.IndexOf(SyncWord, StringComparison.Ordinal);
                if (syncPos < 0)
                    return;

                var frameEnd = syncPos + SyncWord.Length;
                if (frameEnd < 80)
                {
                    bitPattern.Remove(0, frameEnd);
                    continue;
                }

                var frameBits = pattern.Substring(frameEnd - 80, 80);
                bitPattern.Remove(0, frameEnd);
                if (TryDecodeFrame(frameBits, out var timecode))
                    frames.Add(new LtcDecodedFrame(timecode, processedSamples));
            }
        }

        private static bool TryDecodeFrame(string bits, out LtcTimecode timecode)
        {
            var frames = DecodeBits(bits, 0, 4) + DecodeBits(bits, 8, 2) * 10;
            var seconds = DecodeBits(bits, 16, 4) + DecodeBits(bits, 24, 3) * 10;
            var minutes = DecodeBits(bits, 32, 4) + DecodeBits(bits, 40, 3) * 10;
            var hours = DecodeBits(bits, 48, 4) + DecodeBits(bits, 56, 2) * 10;
            var dropFrame = bits[10] == '1';

            var valid = frames < 60 && seconds < 60 && minutes < 60 && hours < 24;
            timecode = new LtcTimecode(hours, minutes, seconds, frames, dropFrame);
            return valid;
        }

        private static int DecodeBits(string bits, int start, int count)
        {
            var value = 0;
            for (var i = 0; i < count; i++)
            {
                if (bits[start + i] == '1')
                    value += 1 << i;
            }

            return value;
        }
    }
}
#endif
