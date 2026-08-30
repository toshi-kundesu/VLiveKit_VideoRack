#if UNITY_EDITOR
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace VLiveKit.VideoRack.Editor
{
    internal sealed class YouTubeDownloaderWindow : EditorWindow
    {
        private const string PreferencePrefix = "VLiveKit.VideoRack.YouTubeDownloader.";
        private const int MaximumLogCharacters = 60000;

        private static readonly string[] PresetLabels =
        {
            "Unity MP4 — H.264/AAC, up to 1080p",
            "Best source quality — MKV",
            "Audio only — WAV",
            "Audio only — MP3"
        };

        private readonly ConcurrentQueue<YouTubeToolInstallProgress> installProgressQueue =
            new ConcurrentQueue<YouTubeToolInstallProgress>();
        private readonly StringBuilder log = new StringBuilder();

        private Vector2 mainScroll;
        private Vector2 logScroll;
        private string url = string.Empty;
        private string outputDirectory = string.Empty;
        private YouTubeDownloadPreset preset = YouTubeDownloadPreset.CompatibleMp4;
        private bool overwrite;
        private bool rightsConfirmed;
        private int concurrentFragments = 4;
        private bool showAdvanced;
        private bool showLog = true;
        private string customYtDlpPath = string.Empty;
        private string customDenoPath = string.Empty;
        private string customFfmpegPath = string.Empty;

        private YouTubeToolchainPaths toolchain;
        private YouTubeOperationKind operationKind;
        private CancellationTokenSource installCancellation;
        private Task<YouTubeToolInstallResult> installTask;
        private YouTubeDownloadOperation downloadOperation;
        private bool completionHandled;

        private double operationProgress;
        private string operationStage = "Ready";
        private string operationSpeed = string.Empty;
        private string operationEta = string.Empty;
        private string currentTitle = string.Empty;

        private bool hasResult;
        private bool resultSuccess;
        private bool resultCancelled;
        private string resultPath = string.Empty;
        private string resultError = string.Empty;

        [MenuItem("toshi/VLiveKit/VideoRack/YouTube Downloader")]
        private static void OpenWindow()
        {
            var window = GetWindow<YouTubeDownloaderWindow>();
            window.titleContent = new GUIContent("YouTube Downloader");
            window.minSize = new Vector2(520f, 600f);
            window.Show();
        }

        private void OnEnable()
        {
            titleContent = new GUIContent("YouTube Downloader");
            minSize = new Vector2(520f, 600f);
            LoadPreferences();

            if (string.IsNullOrEmpty(outputDirectory))
                outputDirectory = GetDefaultOutputDirectory();

            RefreshToolchain();
            EditorApplication.update -= OnEditorUpdate;
            EditorApplication.update += OnEditorUpdate;
        }

        private void OnDisable()
        {
            EditorApplication.update -= OnEditorUpdate;
            SavePreferences();

            if (installCancellation != null)
            {
                try
                {
                    installCancellation.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Domain reload may already have disposed this token source.
                }
            }

            if (downloadOperation != null)
            {
                downloadOperation.Cancel();
                downloadOperation.Dispose();
                downloadOperation = null;
            }
        }

        private void OnGUI()
        {
            VideoRackEditorUI.DrawHeader(
                "YouTube Downloader",
                "Prepare authorized YouTube sources for the VideoRack workflow.",
                GetHeaderStatus());

            mainScroll = EditorGUILayout.BeginScrollView(mainScroll);
            try
            {
                DrawRightsPanel();
                DrawToolchainPanel();
                DrawDownloadPanel();
                DrawOperationPanel();
                DrawResultPanel();
                DrawLogPanel();
                EditorGUILayout.Space(8f);
            }
            finally
            {
                EditorGUILayout.EndScrollView();
            }
        }

        private void DrawRightsPanel()
        {
            using (new EditorGUILayout.VerticalScope(VideoRackEditorUI.Panel))
            {
                VideoRackEditorUI.DrawSectionTitle("RIGHTS AND SCOPE");
                EditorGUILayout.HelpBox(
                    "Download only media that you own, that is licensed for this use, or that you have explicit permission to download. " +
                    "This tool does not provide cookies, private-video access, age-gate bypass, DRM bypass, or playlist downloading.",
                    MessageType.Warning);
                rightsConfirmed = EditorGUILayout.ToggleLeft(
                    "I confirm that I have the necessary rights or permission for this download.",
                    rightsConfirmed);
            }
        }

        private void DrawToolchainPanel()
        {
            using (new EditorGUILayout.VerticalScope(VideoRackEditorUI.Panel))
            {
                VideoRackEditorUI.DrawSectionTitle("TOOLCHAIN");
                if (toolchain == null)
                    RefreshToolchain();

                DrawToolStatus("yt-dlp", toolchain != null ? toolchain.YtDlpPath : null);
                DrawToolStatus("Deno", toolchain != null ? toolchain.DenoPath : null);
                DrawToolStatus("FFmpeg", toolchain != null ? toolchain.FfmpegPath : null);

                EditorGUILayout.Space(3f);
                using (new EditorGUILayout.HorizontalScope())
                using (new EditorGUI.DisabledScope(operationKind != YouTubeOperationKind.None))
                {
                    if (GUILayout.Button("Install / Update Managed Tools", GUILayout.Height(24f)))
                        StartToolInstallation();

                    if (GUILayout.Button("Refresh", GUILayout.Width(82f), GUILayout.Height(24f)))
                        RefreshToolchain();
                }

                VideoRackEditorUI.DrawHint(
                    "Managed yt-dlp and Deno are downloaded from their official GitHub Releases, SHA-256 verified, and stored under the project's Library folder. " +
                    "FFmpeg is resolved from VideoRack's existing FFmpeg installation.");

                if (toolchain != null && !toolchain.HasFfmpeg)
                {
                    EditorGUILayout.HelpBox(
                        "FFmpeg is required for merging video/audio streams and audio extraction. Install the VideoRack FFmpeg payload or set a custom FFmpeg executable below.",
                        MessageType.Error);
                }

                EditorGUILayout.Space(2f);
                showAdvanced = EditorGUILayout.Foldout(showAdvanced, "Custom executable paths", true);
                if (showAdvanced)
                {
                    using (new EditorGUI.DisabledScope(operationKind != YouTubeOperationKind.None))
                    {
                        EditorGUI.BeginChangeCheck();
                        customYtDlpPath = DrawExecutablePathField("yt-dlp", customYtDlpPath, "Select yt-dlp executable");
                        customDenoPath = DrawExecutablePathField("Deno", customDenoPath, "Select Deno executable");
                        customFfmpegPath = DrawExecutablePathField("FFmpeg", customFfmpegPath, "Select FFmpeg executable");
                        if (EditorGUI.EndChangeCheck())
                        {
                            SavePreferences();
                            RefreshToolchain();
                        }
                    }

                    VideoRackEditorUI.DrawHint("Leave a field empty to use the managed/default path.");
                    if (toolchain != null && !string.IsNullOrEmpty(toolchain.CacheRoot))
                        VideoRackEditorUI.DrawHint("Managed cache: " + toolchain.CacheRoot);
                }
            }
        }

        private void DrawDownloadPanel()
        {
            using (new EditorGUILayout.VerticalScope(VideoRackEditorUI.Panel))
            {
                VideoRackEditorUI.DrawSectionTitle("DOWNLOAD");

                using (new EditorGUI.DisabledScope(operationKind != YouTubeOperationKind.None))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        url = EditorGUILayout.TextField("Video URL", url);
                        if (GUILayout.Button("Paste", GUILayout.Width(60f)))
                            url = (EditorGUIUtility.systemCopyBuffer ?? string.Empty).Trim();
                    }

                    using (new EditorGUILayout.HorizontalScope())
                    {
                        outputDirectory = EditorGUILayout.TextField("Output Folder", outputDirectory);
                        if (GUILayout.Button("Select…", GUILayout.Width(70f)))
                        {
                            var selected = EditorUtility.OpenFolderPanel(
                                "Select YouTube download folder",
                                GetExistingDirectoryOrFallback(outputDirectory),
                                string.Empty);
                            if (!string.IsNullOrEmpty(selected))
                                outputDirectory = selected;
                        }
                    }

                    preset = (YouTubeDownloadPreset)EditorGUILayout.Popup("Format", (int)preset, PresetLabels);
                    VideoRackEditorUI.DrawHint(GetPresetDescription(preset));

                    overwrite = EditorGUILayout.Toggle("Overwrite Existing", overwrite);
                    concurrentFragments = EditorGUILayout.IntSlider("Concurrent Fragments", concurrentFragments, 1, 8);
                }

                Uri validatedUri;
                string validationError;
                var urlIsValid = YouTubeUrlValidator.TryValidate(url, out validatedUri, out validationError);
                if (!string.IsNullOrWhiteSpace(url) && !urlIsValid)
                    EditorGUILayout.HelpBox(validationError, MessageType.Error);

                var outputIsSpecified = !string.IsNullOrWhiteSpace(outputDirectory);
                var toolchainReady = toolchain != null && toolchain.IsReady;
                var canStart = operationKind == YouTubeOperationKind.None &&
                               rightsConfirmed &&
                               urlIsValid &&
                               outputIsSpecified &&
                               toolchainReady;

                EditorGUILayout.Space(4f);
                using (new EditorGUI.DisabledScope(!canStart))
                {
                    if (GUILayout.Button("Download", VideoRackEditorUI.PrimaryButton, GUILayout.Height(30f)))
                        StartDownload();
                }

                if (operationKind == YouTubeOperationKind.None && !canStart)
                {
                    var reason = GetDisabledDownloadReason(rightsConfirmed, urlIsValid, outputIsSpecified, toolchainReady);
                    if (!string.IsNullOrEmpty(reason))
                        VideoRackEditorUI.DrawHint(reason);
                }
            }
        }

        private void DrawOperationPanel()
        {
            if (operationKind == YouTubeOperationKind.None)
                return;

            using (new EditorGUILayout.VerticalScope(VideoRackEditorUI.Panel))
            {
                VideoRackEditorUI.DrawSectionTitle("CURRENT OPERATION");
                var progressRect = EditorGUILayout.GetControlRect(false, 19f);
                EditorGUI.ProgressBar(progressRect, (float)Math.Max(0d, Math.Min(1d, operationProgress)), GetProgressLabel());

                if (!string.IsNullOrEmpty(currentTitle))
                    EditorGUILayout.LabelField(currentTitle, VideoRackEditorUI.Result);

                VideoRackEditorUI.DrawStatus(operationStage);
                if (!string.IsNullOrEmpty(operationSpeed) || !string.IsNullOrEmpty(operationEta))
                {
                    var transferStatus = string.Empty;
                    if (!string.IsNullOrEmpty(operationSpeed))
                        transferStatus = "Speed: " + operationSpeed;
                    if (!string.IsNullOrEmpty(operationEta))
                        transferStatus += (transferStatus.Length > 0 ? "    " : string.Empty) + "ETA: " + operationEta;
                    VideoRackEditorUI.DrawHint(transferStatus);
                }

                if (GUILayout.Button("Cancel", GUILayout.Height(23f)))
                    CancelActiveOperation();
            }
        }

        private void DrawResultPanel()
        {
            if (!hasResult)
                return;

            using (new EditorGUILayout.VerticalScope(VideoRackEditorUI.Panel))
            {
                VideoRackEditorUI.DrawSectionTitle("RESULT");

                if (resultSuccess)
                {
                    EditorGUILayout.HelpBox("Download completed successfully.", MessageType.Info);
                    if (!string.IsNullOrEmpty(resultPath))
                        EditorGUILayout.LabelField(resultPath, VideoRackEditorUI.Result);

                    using (new EditorGUILayout.HorizontalScope())
                    {
                        using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(resultPath)))
                        {
                            if (GUILayout.Button("Reveal Result"))
                                RevealResult();
                        }

                        string assetPath;
                        var isAsset = TryGetAssetPath(resultPath, out assetPath);
                        using (new EditorGUI.DisabledScope(!isAsset))
                        {
                            if (GUILayout.Button("Select in Project"))
                                ImportAndSelectResult(true);
                        }
                    }
                }
                else if (resultCancelled)
                {
                    EditorGUILayout.HelpBox("The operation was cancelled.", MessageType.Info);
                }
                else
                {
                    EditorGUILayout.HelpBox(
                        string.IsNullOrEmpty(resultError) ? "The operation failed." : resultError,
                        MessageType.Error);
                }
            }
        }

        private void DrawLogPanel()
        {
            using (new EditorGUILayout.VerticalScope(VideoRackEditorUI.Panel))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    showLog = EditorGUILayout.Foldout(showLog, "LOG", true);
                    if (GUILayout.Button("Copy", GUILayout.Width(54f)))
                        EditorGUIUtility.systemCopyBuffer = log.ToString();
                    if (GUILayout.Button("Clear", GUILayout.Width(54f)))
                        log.Length = 0;
                }

                if (!showLog)
                    return;

                logScroll = EditorGUILayout.BeginScrollView(logScroll, GUILayout.MinHeight(140f), GUILayout.MaxHeight(240f));
                EditorGUILayout.TextArea(log.ToString(), VideoRackEditorUI.Log, GUILayout.ExpandHeight(true));
                EditorGUILayout.EndScrollView();
            }
        }

        private void StartToolInstallation()
        {
            if (operationKind != YouTubeOperationKind.None)
                return;

            ClearResult();
            operationKind = YouTubeOperationKind.InstallingTools;
            operationProgress = 0d;
            operationStage = "Preparing managed tool installation…";
            operationSpeed = string.Empty;
            operationEta = string.Empty;
            currentTitle = string.Empty;
            completionHandled = false;

            while (installProgressQueue.TryDequeue(out _))
            {
                // Clear progress messages from a previous operation.
            }

            if (installCancellation != null)
                installCancellation.Dispose();
            installCancellation = new CancellationTokenSource();

            AppendLog("Installing/updating managed yt-dlp and Deno from official GitHub Releases.");
            try
            {
                installTask = YouTubeToolchainManager.InstallLatestAsync(
                    delegate(YouTubeToolInstallProgress progress) { installProgressQueue.Enqueue(progress); },
                    installCancellation.Token);
            }
            catch (Exception exception)
            {
                operationKind = YouTubeOperationKind.None;
                SetFailureResult(exception.Message);
            }
        }

        private void StartDownload()
        {
            if (operationKind != YouTubeOperationKind.None)
                return;

            try
            {
                Uri validatedUri;
                string validationError;
                if (!YouTubeUrlValidator.TryValidate(url, out validatedUri, out validationError))
                    throw new InvalidOperationException(validationError);
                if (!rightsConfirmed)
                    throw new InvalidOperationException("Confirm that you have the necessary rights or permission before downloading.");
                if (string.IsNullOrWhiteSpace(outputDirectory))
                    throw new InvalidOperationException("Select an output folder.");

                outputDirectory = Path.GetFullPath(outputDirectory.Trim());
                Directory.CreateDirectory(outputDirectory);
                RefreshToolchain();
                if (toolchain == null || !toolchain.IsReady)
                    throw new InvalidOperationException(BuildMissingToolMessage(toolchain));

                var options = new YouTubeDownloadOptions
                {
                    Url = validatedUri.AbsoluteUri,
                    OutputDirectory = outputDirectory,
                    YtDlpPath = toolchain.YtDlpPath,
                    DenoPath = toolchain.DenoPath,
                    FfmpegPath = toolchain.FfmpegPath,
                    Preset = preset,
                    Overwrite = overwrite,
                    ConcurrentFragments = concurrentFragments
                };

                ClearResult();
                log.Length = 0;
                operationKind = YouTubeOperationKind.Downloading;
                operationProgress = 0d;
                operationStage = "Starting yt-dlp…";
                operationSpeed = string.Empty;
                operationEta = string.Empty;
                currentTitle = string.Empty;
                completionHandled = false;

                downloadOperation = YouTubeDownloadProcessRunner.Start(options);
                AppendLog("Started authorized single-video download.");
                AppendLog("Destination: " + outputDirectory);
                SavePreferences();
            }
            catch (Exception exception)
            {
                operationKind = YouTubeOperationKind.None;
                SetFailureResult(exception.Message);
                AppendLog("ERROR: " + exception.Message);
            }
        }

        private void OnEditorUpdate()
        {
            var shouldRepaint = false;

            YouTubeToolInstallProgress installProgress;
            while (installProgressQueue.TryDequeue(out installProgress))
            {
                operationProgress = installProgress.Fraction;
                operationStage = installProgress.Stage;
                shouldRepaint = true;
            }

            if (operationKind == YouTubeOperationKind.InstallingTools &&
                installTask != null &&
                installTask.IsCompleted &&
                !completionHandled)
            {
                completionHandled = true;
                CompleteToolInstallation();
                shouldRepaint = true;
            }

            if (operationKind == YouTubeOperationKind.Downloading && downloadOperation != null)
            {
                YouTubeProcessMessage message;
                while (downloadOperation.TryDequeue(out message))
                {
                    HandleProcessMessage(message);
                    shouldRepaint = true;
                }

                if (downloadOperation.Completion != null &&
                    downloadOperation.Completion.IsCompleted &&
                    !completionHandled)
                {
                    completionHandled = true;
                    CompleteDownload();
                    shouldRepaint = true;
                }
            }

            if (operationKind != YouTubeOperationKind.None)
                shouldRepaint = true;

            if (shouldRepaint)
                Repaint();
        }

        private void CompleteToolInstallation()
        {
            YouTubeToolInstallResult result = null;
            try
            {
                if (installTask.IsCanceled)
                {
                    result = new YouTubeToolInstallResult
                    {
                        Cancelled = true,
                        Error = "Tool installation was cancelled."
                    };
                }
                else if (installTask.IsFaulted)
                {
                    result = new YouTubeToolInstallResult
                    {
                        Error = installTask.Exception != null
                            ? installTask.Exception.GetBaseException().Message
                            : "Tool installation failed."
                    };
                }
                else
                {
                    result = installTask.Result;
                }
            }
            catch (Exception exception)
            {
                result = new YouTubeToolInstallResult { Error = exception.Message };
            }
            finally
            {
                installTask = null;
                if (installCancellation != null)
                {
                    installCancellation.Dispose();
                    installCancellation = null;
                }
                operationKind = YouTubeOperationKind.None;
                RefreshToolchain();
            }

            if (result != null && result.Success)
            {
                operationProgress = 1d;
                operationStage = "Managed tools installed.";
                AppendLog("yt-dlp: " + result.YtDlpVersion);
                AppendLog("Deno: " + result.DenoVersion);

                if (toolchain != null && toolchain.IsReady)
                {
                    SetSuccessResult(string.Empty);
                    VideoRackEditorUI.ShowNotification(this, "Managed tools are ready");
                }
                else
                {
                    SetFailureResult(BuildMissingToolMessage(toolchain));
                }
            }
            else if (result != null && result.Cancelled)
            {
                operationStage = "Installation cancelled.";
                SetCancelledResult();
                AppendLog("Managed tool installation cancelled.");
            }
            else
            {
                var error = result != null && !string.IsNullOrEmpty(result.Error)
                    ? result.Error
                    : "Managed tool installation failed.";
                operationStage = "Installation failed.";
                SetFailureResult(error);
                AppendLog("ERROR: " + error);
            }
        }

        private void HandleProcessMessage(YouTubeProcessMessage message)
        {
            if (message == null)
                return;

            switch (message.Type)
            {
                case YouTubeProcessMessageType.Progress:
                    operationProgress = message.Progress;
                    operationSpeed = message.Speed;
                    operationEta = message.Eta;
                    operationStage = "Downloading media…";
                    break;

                case YouTubeProcessMessageType.Title:
                    currentTitle = (message.Text ?? string.Empty).Trim();
                    AppendLog("Title: " + currentTitle);
                    break;

                case YouTubeProcessMessageType.OutputPath:
                    resultPath = (message.Text ?? string.Empty).Trim();
                    operationProgress = Math.Max(operationProgress, 0.99d);
                    operationStage = "Finalizing output…";
                    break;

                case YouTubeProcessMessageType.Log:
                    AppendLog(message.Text);
                    UpdateStageFromLog(message.Text);
                    break;
            }
        }

        private void CompleteDownload()
        {
            YouTubeDownloadResult result;
            try
            {
                if (downloadOperation.Completion.IsCanceled)
                {
                    result = new YouTubeDownloadResult
                    {
                        Cancelled = true,
                        Error = "The download was cancelled."
                    };
                }
                else if (downloadOperation.Completion.IsFaulted)
                {
                    result = new YouTubeDownloadResult
                    {
                        Error = downloadOperation.Completion.Exception != null
                            ? downloadOperation.Completion.Exception.GetBaseException().Message
                            : "The download failed."
                    };
                }
                else
                {
                    result = downloadOperation.Completion.Result;
                }
            }
            catch (Exception exception)
            {
                result = new YouTubeDownloadResult { Error = exception.Message };
            }

            if (string.IsNullOrEmpty(resultPath) && !string.IsNullOrEmpty(result.OutputPath))
                resultPath = result.OutputPath.Trim();
            if (string.IsNullOrEmpty(currentTitle) && !string.IsNullOrEmpty(result.Title))
                currentTitle = result.Title.Trim();

            downloadOperation.Dispose();
            downloadOperation = null;
            operationKind = YouTubeOperationKind.None;

            if (result.Success)
            {
                operationProgress = 1d;
                operationStage = "Completed";
                operationSpeed = string.Empty;
                operationEta = string.Empty;
                SetSuccessResult(resultPath);
                AppendLog("Completed successfully." + (string.IsNullOrEmpty(resultPath) ? string.Empty : " Output: " + resultPath));
                ImportAndSelectResult(false);
                VideoRackEditorUI.ShowNotification(this, "YouTube download completed");
            }
            else if (result.Cancelled)
            {
                operationStage = "Cancelled";
                SetCancelledResult();
                AppendLog("Download cancelled.");
            }
            else
            {
                operationStage = "Failed";
                var error = string.IsNullOrEmpty(result.Error)
                    ? "yt-dlp exited with code " + result.ExitCode + "."
                    : result.Error;
                SetFailureResult(error);
                AppendLog("ERROR: " + error);
            }
        }

        private void CancelActiveOperation()
        {
            if (operationKind == YouTubeOperationKind.InstallingTools && installCancellation != null)
            {
                operationStage = "Cancelling tool installation…";
                installCancellation.Cancel();
                AppendLog("Cancellation requested for tool installation.");
            }
            else if (operationKind == YouTubeOperationKind.Downloading && downloadOperation != null)
            {
                operationStage = "Cancelling download…";
                downloadOperation.Cancel();
                AppendLog("Cancellation requested for download.");
            }
        }

        private void RefreshToolchain()
        {
            try
            {
                toolchain = YouTubeToolchainManager.ResolvePaths(
                    customYtDlpPath,
                    customDenoPath,
                    customFfmpegPath);
            }
            catch (Exception exception)
            {
                toolchain = null;
                AppendLog("Toolchain refresh failed: " + exception.Message);
            }

            Repaint();
        }

        private void DrawToolStatus(string label, string path)
        {
            var exists = !string.IsNullOrEmpty(path) && File.Exists(path);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(label, GUILayout.Width(70f));
                EditorGUILayout.LabelField(exists ? "Ready" : "Missing", exists ? EditorStyles.miniBoldLabel : EditorStyles.miniLabel, GUILayout.Width(54f));
                EditorGUILayout.LabelField(string.IsNullOrEmpty(path) ? "—" : path, EditorStyles.miniLabel);
            }
        }

        private static string DrawExecutablePathField(string label, string value, string dialogTitle)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                var nextValue = EditorGUILayout.TextField(label, value ?? string.Empty);
                if (GUILayout.Button("Browse…", GUILayout.Width(70f)))
                {
                    var selected = EditorUtility.OpenFilePanel(
                        dialogTitle,
                        GetExistingDirectoryOrFallback(nextValue),
#if UNITY_EDITOR_WIN
                        "exe"
#else
                        string.Empty
#endif
                    );
                    if (!string.IsNullOrEmpty(selected))
                        nextValue = selected;
                }
                return nextValue;
            }
        }

        private string GetHeaderStatus()
        {
            switch (operationKind)
            {
                case YouTubeOperationKind.InstallingTools:
                    return "Installing";
                case YouTubeOperationKind.Downloading:
                    return "Downloading";
                default:
                    return toolchain != null && toolchain.IsReady ? "Ready" : "Setup required";
            }
        }

        private string GetProgressLabel()
        {
            if (operationKind == YouTubeOperationKind.InstallingTools)
                return "Tools  " + Math.Round(operationProgress * 100d).ToString("0") + "%";
            return Math.Round(operationProgress * 100d).ToString("0") + "%";
        }

        private static string GetPresetDescription(YouTubeDownloadPreset value)
        {
            switch (value)
            {
                case YouTubeDownloadPreset.CompatibleMp4:
                    return "Prefers H.264 video plus AAC/M4A audio and limits resolution to 1080p for broad Unity VideoPlayer compatibility.";
                case YouTubeDownloadPreset.BestQuality:
                    return "Downloads the best available video and audio streams and merges them to MKV. The result may use VP9/AV1 and may need conversion before Unity playback.";
                case YouTubeDownloadPreset.AudioWav:
                    return "Extracts the best available audio and converts it to uncompressed WAV using FFmpeg.";
                case YouTubeDownloadPreset.AudioMp3:
                    return "Extracts the best available audio and converts it to high-quality MP3 using FFmpeg.";
                default:
                    return string.Empty;
            }
        }

        private static string GetDisabledDownloadReason(bool rightsAreConfirmed, bool urlIsValid, bool outputIsSpecified, bool toolsAreReady)
        {
            if (!rightsAreConfirmed)
                return "Confirm the rights/permission statement above.";
            if (!urlIsValid)
                return "Paste a valid single-video YouTube URL.";
            if (!outputIsSpecified)
                return "Select an output folder.";
            if (!toolsAreReady)
                return "Install/resolve yt-dlp, Deno, and FFmpeg before downloading.";
            return string.Empty;
        }

        private static string BuildMissingToolMessage(YouTubeToolchainPaths paths)
        {
            if (paths == null)
                return "The download toolchain could not be resolved.";

            var builder = new StringBuilder("Required executable(s) missing:");
            if (!paths.HasYtDlp)
                builder.Append(" yt-dlp");
            if (!paths.HasDeno)
                builder.Append(" Deno");
            if (!paths.HasFfmpeg)
                builder.Append(" FFmpeg");
            builder.Append('.');
            return builder.ToString();
        }

        private void UpdateStageFromLog(string line)
        {
            if (string.IsNullOrEmpty(line))
                return;

            if (line.IndexOf("[Merger]", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                operationStage = "Merging video and audio…";
                operationProgress = Math.Max(operationProgress, 0.99d);
            }
            else if (line.IndexOf("[ExtractAudio]", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                operationStage = "Extracting audio…";
                operationProgress = Math.Max(operationProgress, 0.99d);
            }
            else if (line.IndexOf("[VideoConvertor]", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     line.IndexOf("[VideoRemuxer]", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                operationStage = "Finalizing media…";
                operationProgress = Math.Max(operationProgress, 0.99d);
            }
        }

        private void RevealResult()
        {
            if (string.IsNullOrEmpty(resultPath))
                return;

            var revealPath = File.Exists(resultPath) ? resultPath : Path.GetDirectoryName(resultPath);
            if (!string.IsNullOrEmpty(revealPath))
                EditorUtility.RevealInFinder(revealPath);
        }

        private void ImportAndSelectResult(bool select)
        {
            string assetPath;
            if (!TryGetAssetPath(resultPath, out assetPath))
                return;

            AssetDatabase.Refresh();
            if (File.Exists(resultPath))
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);

            if (!select)
                return;

            var asset = AssetDatabase.LoadMainAssetAtPath(assetPath);
            if (asset != null)
            {
                Selection.activeObject = asset;
                EditorGUIUtility.PingObject(asset);
            }
        }

        private static bool TryGetAssetPath(string fullPath, out string assetPath)
        {
            assetPath = null;
            if (string.IsNullOrEmpty(fullPath))
                return false;

            try
            {
                var normalizedPath = Path.GetFullPath(fullPath);
                var normalizedAssets = Path.GetFullPath(Application.dataPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
#if UNITY_EDITOR_WIN
                const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
#else
                const StringComparison comparison = StringComparison.Ordinal;
#endif
                if (!normalizedPath.StartsWith(normalizedAssets, comparison))
                    return false;

                var relativePath = normalizedPath.Substring(normalizedAssets.Length)
                    .Replace(Path.DirectorySeparatorChar, '/')
                    .Replace(Path.AltDirectorySeparatorChar, '/');
                assetPath = "Assets/" + relativePath;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void AppendLog(string text)
        {
            if (string.IsNullOrEmpty(text))
                return;

            log.Append('[')
                .Append(DateTime.Now.ToString("HH:mm:ss"))
                .Append("] ")
                .AppendLine(text);

            if (log.Length > MaximumLogCharacters)
                log.Remove(0, log.Length - MaximumLogCharacters);

            logScroll.y = float.MaxValue;
        }

        private void ClearResult()
        {
            hasResult = false;
            resultSuccess = false;
            resultCancelled = false;
            resultPath = string.Empty;
            resultError = string.Empty;
        }

        private void SetSuccessResult(string path)
        {
            hasResult = true;
            resultSuccess = true;
            resultCancelled = false;
            resultPath = path ?? string.Empty;
            resultError = string.Empty;
        }

        private void SetCancelledResult()
        {
            hasResult = true;
            resultSuccess = false;
            resultCancelled = true;
            resultError = string.Empty;
        }

        private void SetFailureResult(string error)
        {
            hasResult = true;
            resultSuccess = false;
            resultCancelled = false;
            resultError = error ?? "The operation failed.";
        }

        private void LoadPreferences()
        {
            outputDirectory = EditorPrefs.GetString(PreferencePrefix + "OutputDirectory", string.Empty);
            preset = (YouTubeDownloadPreset)Math.Max(0, Math.Min(3, EditorPrefs.GetInt(PreferencePrefix + "Preset", 0)));
            overwrite = EditorPrefs.GetBool(PreferencePrefix + "Overwrite", false);
            concurrentFragments = Math.Max(1, Math.Min(8, EditorPrefs.GetInt(PreferencePrefix + "ConcurrentFragments", 4)));
            showAdvanced = EditorPrefs.GetBool(PreferencePrefix + "ShowAdvanced", false);
            showLog = EditorPrefs.GetBool(PreferencePrefix + "ShowLog", true);
            customYtDlpPath = EditorPrefs.GetString(PreferencePrefix + "CustomYtDlpPath", string.Empty);
            customDenoPath = EditorPrefs.GetString(PreferencePrefix + "CustomDenoPath", string.Empty);
            customFfmpegPath = EditorPrefs.GetString(PreferencePrefix + "CustomFfmpegPath", string.Empty);
        }

        private void SavePreferences()
        {
            EditorPrefs.SetString(PreferencePrefix + "OutputDirectory", outputDirectory ?? string.Empty);
            EditorPrefs.SetInt(PreferencePrefix + "Preset", (int)preset);
            EditorPrefs.SetBool(PreferencePrefix + "Overwrite", overwrite);
            EditorPrefs.SetInt(PreferencePrefix + "ConcurrentFragments", concurrentFragments);
            EditorPrefs.SetBool(PreferencePrefix + "ShowAdvanced", showAdvanced);
            EditorPrefs.SetBool(PreferencePrefix + "ShowLog", showLog);
            EditorPrefs.SetString(PreferencePrefix + "CustomYtDlpPath", customYtDlpPath ?? string.Empty);
            EditorPrefs.SetString(PreferencePrefix + "CustomDenoPath", customDenoPath ?? string.Empty);
            EditorPrefs.SetString(PreferencePrefix + "CustomFfmpegPath", customFfmpegPath ?? string.Empty);
        }

        private static string GetDefaultOutputDirectory()
        {
            var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            if (!string.IsNullOrEmpty(videos) && Directory.Exists(videos))
                return Path.Combine(videos, "VLiveKit Downloads");

            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (!string.IsNullOrEmpty(desktop) && Directory.Exists(desktop))
                return Path.Combine(desktop, "VLiveKit Downloads");

            return Path.GetFullPath(Path.Combine(Application.dataPath, "..", "VLiveKit Downloads"));
        }

        private static string GetExistingDirectoryOrFallback(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path))
                {
                    var fullPath = Path.GetFullPath(path);
                    if (Directory.Exists(fullPath))
                        return fullPath;

                    var parent = Path.GetDirectoryName(fullPath);
                    if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                        return parent;
                }
            }
            catch
            {
                // Fall through to the project root.
            }

            return Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        }
    }
}
#endif
