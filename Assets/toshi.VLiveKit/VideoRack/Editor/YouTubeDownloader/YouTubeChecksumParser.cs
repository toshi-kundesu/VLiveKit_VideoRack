#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;

namespace VLiveKit.VideoRack.Editor
{
    internal static class YouTubeChecksumParser
    {
        private const string InvalidChecksumMessage = "The Deno checksum file was not recognized.";

        public static string ParseSingleChecksum(string text, string assetName)
        {
            var lines = ReadNonEmptyLines(text);
            if (lines.Count == 0 || string.IsNullOrWhiteSpace(assetName))
                throw InvalidChecksum();

            return ContainsPowerShellField(lines)
                ? ParsePowerShellChecksum(lines, assetName)
                : ParseLegacyChecksum(lines, assetName);
        }

        private static string ParseLegacyChecksum(IReadOnlyList<string> lines, string assetName)
        {
            if (lines.Count != 1)
                throw InvalidChecksum();

            var line = lines[0];
            string hash;
            if (TryNormalizeSha256(line, out hash))
                return hash;

            if (line.Length <= 64 || !char.IsWhiteSpace(line[64]))
                throw InvalidChecksum();

            var hashText = line.Substring(0, 64);
            if (!TryNormalizeSha256(hashText, out hash))
                throw InvalidChecksum();

            var fileNameText = line.Substring(65).TrimStart();
            if (fileNameText.StartsWith("*", StringComparison.Ordinal))
                fileNameText = fileNameText.Substring(1);

            if (!string.Equals(GetPortableFileName(fileNameText), assetName, StringComparison.Ordinal))
                throw InvalidChecksum();

            return hash;
        }

        private static string ParsePowerShellChecksum(IReadOnlyList<string> lines, string assetName)
        {
            string algorithm = null;
            string hashText = null;
            string path = null;

            for (var i = 0; i < lines.Count; i++)
            {
                string fieldName;
                string fieldValue;
                if (!TrySplitPowerShellField(lines[i], out fieldName, out fieldValue))
                    throw InvalidChecksum();

                if (string.Equals(fieldName, "Algorithm", StringComparison.OrdinalIgnoreCase))
                {
                    if (algorithm != null)
                        throw InvalidChecksum();
                    algorithm = fieldValue;
                }
                else if (string.Equals(fieldName, "Hash", StringComparison.OrdinalIgnoreCase))
                {
                    if (hashText != null)
                        throw InvalidChecksum();
                    hashText = fieldValue;
                }
                else if (string.Equals(fieldName, "Path", StringComparison.OrdinalIgnoreCase))
                {
                    if (path != null)
                        throw InvalidChecksum();
                    path = fieldValue;
                }
                else
                {
                    throw InvalidChecksum();
                }
            }

            string hash;
            if (!string.Equals(algorithm, "SHA256", StringComparison.OrdinalIgnoreCase) ||
                !TryNormalizeSha256(hashText, out hash) ||
                !string.Equals(GetPortableFileName(path), assetName, StringComparison.Ordinal))
            {
                throw InvalidChecksum();
            }

            return hash;
        }

        private static List<string> ReadNonEmptyLines(string text)
        {
            var result = new List<string>();
            var lines = (text ?? string.Empty).Split(
                new[] { '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries);

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (line.Length > 0 && line[0] == '\uFEFF')
                    line = line.Substring(1).TrimStart();

                if (line.Length > 0)
                    result.Add(line);
            }

            return result;
        }

        private static bool ContainsPowerShellField(IReadOnlyList<string> lines)
        {
            for (var i = 0; i < lines.Count; i++)
            {
                string fieldName;
                string fieldValue;
                if (TrySplitPowerShellField(lines[i], out fieldName, out fieldValue) &&
                    IsPowerShellField(fieldName))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsPowerShellField(string fieldName)
        {
            return string.Equals(fieldName, "Algorithm", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(fieldName, "Hash", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(fieldName, "Path", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TrySplitPowerShellField(string line, out string fieldName, out string fieldValue)
        {
            fieldName = null;
            fieldValue = null;

            var colonIndex = line.IndexOf(':');
            if (colonIndex <= 0)
                return false;

            fieldName = line.Substring(0, colonIndex).Trim();
            fieldValue = line.Substring(colonIndex + 1).Trim();
            return fieldName.Length > 0;
        }

        private static bool TryNormalizeSha256(string value, out string normalizedHash)
        {
            normalizedHash = null;
            if (string.IsNullOrEmpty(value) || value.Length != 64)
                return false;

            for (var i = 0; i < value.Length; i++)
            {
                var c = value[i];
                var isHex = (c >= '0' && c <= '9') ||
                            (c >= 'a' && c <= 'f') ||
                            (c >= 'A' && c <= 'F');
                if (!isHex)
                    return false;
            }

            normalizedHash = value.ToLowerInvariant();
            return true;
        }

        private static string GetPortableFileName(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            var value = path.Trim();
            var first = value[0];
            var last = value[value.Length - 1];
            var startsWithQuote = first == '"' || first == '\'';
            var endsWithQuote = last == '"' || last == '\'';

            if (startsWithQuote || endsWithQuote)
            {
                if (!startsWithQuote || first != last || value.Length < 2)
                    return null;
                value = value.Substring(1, value.Length - 2);
            }

            if (value.Length == 0)
                return null;

            var slashIndex = value.LastIndexOf('/');
            var backslashIndex = value.LastIndexOf('\\');
            var separatorIndex = Math.Max(slashIndex, backslashIndex);
            return separatorIndex == value.Length - 1
                ? null
                : value.Substring(separatorIndex + 1);
        }

        private static InvalidDataException InvalidChecksum()
        {
            return new InvalidDataException(InvalidChecksumMessage);
        }
    }
}
#endif
