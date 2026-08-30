#if UNITY_EDITOR
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace VLiveKit.VideoRack.Editor
{
    internal static class YouTubeToolchainManager
    {
        private const string YtDlpRepository = "https://github.com/yt-dlp/yt-dlp";
        private const string DenoRepository = "https://github.com/denoland/deno";
        private const int BufferSize = 128 * 1024;

        private sealed class PlatformAssets
        {
            public string PlatformId;
            public string YtDlpAsset;
            public string YtDlpExecutableName;
            public string DenoAsset;
            public string DenoExecutableName;
        }

        public static YouTubeToolchainPaths ResolvePaths(string customYtDlpPath, string customDenoPath, string customFfmpegPath)
        {
            var assets = GetPlatformAssets();
            var cacheRoot = GetCacheRoot(assets.PlatformId);
            return new YouTubeToolchainPaths
            {
                CacheRoot = cacheRoot,
                PlatformId = assets.PlatformId,
                YtDlpPath = ResolveCustomOrCachedPath(customYtDlpPath, Path.Combine(cacheRoot, assets.YtDlpExecutableName)),
                DenoPath = ResolveCustomOrCachedPath(customDenoPath, Path.Combine(cacheRoot, assets.DenoExecutableName)),
                FfmpegPath = ResolveCustomOrCachedPath(customFfmpegPath, ResolveFfmpegPath())
            };
        }

        public static Task<YouTubeToolInstallResult> InstallLatestAsync(
            Action<YouTubeToolInstallProgress> reportProgress,
            CancellationToken cancellationToken)
        {
            // Resolve Unity API-dependent values on the editor thread before the
            // installer moves to a worker thread.
            var assets = GetPlatformAssets();
            var cacheRoot = GetCacheRoot(assets.PlatformId);
            var ffmpegPath = ResolveFfmpegPath();

            return Task.Run(async delegate
            {
                var result = new YouTubeToolInstallResult();
                string temporaryDirectory = null;

                try
                {
                    Directory.CreateDirectory(cacheRoot);
                    temporaryDirectory = Path.Combine(cacheRoot, ".install-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(temporaryDirectory);

                    var ytDlpPath = Path.Combine(cacheRoot, assets.YtDlpExecutableName);
                    var denoPath = Path.Combine(cacheRoot, assets.DenoExecutableName);
                    var paths = new YouTubeToolchainPaths
                    {
                        CacheRoot = cacheRoot,
                        PlatformId = assets.PlatformId,
                        YtDlpPath = ytDlpPath,
                        DenoPath = denoPath,
                        FfmpegPath = ffmpegPath
                    };

                    Report(reportProgress, "Downloading yt-dlp checksum manifest…", 0.02d);
                    var ytDlpManifest = await DownloadTextAsync(
                        YtDlpRepository + "/releases/latest/download/SHA2-256SUMS",
                        cancellationToken).ConfigureAwait(false);
                    var expectedYtDlpHash = ParseNamedChecksum(ytDlpManifest, assets.YtDlpAsset);

                    var ytDlpDownloadPath = Path.Combine(temporaryDirectory, assets.YtDlpAsset + ".download");
                    Report(reportProgress, "Downloading yt-dlp…", 0.05d);
                    await DownloadFileAsync(
                        YtDlpRepository + "/releases/latest/download/" + assets.YtDlpAsset,
                        ytDlpDownloadPath,
                        delegate(double value) { Report(reportProgress, "Downloading yt-dlp…", 0.05d + value * 0.35d); },
                        cancellationToken).ConfigureAwait(false);

                    Report(reportProgress, "Verifying yt-dlp SHA-256…", 0.42d);
                    VerifySha256(ytDlpDownloadPath, expectedYtDlpHash);

                    var denoArchivePath = Path.Combine(temporaryDirectory, assets.DenoAsset + ".download");
                    Report(reportProgress, "Downloading Deno checksum…", 0.46d);
                    var denoChecksum = await DownloadTextAsync(
                        DenoRepository + "/releases/latest/download/" + assets.DenoAsset + ".sha256sum",
                        cancellationToken).ConfigureAwait(false);
                    var expectedDenoHash = ParseSingleChecksum(denoChecksum, assets.DenoAsset);

                    Report(reportProgress, "Downloading Deno…", 0.48d);
                    await DownloadFileAsync(
                        DenoRepository + "/releases/latest/download/" + assets.DenoAsset,
                        denoArchivePath,
                        delegate(double value) { Report(reportProgress, "Downloading Deno…", 0.48d + value * 0.36d); },
                        cancellationToken).ConfigureAwait(false);

                    Report(reportProgress, "Verifying Deno SHA-256…", 0.86d);
                    VerifySha256(denoArchivePath, expectedDenoHash);

                    var extractedDenoPath = Path.Combine(temporaryDirectory, assets.DenoExecutableName);
                    Report(reportProgress, "Extracting Deno…", 0.89d);
                    ExtractExecutableFromZip(denoArchivePath, assets.DenoExecutableName, extractedDenoPath);

                    EnsureExecutablePermission(ytDlpDownloadPath);
                    EnsureExecutablePermission(extractedDenoPath);

                    Report(reportProgress, "Validating downloaded tools…", 0.93d);
                    var ytDlpVersion = await ProbeVersionAsync(ytDlpDownloadPath, "--version", cancellationToken).ConfigureAwait(false);
                    var denoVersion = await ProbeVersionAsync(extractedDenoPath, "--version", cancellationToken).ConfigureAwait(false);

                    cancellationToken.ThrowIfCancellationRequested();
                    InstallVerifiedFile(ytDlpDownloadPath, ytDlpPath);
                    InstallVerifiedFile(extractedDenoPath, denoPath);
                    EnsureExecutablePermission(ytDlpPath);
                    EnsureExecutablePermission(denoPath);

                    result.Success = true;
                    result.Paths = paths;
                    result.YtDlpVersion = FirstLine(ytDlpVersion);
                    result.DenoVersion = FirstLine(denoVersion);
                    Report(reportProgress, "Tool installation complete.", 1d);
                }
                catch (OperationCanceledException)
                {
                    result.Cancelled = true;
                    result.Error = "Tool installation was cancelled.";
                }
                catch (Exception exception)
                {
                    result.Error = exception.Message;
                }
                finally
                {
                    TryDeleteDirectory(temporaryDirectory);
                }

                return result;
            }, cancellationToken);
        }

        public static Task<string> ProbeVersionAsync(string executablePath, string arguments, CancellationToken cancellationToken)
        {
            return Task.Run(delegate
            {
                if (string.IsNullOrEmpty(executablePath) || !File.Exists(executablePath))
                    throw new FileNotFoundException("Executable not found.", executablePath);

                var startInfo = new ProcessStartInfo
                {
                    FileName = executablePath,
                    Arguments = arguments ?? string.Empty,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                using (var process = new Process { StartInfo = startInfo })
                {
                    if (!process.Start())
                        throw new InvalidOperationException("Could not start " + Path.GetFileName(executablePath) + ".");

                    using (cancellationToken.Register(delegate { TryKill(process); }))
                    {
                        var outputTask = process.StandardOutput.ReadToEndAsync();
                        var errorTask = process.StandardError.ReadToEndAsync();
                        process.WaitForExit();
                        Task.WaitAll(outputTask, errorTask);
                        cancellationToken.ThrowIfCancellationRequested();

                        var output = outputTask.Result;
                        var error = errorTask.Result;
                        if (process.ExitCode != 0)
                        {
                            var detail = string.IsNullOrWhiteSpace(error) ? output : error;
                            throw new InvalidOperationException(Path.GetFileName(executablePath) + " validation failed: " + FirstLine(detail));
                        }

                        return string.IsNullOrWhiteSpace(output) ? error : output;
                    }
                }
            }, cancellationToken);
        }

        private static string ResolveFfmpegPath()
        {
            try
            {
                return VideoRackFfmpegLocator.GetExecutablePath();
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string ResolveCustomOrCachedPath(string customPath, string cachedPath)
        {
            var trimmed = (customPath ?? string.Empty).Trim();
            return trimmed.Length > 0 ? Path.GetFullPath(trimmed) : cachedPath;
        }

        private static string GetCacheRoot(string platformId)
        {
            var projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            return Path.Combine(projectRoot, "Library", "VLiveKit", "VideoRack", "YouTubeDownloader", platformId);
        }

        private static PlatformAssets GetPlatformAssets()
        {
            var processor = (SystemInfo.processorType ?? string.Empty).ToLowerInvariant();
            var isArm64 = processor.IndexOf("arm64", StringComparison.Ordinal) >= 0 ||
                          processor.IndexOf("aarch64", StringComparison.Ordinal) >= 0 ||
                          processor.IndexOf("apple", StringComparison.Ordinal) >= 0;

#if UNITY_EDITOR_WIN
            return new PlatformAssets
            {
                PlatformId = isArm64 ? "Windows-arm64" : "Windows-x64",
                YtDlpAsset = isArm64 ? "yt-dlp_arm64.exe" : "yt-dlp.exe",
                YtDlpExecutableName = "yt-dlp.exe",
                DenoAsset = isArm64 ? "deno-aarch64-pc-windows-msvc.zip" : "deno-x86_64-pc-windows-msvc.zip",
                DenoExecutableName = "deno.exe"
            };
#elif UNITY_EDITOR_OSX
            return new PlatformAssets
            {
                PlatformId = isArm64 ? "macOS-arm64" : "macOS-x64",
                YtDlpAsset = "yt-dlp_macos",
                YtDlpExecutableName = "yt-dlp",
                DenoAsset = isArm64 ? "deno-aarch64-apple-darwin.zip" : "deno-x86_64-apple-darwin.zip",
                DenoExecutableName = "deno"
            };
#else
            return new PlatformAssets
            {
                PlatformId = isArm64 ? "Linux-arm64" : "Linux-x64",
                YtDlpAsset = isArm64 ? "yt-dlp_linux_aarch64" : "yt-dlp_linux",
                YtDlpExecutableName = "yt-dlp",
                DenoAsset = isArm64 ? "deno-aarch64-unknown-linux-gnu.zip" : "deno-x86_64-unknown-linux-gnu.zip",
                DenoExecutableName = "deno"
            };
#endif
        }

        private static async Task<string> DownloadTextAsync(string url, CancellationToken cancellationToken)
        {
            using (var client = CreateHttpClient())
            using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
        }

        private static async Task DownloadFileAsync(
            string url,
            string destinationPath,
            Action<double> reportProgress,
            CancellationToken cancellationToken)
        {
            using (var client = CreateHttpClient())
            using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var totalBytes = response.Content.Headers.ContentLength;
                using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, true))
                {
                    var buffer = new byte[BufferSize];
                    long downloadedBytes = 0;
                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var count = await input.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
                        if (count <= 0)
                            break;

                        await output.WriteAsync(buffer, 0, count, cancellationToken).ConfigureAwait(false);
                        downloadedBytes += count;
                        if (totalBytes.HasValue && totalBytes.Value > 0)
                            reportProgress(Math.Max(0d, Math.Min(1d, downloadedBytes / (double)totalBytes.Value)));
                    }
                }
            }
        }

        private static HttpClient CreateHttpClient()
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 8
            };
            var client = new HttpClient(handler, true);
            client.Timeout = TimeSpan.FromMinutes(20);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("VLiveKit-VideoRack/0.1.19");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/octet-stream, text/plain; q=0.9, */*; q=0.1");
            return client;
        }

        private static string ParseNamedChecksum(string manifest, string assetName)
        {
            var lines = (manifest ?? string.Empty).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (!line.EndsWith(assetName, StringComparison.Ordinal))
                    continue;

                var hash = ReadLeadingSha256(line);
                if (hash != null)
                    return hash;
            }

            throw new InvalidDataException("The checksum manifest did not contain " + assetName + ".");
        }

        private static string ParseSingleChecksum(string text, string assetName)
        {
            var lines = (text ?? string.Empty).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                var hash = ReadLeadingSha256(line);
                if (hash == null)
                    continue;

                if (line.Length == 64 || line.IndexOf(assetName, StringComparison.Ordinal) >= 0)
                    return hash;
            }

            throw new InvalidDataException("The Deno checksum file was not recognized.");
        }

        private static string ReadLeadingSha256(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length < 64)
                return null;

            var hash = value.Substring(0, 64);
            for (var i = 0; i < hash.Length; i++)
            {
                var c = hash[i];
                var isHex = (c >= '0' && c <= '9') ||
                            (c >= 'a' && c <= 'f') ||
                            (c >= 'A' && c <= 'F');
                if (!isHex)
                    return null;
            }

            return hash.ToLowerInvariant();
        }

        private static void VerifySha256(string path, string expectedHash)
        {
            string actualHash;
            using (var stream = File.OpenRead(path))
            using (var sha256 = SHA256.Create())
                actualHash = BytesToHex(sha256.ComputeHash(stream));

            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("SHA-256 verification failed for " + Path.GetFileName(path) + ".");
        }

        private static string BytesToHex(byte[] bytes)
        {
            var builder = new StringBuilder(bytes.Length * 2);
            for (var i = 0; i < bytes.Length; i++)
                builder.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
            return builder.ToString();
        }

        private static void ExtractExecutableFromZip(string archivePath, string executableName, string destinationPath)
        {
            using (var archiveStream = File.OpenRead(archivePath))
            using (var archive = new ZipArchive(archiveStream, ZipArchiveMode.Read, false))
            {
                ZipArchiveEntry target = null;
                for (var i = 0; i < archive.Entries.Count; i++)
                {
                    var entry = archive.Entries[i];
                    if (string.Equals(Path.GetFileName(entry.FullName), executableName, StringComparison.Ordinal))
                    {
                        target = entry;
                        break;
                    }
                }

                if (target == null)
                    throw new InvalidDataException("Deno archive did not contain " + executableName + ".");

                using (var input = target.Open())
                using (var output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    input.CopyTo(output);
            }
        }

        private static void InstallVerifiedFile(string sourcePath, string destinationPath)
        {
            var destinationDirectory = Path.GetDirectoryName(destinationPath);
            if (string.IsNullOrEmpty(destinationDirectory))
                throw new InvalidOperationException("Tool destination directory is invalid.");

            Directory.CreateDirectory(destinationDirectory);
            var stagingPath = destinationPath + ".new";
            try
            {
                File.Copy(sourcePath, stagingPath, true);
                if (File.Exists(destinationPath))
                    File.Delete(destinationPath);
                File.Move(stagingPath, destinationPath);
            }
            finally
            {
                TryDeleteFile(stagingPath);
            }
        }

        private static void EnsureExecutablePermission(string path)
        {
#if !UNITY_EDITOR_WIN
            var startInfo = new ProcessStartInfo
            {
                FileName = "/bin/chmod",
                Arguments = "+x " + YouTubeDownloadCommandBuilder.QuoteArgument(path),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using (var process = Process.Start(startInfo))
            {
                if (process == null)
                    throw new InvalidOperationException("Could not start chmod.");
                if (!process.WaitForExit(10000))
                {
                    TryKill(process);
                    throw new TimeoutException("chmod timed out.");
                }
                if (process.ExitCode != 0)
                    throw new InvalidOperationException("Could not mark " + Path.GetFileName(path) + " as executable.");
            }
#endif
        }

        private static string FirstLine(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            var lineBreak = value.IndexOfAny(new[] { '\r', '\n' });
            return (lineBreak >= 0 ? value.Substring(0, lineBreak) : value).Trim();
        }

        private static void Report(Action<YouTubeToolInstallProgress> callback, string stage, double fraction)
        {
            if (callback != null)
                callback(new YouTubeToolInstallProgress(stage, fraction));
        }

        private static void TryDeleteDirectory(string path)
        {
            if (string.IsNullOrEmpty(path))
                return;

            try
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, true);
            }
            catch
            {
                // Best-effort cleanup of installer scratch data.
            }
        }

        private static void TryDeleteFile(string path)
        {
            if (string.IsNullOrEmpty(path))
                return;

            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Best-effort cleanup of a staging file.
            }
        }

        private static void TryKill(Process process)
        {
            try
            {
                if (process != null && !process.HasExited)
                    process.Kill();
            }
            catch
            {
                // Cancellation is best effort.
            }
        }
    }
}
#endif
