using System.Drawing;
using System.Globalization;
using Anata.Android;
using Anata.Catalog;
using Anata.Config;
using Anata.Core;
using Anata.Gui.Profile;
using Anata.Workflow;

namespace Anata.Gui.Debug;

internal enum DebugAction
{
    Connection,
    Screenshot,
    Record,
    Ocr,
    Detect,
    Template,
    Zoom,
    Obstacles,
    TapCenter,
    TapPoint,
}

internal sealed class DebugController
{
    private readonly Func<string?> _getSelectedProfile;
    private readonly Func<string, ProfileSession> _getOrCreateSession;
    private readonly Action<string> _appendOutput;

    private bool _closing;
    private bool _debugBusy;
    private bool _recording;
    private bool _zoomBusy;
    private Task? _zoomTask;
    private CancellationTokenSource? _debugCts;

    public DebugController(
        Func<string?> getSelectedProfile,
        Func<string, ProfileSession> getOrCreateSession,
        Action<string> appendOutput
    )
    {
        _getSelectedProfile = getSelectedProfile;
        _getOrCreateSession = getOrCreateSession;
        _appendOutput = appendOutput;
    }

    public bool IsBusy => _debugBusy;

    public bool IsRecording => _recording;

    public bool IsZoomBusy => _zoomBusy;

    public bool IsClosing => _closing;

    public event EventHandler? StateChanged;

    public async Task RequestActionAsync(
        DebugAction action,
        string? templateKey,
        string? tapXText,
        string? tapYText
    )
    {
        try
        {
            await RunActionAsync(action, templateKey, tapXText, tapYText).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _appendOutput(Logger.FormatEntry("ERROR", $"Debug action failed: {ex.Message}"));
        }
    }

    public void BeginShutdown()
    {
        if (_closing)
        {
            return;
        }

        _closing = true;
        CancelAction();
        RaiseChanged();
    }

    public void CancelAction()
    {
        var cts = _debugCts;
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Action already finished and disposed its token.
        }
    }

    private async Task RunActionAsync(
        DebugAction action,
        string? templateKey,
        string? tapXText,
        string? tapYText
    )
    {
        if (_closing)
        {
            return;
        }

        if (_recording && action == DebugAction.Record)
        {
            CancelAction();
            return;
        }

        if (_debugBusy && !(_recording && action == DebugAction.Zoom && !_zoomBusy))
        {
            return;
        }

        var name = _getSelectedProfile();
        if (name is null)
        {
            return;
        }

        string? resolvedTemplateKey = null;
        if (action == DebugAction.Template)
        {
            resolvedTemplateKey = templateKey?.Trim();
            if (string.IsNullOrEmpty(resolvedTemplateKey))
            {
                _appendOutput(
                    Logger.FormatEntry("WARN", "Enter a template key first (e.g. Bar_King)")
                );
                return;
            }
        }

        Point? tapPoint = null;
        if (action == DebugAction.TapPoint)
        {
            if (!TryParseTapPoint(tapXText, tapYText, out var point))
            {
                _appendOutput(
                    Logger.FormatEntry(
                        "WARN",
                        "Tap Point needs non-negative integer X and Y coordinates"
                    )
                );
                return;
            }

            tapPoint = point;
        }

        AppConfig config;
        string profileDirectory;
        string adbPath;
        string adbSerial;
        List<string> configWarnings = [];
        try
        {
            (config, profileDirectory, adbPath, adbSerial) = WorkflowRunner.LoadResolved(
                name,
                configWarnings.Add
            );
        }
        catch (Exception ex)
        {
            _appendOutput(
                Logger.FormatEntry("ERROR", $"Could not load profile '{name}': {ex.Message}")
            );
            return;
        }

        var session = _getOrCreateSession(name);
        foreach (var warning in configWarnings)
        {
            var entry = Logger.FormatEntry("WARN", warning);
            _appendOutput(entry);
            session.AddLine(entry);
        }

        if (_debugBusy)
        {
            // A recording is already running, so run Zoom Out alongside it and
            // let the recording keep capturing the zoom-out instead of stopping.
            await RunZoomAlongsideRecordingAsync(
                    name,
                    session,
                    config,
                    profileDirectory,
                    adbPath,
                    adbSerial
                )
                .ConfigureAwait(true);
            return;
        }

        _debugBusy = true;
        _recording = action == DebugAction.Record;
        var cts = new CancellationTokenSource();
        _debugCts = cts;
        RaiseChanged();
        try
        {
            await InvokeRunnerAsync(
                    action,
                    session,
                    config,
                    profileDirectory,
                    adbPath,
                    adbSerial,
                    resolvedTemplateKey,
                    tapPoint,
                    $"Running '{ActionName(action)}' on '{name}' (instance={config.EmulatorInstance}, serial={adbSerial})",
                    "Debug action failed",
                    cts.Token
                )
                .ConfigureAwait(true);
        }
        finally
        {
            _recording = false;
            if (_zoomTask is { } zoomTask)
            {
                cts.Cancel();
                await zoomTask.ConfigureAwait(true);
            }

            var wasCancelled = cts.IsCancellationRequested;
            _debugBusy = false;
            if (ReferenceEquals(_debugCts, cts))
            {
                _debugCts = null;
            }
            cts.Dispose();
            if (!_closing && !wasCancelled)
            {
                _appendOutput(Logger.FormatEntry("INFO", $"Finished '{ActionName(action)}'"));
            }
            RaiseChanged();
        }
    }

    private async Task RunZoomAlongsideRecordingAsync(
        string name,
        ProfileSession session,
        AppConfig config,
        string profileDirectory,
        string adbPath,
        string adbSerial
    )
    {
        var cts = _debugCts;
        if (cts is null)
        {
            return;
        }

        _zoomBusy = true;
        var zoomTask = InvokeRunnerAsync(
            DebugAction.Zoom,
            session,
            config,
            profileDirectory,
            adbPath,
            adbSerial,
            templateKey: null,
            tapPoint: null,
            $"Running '{ActionName(DebugAction.Zoom)}' alongside recording on '{name}' (instance={config.EmulatorInstance}, serial={adbSerial})",
            "Zoom out failed",
            cts.Token
        );
        _zoomTask = zoomTask;
        RaiseChanged();
        try
        {
            await zoomTask.ConfigureAwait(true);
        }
        finally
        {
            if (ReferenceEquals(_zoomTask, zoomTask))
            {
                _zoomTask = null;
            }
            _zoomBusy = false;
            if (!_closing)
            {
                RaiseChanged();
            }
        }
    }

    private async Task InvokeRunnerAsync(
        DebugAction action,
        ProfileSession session,
        AppConfig config,
        string profileDirectory,
        string adbPath,
        string adbSerial,
        string? templateKey,
        Point? tapPoint,
        string startMessage,
        string errorPrefix,
        CancellationToken token
    )
    {
        _appendOutput(Logger.FormatEntry("INFO", startMessage));
        try
        {
            await Task.Run(
                    () =>
                        RunActionCoreAsync(
                            action,
                            config,
                            profileDirectory,
                            adbPath,
                            adbSerial,
                            line =>
                            {
                                _appendOutput(line);
                                session.AddLine(line);
                            },
                            templateKey,
                            tapPoint,
                            token
                        ),
                    token
                )
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            _appendOutput(Logger.FormatEntry("INFO", $"Cancelled '{ActionName(action)}'"));
        }
        catch (Exception ex)
        {
            _appendOutput(Logger.FormatEntry("ERROR", $"{errorPrefix}: {ex.Message}"));
        }
    }

    private static bool TryParseTapPoint(string? xText, string? yText, out Point point)
    {
        point = default;
        if (
            !int.TryParse(
                xText?.Trim(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var tapX
            )
            || !int.TryParse(
                yText?.Trim(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var tapY
            )
        )
        {
            return false;
        }

        point = new Point(tapX, tapY);
        return true;
    }

    private static string ActionName(DebugAction action) =>
        action switch
        {
            DebugAction.Connection => "connection",
            DebugAction.Screenshot => "screenshot",
            DebugAction.Record => "record",
            DebugAction.Ocr => "ocr",
            DebugAction.Detect => "detect",
            DebugAction.Template => "template",
            DebugAction.Zoom => "zoom",
            DebugAction.Obstacles => "obstacles",
            DebugAction.TapCenter => "tap-center",
            DebugAction.TapPoint => "tap-point",
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
        };

    private static async Task RunActionCoreAsync(
        DebugAction action,
        AppConfig config,
        string profileDirectory,
        string adbPath,
        string adbSerial,
        Action<string> log,
        string? templateKey,
        Point? tapPoint,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(log);

        using var logger = new Logger(
            Path.Combine(profileDirectory, ProfileManager.LogsDirectoryName),
            config.LogRetentionDays,
            config.LogMaxSizeMb,
            log
        );
        try
        {
            using var device = new AdbDevice(adbPath, adbSerial, logger);
            var appState = new AppState() { RunState = true };
            Vision? vision = null;
            try
            {
                Vision GetVision(bool loadTemplates = true) =>
                    vision ??= new Vision(device, logger: logger, loadTemplates: loadTemplates);

                if (
                    action
                    is DebugAction.Zoom
                        or DebugAction.Obstacles
                        or DebugAction.TapCenter
                        or DebugAction.TapPoint
                )
                {
                    await device
                        .EnsureMinitouchBinaryAsync(cancellationToken)
                        .ConfigureAwait(false);
                }

                switch (action)
                {
                    case DebugAction.Connection:
                        await device.ConnectAsync(cancellationToken).ConfigureAwait(false);
                        var connected = await device
                            .IsConnectedAsync(cancellationToken)
                            .ConfigureAwait(false);
                        logger.Info(
                            $"ADB connection check for {adbSerial}: {(connected ? "connected" : "not connected")}"
                        );
                        break;
                    case DebugAction.Screenshot:
                        await ScreenshotAsync(device, profileDirectory, logger, cancellationToken)
                            .ConfigureAwait(false);
                        break;
                    case DebugAction.Record:
                        await RecordAsync(device, profileDirectory, logger, cancellationToken)
                            .ConfigureAwait(false);
                        break;
                    case DebugAction.Ocr:
                        await ReadScreenAsync(device, logger, cancellationToken)
                            .ConfigureAwait(false);
                        break;
                    case DebugAction.Detect:
                        await DetectScreensAsync(device, logger, cancellationToken)
                            .ConfigureAwait(false);
                        break;
                    case DebugAction.Template:
                        await TestTemplateAsync(
                                GetVision(),
                                logger,
                                templateKey!,
                                cancellationToken
                            )
                            .ConfigureAwait(false);
                        break;
                    case DebugAction.Zoom:
                        var zoomContext = new WorkflowContext(
                            logger,
                            config,
                            appState,
                            device,
                            GetVision(loadTemplates: false),
                            builderBase: false,
                            runOnce: false
                        );
                        await zoomContext.ZoomOutAsync(cancellationToken).ConfigureAwait(false);
                        break;
                    case DebugAction.Obstacles:
                        var obstacleOutcome = await WorkflowRunner
                            .HandleObstaclesOnceAsync(
                                logger,
                                config,
                                appState,
                                device,
                                GetVision(loadTemplates: false),
                                cancellationToken
                            )
                            .ConfigureAwait(false);
                        logger.Info($"Obstacle check result: {obstacleOutcome}");
                        break;
                    case DebugAction.TapCenter:
                        var centerFrame = await device
                            .CaptureAsync(cancellationToken)
                            .ConfigureAwait(false);
                        await device
                            .TapAsync(
                                centerFrame.Width / 2,
                                centerFrame.Height / 2,
                                cancellationToken: cancellationToken
                            )
                            .ConfigureAwait(false);
                        logger.Info(
                            $"Tapped screen center ({centerFrame.Width / 2},{centerFrame.Height / 2})"
                        );
                        break;
                    case DebugAction.TapPoint:
                        var point = tapPoint!.Value;
                        await device
                            .TapAsync(point.X, point.Y, cancellationToken: cancellationToken)
                            .ConfigureAwait(false);
                        logger.Info($"Tapped ({point.X},{point.Y})");
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(action), action, null);
                }
            }
            finally
            {
                vision?.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
            logger.Info($"Cancelled '{ActionName(action)}'");
        }
        catch (Exception ex)
        {
            logger.Error($"Debug action '{ActionName(action)}' failed", ex);
        }
    }

    private static async Task ScreenshotAsync(
        AdbDevice device,
        string profileDirectory,
        Logger logger,
        CancellationToken cancellationToken
    )
    {
        var frame = await device.CaptureAsync(cancellationToken).ConfigureAwait(false);
        var captureDirectory = Path.Combine(profileDirectory, ProfileManager.CapturesDirectoryName);
        Directory.CreateDirectory(captureDirectory);
        var capturedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var path = Path.Combine(captureDirectory, $"{capturedAt}.png");
        SavePng(frame, path);
        logger.Info($"Saved screenshot ({frame.Width}x{frame.Height})");
        logger.Debug($"path='{path}'");
    }

    private static async Task RecordAsync(
        AdbDevice device,
        string profileDirectory,
        Logger logger,
        CancellationToken cancellationToken
    )
    {
        var captureDirectory = Path.Combine(profileDirectory, ProfileManager.CapturesDirectoryName);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture);
        var folder = Path.Combine(captureDirectory, stamp);

        logger.Info("Recording lossless PNG frames");
        logger.Debug("Click 'Stop Recording' or 'Stop Action' to stop; duplicate frames skipped");
        var saved = 0;
        var skipped = 0;
        ImageFrame? previous = null;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var frame = await device.CaptureAsync(cancellationToken).ConfigureAwait(false);
                if (previous is not null && FramesEqual(previous, frame))
                {
                    skipped++;
                    continue;
                }

                if (saved == 0)
                {
                    Directory.CreateDirectory(folder);
                }

                saved++;
                var capturedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var fileName = string.Create(
                    CultureInfo.InvariantCulture,
                    $"{capturedAt}-{saved:D4}.png"
                );
                SavePng(frame, Path.Combine(folder, fileName));
                previous = frame;
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when stopping the recording.
        }
        finally
        {
            if (saved > 0)
            {
                logger.Info($"Saved recording: {saved} unique frame(s)");
                logger.Debug($"folder='{folder}' skippedDuplicates={skipped}");
            }
            else if (cancellationToken.IsCancellationRequested)
            {
                logger.Info("Stopped recording before any frames were captured");
            }
        }
    }

    private static bool FramesEqual(ImageFrame first, ImageFrame second)
    {
        if (first.Width != second.Width || first.Height != second.Height)
        {
            return false;
        }

        var byteCount = first.Width * first.Height * 4;
        return first.Rgba.AsSpan(0, byteCount).SequenceEqual(second.Rgba.AsSpan(0, byteCount));
    }

    private static async Task ReadScreenAsync(
        AdbDevice device,
        Logger logger,
        CancellationToken cancellationToken
    )
    {
        var frame = await device.CaptureAsync(cancellationToken).ConfigureAwait(false);
        var resources = VillageResources.Read(frame, cancellationToken);
        logger.Info(
            $"Village resources: G={VillageResources.FormatAmount(resources.Gold)} "
                + $"E={VillageResources.FormatAmount(resources.Elixir)} "
                + $"DE={VillageResources.FormatAmount(resources.DarkElixir)} "
                + $"Gems={VillageResources.FormatAmount(resources.Gems)} "
                + $"Builders={VillageResources.FormatBuilders(resources.Builders)}"
        );
        logger.Debug($"hasDark={resources.HasDarkElixir}");
    }

    private static async Task DetectScreensAsync(
        AdbDevice device,
        Logger logger,
        CancellationToken cancellationToken
    )
    {
        var frame = await device.CaptureAsync(cancellationToken).ConfigureAwait(false);
        (string Name, VisionSpec Spec)[] screens =
        [
            ("MainScreen", ScreenCatalog.MainScreen),
            ("HomeVillageScreen", ScreenCatalog.HomeVillageScreen),
            ("BuilderBaseScreen", ScreenCatalog.BuilderBaseScreen),
            ("BattleButton", ScreenCatalog.BattleButton),
            ("EndBattleButton", ScreenCatalog.EndBattleButton),
        ];
        foreach (var (name, spec) in screens)
        {
            var found = Vision.MatchPixels(frame, spec);
            logger.Info($"Screen check '{name}': {(found ? "found" : "not found")}");
        }
    }

    private static async Task TestTemplateAsync(
        Vision vision,
        Logger logger,
        string templateKey,
        CancellationToken cancellationToken
    )
    {
        var frame = await vision.CaptureAsync(cancellationToken).ConfigureAwait(false);
        var match = vision.SearchBest([new TemplateSpec(templateKey)], frame, cancellationToken);
        if (match is null)
        {
            logger.Info($"Template '{templateKey}' did not match");
            return;
        }

        logger.Info($"Template '{match.Key}' matched at ({match.Center.X},{match.Center.Y})");
        logger.Debug(
            $"score={match.Score:0.00} bounds={match.Bounds.X},{match.Bounds.Y},{match.Bounds.Width}x{match.Bounds.Height}"
        );
    }

    private static void SavePng(ImageFrame frame, string path)
    {
        using var rgba = OpenCvSharp.Mat.WrapPixelData(
            frame.Height,
            frame.Width,
            OpenCvSharp.MatType.CV_8UC4,
            frame.Rgba,
            0
        );
        using var bgra = new OpenCvSharp.Mat();
        OpenCvSharp.Cv2.CvtColor(rgba, bgra, OpenCvSharp.ColorConversionCodes.RGBA2BGRA);
        if (!OpenCvSharp.Cv2.ImWrite(path, bgra))
        {
            throw new IOException($"Failed to save PNG screenshot to '{path}'.");
        }
    }

    private void RaiseChanged() => StateChanged?.Invoke(this, EventArgs.Empty);
}
