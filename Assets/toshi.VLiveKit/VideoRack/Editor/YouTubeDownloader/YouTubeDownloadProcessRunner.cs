#if UNITY_EDITOR
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace VLiveKit.VideoRack.Editor
{
    internal sealed class YouTubeDownloadOperation : IDisposable
    {
        private readonly Process process;
        private readonly CancellationTokenSource cancellation;
        private readonly ConcurrentQueue<YouTubeProcessMessage> messages;
        private readonly object stateLock = new object();
        private readonly List<string> recentErrors = new List<string>();
        private bool disposed;
        private string title;
        private string outputPath;

        public Task<YouTubeDownloadResult> Completion { get; private set; }

        internal YouTubeDownloadOperation(Process process, CancellationTokenSource cancellation)
        {
            this.process = process;
            this.cancellation = cancellation;
            messages = new ConcurrentQueue<YouTubeProcessMessage>();
        }

        internal void Begin()
        {
            process.OutputDataReceived += OnOutputDataReceived;
            process.ErrorDataReceived += OnErrorDataReceived;

            if (!process.Start())
                throw new InvalidOperationException("Could not start yt-dlp.");

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            Completion = Task.Run((Func<YouTubeDownloadResult>)WaitForCompletion);
        }

        public bool TryDequeue(out YouTubeProcessMessage message)
        {
            return messages.TryDequeue(out message);
        }

        public void Cancel()
        {
            if (disposed || (Completion != null && Completion.IsCompleted))
                return;

            try
            {
                cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            KillProcessTree(process);
        }

        public void Dispose()
        {
            if (disposed)
                return;

            disposed = true;
            if (Completion == null || !Completion.IsCompleted)
            {
                try
                {
                    cancellation.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Already disposed by a previous shutdown path.
                }

                KillProcessTree(process);
            }

            process.OutputDataReceived -= OnOutputDataReceived;
            process.ErrorDataReceived -= OnErrorDataReceived;
            process.Dispose();
            cancellation.Dispose();
        }

        private YouTubeDownloadResult WaitForCompletion()
        {
            var result = new YouTubeDownloadResult();
            try
            {
                process.WaitForExit();
                // A parameterless second call waits for asynchronous output handlers
                // to finish after the native process has exited.
                process.WaitForExit();

                result.ExitCode = process.ExitCode;
                result.Cancelled = cancellation.IsCancellationRequested;
                lock (stateLock)
                {
                    result.Title = title;
                    result.OutputPath = outputPath;
                    if (recentErrors.Count > 0)
                        result.Error = string.Join(Environment.NewLine, recentErrors.ToArray());
                }

                result.Success = !result.Cancelled && result.ExitCode == 0;
                if (!result.Success && !result.Cancelled && string.IsNullOrEmpty(result.Error))
                    result.Error = "yt-dlp exited with code " + result.ExitCode + ".";
            }
            catch (Exception exception)
            {
                result.Cancelled = cancellation.IsCancellationRequested;
                result.Error = exception.Message;
            }

            return result;
        }

        private void OnOutputDataReceived(object sender, DataReceivedEventArgs eventArgs)
        {
            HandleLine(eventArgs.Data, false);
        }

        private void OnErrorDataReceived(object sender, DataReceivedEventArgs eventArgs)
        {
            HandleLine(eventArgs.Data, true);
        }

        private void HandleLine(string line, bool isError)
        {
            if (string.IsNullOrEmpty(line))
                return;

            YouTubeProcessMessage parsed;
            if (YouTubeDownloadCommandBuilder.TryParseOutputLine(line, out parsed))
            {
                lock (stateLock)
                {
                    if (parsed.Type == YouTubeProcessMessageType.Title)
                        title = parsed.Text;
                    else if (parsed.Type == YouTubeProcessMessageType.OutputPath)
                        outputPath = parsed.Text;
                }

                messages.Enqueue(parsed);
                return;
            }

            if (isError)
            {
                lock (stateLock)
                {
                    recentErrors.Add(line);
                    while (recentErrors.Count > 12)
                        recentErrors.RemoveAt(0);
                }
            }

            messages.Enqueue(YouTubeProcessMessage.Log((isError ? "[stderr] " : string.Empty) + line));
        }

        private static void KillProcessTree(Process target)
        {
            if (target == null)
                return;

            int processId;
            try
            {
                if (target.HasExited)
                    return;
                processId = target.Id;
            }
            catch
            {
                return;
            }

#if UNITY_EDITOR_WIN
            TryRunKillHelper("taskkill.exe", "/PID " + processId + " /T /F");
#else
            // yt-dlp can own Deno/FFmpeg children. Terminate those first, then
            // terminate the parent process itself.
            TryRunKillHelper("/usr/bin/pkill", "-TERM -P " + processId);
#endif

            try
            {
                if (!target.HasExited)
                    target.Kill();
            }
            catch
            {
                // Cancellation is best effort; process completion reports the result.
            }
        }

        private static void TryRunKillHelper(string fileName, string arguments)
        {
            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using (var helper = Process.Start(startInfo))
                {
                    if (helper != null)
                        helper.WaitForExit(3000);
                }
            }
            catch
            {
                // The direct parent kill below remains as a fallback.
            }
        }
    }

    internal static class YouTubeDownloadProcessRunner
    {
        public static YouTubeDownloadOperation Start(YouTubeDownloadOptions options)
        {
            if (options == null)
                throw new ArgumentNullException("options");

            var arguments = YouTubeDownloadCommandBuilder.BuildArguments(options);
            var startInfo = new ProcessStartInfo
            {
                FileName = Path.GetFullPath(options.YtDlpPath),
                Arguments = arguments,
                WorkingDirectory = Path.GetFullPath(options.OutputDirectory),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            startInfo.EnvironmentVariables["PYTHONUTF8"] = "1";
            startInfo.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            startInfo.EnvironmentVariables["NO_COLOR"] = "1";

            var process = new Process
            {
                StartInfo = startInfo,
                EnableRaisingEvents = true
            };
            var cancellation = new CancellationTokenSource();
            var operation = new YouTubeDownloadOperation(process, cancellation);

            try
            {
                operation.Begin();
                return operation;
            }
            catch
            {
                operation.Dispose();
                throw;
            }
        }
    }
}
#endif
