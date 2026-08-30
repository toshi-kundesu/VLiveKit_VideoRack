#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace VLiveKit.VideoRack.Editor
{
    internal enum YouTubeDownloadPreset
    {
        CompatibleMp4 = 0,
        BestQuality = 1,
        AudioWav = 2,
        AudioMp3 = 3
    }

    internal enum YouTubeOperationKind
    {
        None = 0,
        InstallingTools = 1,
        Downloading = 2
    }

    internal sealed class YouTubeToolchainPaths
    {
        public string CacheRoot;
        public string PlatformId;
        public string YtDlpPath;
        public string DenoPath;
        public string FfmpegPath;

        public bool HasYtDlp
        {
            get { return !string.IsNullOrEmpty(YtDlpPath) && File.Exists(YtDlpPath); }
        }

        public bool HasDeno
        {
            get { return !string.IsNullOrEmpty(DenoPath) && File.Exists(DenoPath); }
        }

        public bool HasFfmpeg
        {
            get { return !string.IsNullOrEmpty(FfmpegPath) && File.Exists(FfmpegPath); }
        }

        public bool IsReady
        {
            get { return HasYtDlp && HasDeno && HasFfmpeg; }
        }
    }

    internal sealed class YouTubeDownloadOptions
    {
        public string Url;
        public string OutputDirectory;
        public string YtDlpPath;
        public string DenoPath;
        public string FfmpegPath;
        public YouTubeDownloadPreset Preset;
        public bool Overwrite;
        public int ConcurrentFragments;
#if UNITY_EDITOR_WIN
        public bool UseWindowsFilenames = true;
#else
        public bool UseWindowsFilenames;
#endif
    }

    internal sealed class YouTubeToolInstallProgress
    {
        public string Stage;
        public double Fraction;

        public YouTubeToolInstallProgress(string stage, double fraction)
        {
            Stage = stage ?? string.Empty;
            Fraction = Math.Max(0d, Math.Min(1d, fraction));
        }
    }

    internal sealed class YouTubeToolInstallResult
    {
        public bool Success;
        public bool Cancelled;
        public string Error;
        public string YtDlpVersion;
        public string DenoVersion;
        public YouTubeToolchainPaths Paths;
    }

    internal enum YouTubeProcessMessageType
    {
        Log = 0,
        Progress = 1,
        Title = 2,
        OutputPath = 3
    }

    internal sealed class YouTubeProcessMessage
    {
        public YouTubeProcessMessageType Type;
        public string Text;
        public double Progress;
        public string Speed;
        public string Eta;

        public static YouTubeProcessMessage Log(string text)
        {
            return new YouTubeProcessMessage
            {
                Type = YouTubeProcessMessageType.Log,
                Text = text ?? string.Empty
            };
        }
    }

    internal sealed class YouTubeDownloadResult
    {
        public bool Success;
        public bool Cancelled;
        public int ExitCode;
        public string Error;
        public string Title;
        public string OutputPath;
    }

    internal static class YouTubeUrlValidator
    {
        private static readonly char[] PathSeparators = { '/' };

        public static bool TryValidate(string input, out Uri uri, out string error)
        {
            uri = null;
            error = null;

            var value = (input ?? string.Empty).Trim();
            if (value.Length == 0)
            {
                error = "Paste a YouTube video URL.";
                return false;
            }

            Uri parsed;
            if (!Uri.TryCreate(value, UriKind.Absolute, out parsed))
            {
                error = "The URL is not valid.";
                return false;
            }

            if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                error = "Only HTTPS YouTube URLs are accepted.";
                return false;
            }

            if (!string.IsNullOrEmpty(parsed.UserInfo))
            {
                error = "URLs containing user information are not accepted.";
                return false;
            }

            if (!parsed.IsDefaultPort && parsed.Port != 443)
            {
                error = "Only the standard HTTPS port is accepted.";
                return false;
            }

            var host = parsed.IdnHost.TrimEnd('.').ToLowerInvariant();
            var isShortHost = host == "youtu.be";
            var isYouTubeHost = host == "youtube.com" || host.EndsWith(".youtube.com", StringComparison.Ordinal);
            var isNoCookieHost = host == "youtube-nocookie.com" || host.EndsWith(".youtube-nocookie.com", StringComparison.Ordinal);
            if (!isShortHost && !isYouTubeHost && !isNoCookieHost)
            {
                error = "Only youtube.com, youtube-nocookie.com, and youtu.be URLs are accepted.";
                return false;
            }

            string videoId;
            try
            {
                if (!TryExtractVideoId(parsed, isShortHost, out videoId))
                {
                    error = "Use a URL for one video (watch, shorts, live, embed, or youtu.be). Channel, search, and playlist-only URLs are not accepted.";
                    return false;
                }
            }
            catch (UriFormatException)
            {
                error = "The URL contains malformed escaping.";
                return false;
            }

            if (!IsPlausibleVideoId(videoId))
            {
                error = "The YouTube video ID in the URL is not valid.";
                return false;
            }

            uri = parsed;
            return true;
        }

        private static bool TryExtractVideoId(Uri uri, bool shortHost, out string videoId)
        {
            videoId = null;
            var segments = uri.AbsolutePath.Trim('/').Split(PathSeparators, StringSplitOptions.RemoveEmptyEntries);

            if (shortHost)
            {
                if (segments.Length == 0)
                    return false;

                videoId = Uri.UnescapeDataString(segments[0]);
                return true;
            }

            if (segments.Length == 1 && string.Equals(segments[0], "watch", StringComparison.OrdinalIgnoreCase))
            {
                videoId = GetQueryValue(uri.Query, "v");
                return !string.IsNullOrEmpty(videoId);
            }

            if (segments.Length >= 2 &&
                (string.Equals(segments[0], "shorts", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(segments[0], "live", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(segments[0], "embed", StringComparison.OrdinalIgnoreCase)))
            {
                videoId = Uri.UnescapeDataString(segments[1]);
                return true;
            }

            return false;
        }

        private static string GetQueryValue(string query, string targetKey)
        {
            if (string.IsNullOrEmpty(query))
                return null;

            var parts = query.TrimStart('?').Split('&');
            for (var i = 0; i < parts.Length; i++)
            {
                if (string.IsNullOrEmpty(parts[i]))
                    continue;

                var separator = parts[i].IndexOf('=');
                var rawKey = separator >= 0 ? parts[i].Substring(0, separator) : parts[i];
                var rawValue = separator >= 0 ? parts[i].Substring(separator + 1) : string.Empty;
                var key = Uri.UnescapeDataString(rawKey.Replace('+', ' '));
                if (string.Equals(key, targetKey, StringComparison.OrdinalIgnoreCase))
                    return Uri.UnescapeDataString(rawValue.Replace('+', ' '));
            }

            return null;
        }

        private static bool IsPlausibleVideoId(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length < 6 || value.Length > 32)
                return false;

            for (var i = 0; i < value.Length; i++)
            {
                var c = value[i];
                if ((c >= 'a' && c <= 'z') ||
                    (c >= 'A' && c <= 'Z') ||
                    (c >= '0' && c <= '9') ||
                    c == '-' || c == '_')
                {
                    continue;
                }

                return false;
            }

            return true;
        }
    }

    internal static class YouTubeDownloadCommandBuilder
    {
        private const string ProgressPrefix = "VLIVEKIT_PROGRESS|";
        private const string TitlePrefix = "VLIVEKIT_TITLE|";
        private const string OutputPrefix = "VLIVEKIT_OUTPUT|";

        public static string BuildArguments(YouTubeDownloadOptions options)
        {
            if (options == null)
                throw new ArgumentNullException("options");

            Uri validatedUri;
            string validationError;
            if (!YouTubeUrlValidator.TryValidate(options.Url, out validatedUri, out validationError))
                throw new ArgumentException(validationError, "options.Url");

            if (string.IsNullOrEmpty(options.OutputDirectory))
                throw new ArgumentException("An output directory is required.", "options.OutputDirectory");

            if (!Directory.Exists(options.OutputDirectory))
                throw new DirectoryNotFoundException("Output directory not found: " + options.OutputDirectory);

            RequireExecutable(options.YtDlpPath, "yt-dlp");
            RequireExecutable(options.DenoPath, "Deno");
            RequireExecutable(options.FfmpegPath, "FFmpeg");

            var arguments = new List<string>();
            arguments.Add("--ignore-config");
            arguments.Add("--no-plugin-dirs");
            arguments.Add("--no-remote-components");
            arguments.Add("--no-playlist");
            arguments.Add("--newline");
            arguments.Add("--progress");
            arguments.Add("--no-quiet");
            arguments.Add("--no-simulate");
            arguments.Add("--no-colors");
            arguments.Add("--no-js-runtimes");
            arguments.Add("--js-runtimes");
            arguments.Add("deno:" + Path.GetFullPath(options.DenoPath));
            arguments.Add("--ffmpeg-location");
            arguments.Add(Path.GetFullPath(options.FfmpegPath));
            arguments.Add("--concurrent-fragments");
            arguments.Add(Math.Max(1, Math.Min(8, options.ConcurrentFragments)).ToString(CultureInfo.InvariantCulture));
            arguments.Add("--retries");
            arguments.Add("10");
            arguments.Add("--fragment-retries");
            arguments.Add("10");
            arguments.Add("--progress-template");
            arguments.Add("download:" + ProgressPrefix + "%(progress._percent_str)s|%(progress._speed_str)s|%(progress._eta_str)s");
            arguments.Add("--print");
            arguments.Add("before_dl:" + TitlePrefix + "%(title)s");
            arguments.Add("--print");
            arguments.Add("after_move:" + OutputPrefix + "%(filepath)s");
            arguments.Add("--output");
            arguments.Add(Path.Combine(Path.GetFullPath(options.OutputDirectory), "%(title).140B [%(id)s].%(ext)s"));

            if (options.UseWindowsFilenames)
                arguments.Add("--windows-filenames");

            arguments.Add(options.Overwrite ? "--force-overwrites" : "--no-overwrites");
            AddPresetArguments(arguments, options.Preset);
            arguments.Add(validatedUri.AbsoluteUri);

            return JoinArguments(arguments);
        }

        public static bool TryParseOutputLine(string line, out YouTubeProcessMessage message)
        {
            message = null;
            if (string.IsNullOrEmpty(line))
                return false;

            if (line.StartsWith(ProgressPrefix, StringComparison.Ordinal))
            {
                var payload = line.Substring(ProgressPrefix.Length).Split('|');
                double progress;
                if (!TryParsePercent(payload.Length > 0 ? payload[0] : null, out progress))
                    progress = 0d;

                message = new YouTubeProcessMessage
                {
                    Type = YouTubeProcessMessageType.Progress,
                    Progress = progress,
                    Speed = payload.Length > 1 ? payload[1].Trim() : string.Empty,
                    Eta = payload.Length > 2 ? payload[2].Trim() : string.Empty
                };
                return true;
            }

            if (line.StartsWith(TitlePrefix, StringComparison.Ordinal))
            {
                message = new YouTubeProcessMessage
                {
                    Type = YouTubeProcessMessageType.Title,
                    Text = line.Substring(TitlePrefix.Length)
                };
                return true;
            }

            if (line.StartsWith(OutputPrefix, StringComparison.Ordinal))
            {
                message = new YouTubeProcessMessage
                {
                    Type = YouTubeProcessMessageType.OutputPath,
                    Text = line.Substring(OutputPrefix.Length)
                };
                return true;
            }

            return false;
        }

        private static void AddPresetArguments(List<string> arguments, YouTubeDownloadPreset preset)
        {
            switch (preset)
            {
                case YouTubeDownloadPreset.CompatibleMp4:
                    arguments.Add("--format");
                    arguments.Add("bv[ext=mp4][vcodec^=avc1][height<=1080]+ba[ext=m4a]/b[ext=mp4][vcodec^=avc1][height<=1080]");
                    arguments.Add("--merge-output-format");
                    arguments.Add("mp4");
                    break;

                case YouTubeDownloadPreset.BestQuality:
                    arguments.Add("--format");
                    arguments.Add("bv*+ba/b");
                    arguments.Add("--merge-output-format");
                    arguments.Add("mkv");
                    break;

                case YouTubeDownloadPreset.AudioWav:
                    arguments.Add("--format");
                    arguments.Add("ba/b");
                    arguments.Add("--extract-audio");
                    arguments.Add("--audio-format");
                    arguments.Add("wav");
                    break;

                case YouTubeDownloadPreset.AudioMp3:
                    arguments.Add("--format");
                    arguments.Add("ba/b");
                    arguments.Add("--extract-audio");
                    arguments.Add("--audio-format");
                    arguments.Add("mp3");
                    arguments.Add("--audio-quality");
                    arguments.Add("0");
                    break;

                default:
                    throw new ArgumentOutOfRangeException("preset", preset, "Unsupported download preset.");
            }
        }

        private static void RequireExecutable(string path, string name)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                throw new FileNotFoundException(name + " executable was not found.", path);
        }

        private static bool TryParsePercent(string value, out double fraction)
        {
            fraction = 0d;
            if (string.IsNullOrEmpty(value))
                return false;

            var normalized = value.Trim().TrimEnd('%').Trim();
            double percent;
            if (!double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out percent))
                return false;

            fraction = Math.Max(0d, Math.Min(1d, percent / 100d));
            return true;
        }

        private static string JoinArguments(IList<string> arguments)
        {
            var builder = new StringBuilder();
            for (var i = 0; i < arguments.Count; i++)
            {
                if (i > 0)
                    builder.Append(' ');
                builder.Append(QuoteArgument(arguments[i]));
            }
            return builder.ToString();
        }

        internal static string QuoteArgument(string argument)
        {
            if (argument == null)
                return "\"\"";

            if (argument.Length > 0 && argument.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '\"' }) < 0)
                return argument;

            var builder = new StringBuilder();
            builder.Append('\"');
            var backslashCount = 0;

            for (var i = 0; i < argument.Length; i++)
            {
                var c = argument[i];
                if (c == '\\')
                {
                    backslashCount++;
                    continue;
                }

                if (c == '\"')
                {
                    builder.Append('\\', backslashCount * 2 + 1);
                    builder.Append('\"');
                    backslashCount = 0;
                    continue;
                }

                if (backslashCount > 0)
                {
                    builder.Append('\\', backslashCount);
                    backslashCount = 0;
                }

                builder.Append(c);
            }

            if (backslashCount > 0)
                builder.Append('\\', backslashCount * 2);

            builder.Append('\"');
            return builder.ToString();
        }
    }
}
#endif
