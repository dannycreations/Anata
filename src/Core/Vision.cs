using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using Anata.Android;
using Anata.Config;

namespace Anata.Core;

internal sealed record ImageFrame
{
    public readonly byte[] Rgba;
    public readonly int Width;
    public readonly int Height;

    public ImageFrame(byte[] rgba, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(rgba);
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        if ((long)width * height > rgba.Length / 4)
        {
            throw new ArgumentException(
                "Frame buffer is shorter than width * height * 4 bytes.",
                nameof(rgba)
            );
        }

        Rgba = rgba;
        Width = width;
        Height = height;
    }

    public static ImageFrame FromBitmap(Bitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        var width = bitmap.Width;
        var height = bitmap.Height;
        var rgba = new byte[checked(width * height * 4)];
        CopyBitmapRows(bitmap, rgba, ImageLockMode.ReadOnly);
        SwapRedBlue(rgba);
        return new ImageFrame(rgba, width, height);
    }

    internal static void CopyBitmapRows(Bitmap bitmap, byte[] buffer, ImageLockMode mode)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        ArgumentNullException.ThrowIfNull(buffer);
        if (mode is not (ImageLockMode.ReadOnly or ImageLockMode.WriteOnly))
        {
            throw new ArgumentOutOfRangeException(
                nameof(mode),
                mode,
                "Expected ReadOnly or WriteOnly."
            );
        }

        var width = bitmap.Width;
        var height = bitmap.Height;
        var rowBytes = checked(width * 4);
        var totalBytes = checked(rowBytes * height);
        if (buffer.Length < totalBytes)
        {
            throw new ArgumentException(
                "Buffer is shorter than width * height * 4 bytes.",
                nameof(buffer)
            );
        }

        var data = bitmap.LockBits(
            new Rectangle(0, 0, width, height),
            mode,
            PixelFormat.Format32bppArgb
        );
        try
        {
            if (data.Stride == rowBytes)
            {
                if (mode == ImageLockMode.ReadOnly)
                {
                    Marshal.Copy(data.Scan0, buffer, 0, totalBytes);
                }
                else
                {
                    Marshal.Copy(buffer, 0, data.Scan0, totalBytes);
                }
            }
            else
            {
                for (var y = 0; y < height; y++)
                {
                    var rowPtr = IntPtr.Add(data.Scan0, y * data.Stride);
                    if (mode == ImageLockMode.ReadOnly)
                    {
                        Marshal.Copy(rowPtr, buffer, y * rowBytes, rowBytes);
                    }
                    else
                    {
                        Marshal.Copy(buffer, y * rowBytes, rowPtr, rowBytes);
                    }
                }
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    internal static void SwapRedBlue(byte[] buffer)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        for (var i = 0; i < buffer.Length; i += 4)
        {
            (buffer[i], buffer[i + 2]) = (buffer[i + 2], buffer[i]);
        }
    }
}

internal sealed record MatchResult(string Key, Rectangle Bounds, double Score)
{
    public Point Center => new(Bounds.X + Bounds.Width / 2, Bounds.Y + Bounds.Height / 2);
}

public abstract record PixelTarget;

public sealed record PixelPoint(int X, int Y, int Rgb, int Tolerance = 0) : PixelTarget;

public sealed record PixelRectangle(
    int X,
    int Y,
    int Width,
    int Height,
    int Rgb,
    int Tolerance,
    int MinPixels = 1
) : PixelTarget;

public sealed record PixelSpec(IReadOnlyList<PixelTarget> Target);

public sealed record TemplateSpec(string Key, Rectangle? Roi = null);

public sealed record ClickSpec
{
    public Point? Point { get; }
    public Rectangle? Rectangle { get; }
    public int DelayMs { get; }

    public ClickSpec(Point point, int delayMs = AppConstants.Delay3Ms)
    {
        Point = point;
        DelayMs = delayMs;
    }

    public ClickSpec(Rectangle rectangle, int delayMs = AppConstants.Delay3Ms)
    {
        Rectangle = rectangle;
        DelayMs = delayMs;
    }
}

public sealed record VisionSpec(
    IReadOnlyList<PixelSpec>? Pixels = null,
    IReadOnlyList<TemplateSpec>? Templates = null,
    ClickSpec? Click = null
);

internal sealed class Vision : IDisposable
{
    private const double TemplateThreshold = 0.8;

    private const double SuppressionOverlap = 0.3;

    private readonly AppState? _pauseState;
    private readonly Logger? _logger;
    private readonly bool _templatesLoaded;
    private readonly Func<CancellationToken, Task<ImageFrame>> _capture;
    private readonly Func<int, int, int, CancellationToken, Task>? _tap;
    private readonly Dictionary<string, (string Key, string Path)> _templatePaths = new(
        StringComparer.OrdinalIgnoreCase
    );
    private readonly Dictionary<string, TemplateVariant?> _variantByKey = new(
        StringComparer.OrdinalIgnoreCase
    );
    private readonly Dictionary<string, TemplateVariant[]> _resolvedByKey = new(
        StringComparer.OrdinalIgnoreCase
    );
    private readonly Dictionary<string, TemplateSpec[]> _templatesByPrefix = new(
        StringComparer.OrdinalIgnoreCase
    );
    private readonly HashSet<string> _warnedMissingTemplates = new(
        StringComparer.OrdinalIgnoreCase
    );
    private readonly Dictionary<Rectangle, OpenCvSharp.Mat> _cropCache = [];

    private ImageFrame? _cropFrame;
    private OpenCvSharp.Mat? _matchBuffer;

    private sealed record TemplateVariant(string Key, OpenCvSharp.Mat Template, double? MinScore);

    public Vision(
        AdbDevice? device,
        Func<CancellationToken, Task<ImageFrame>>? captureOverride = null,
        string? templatesDirectory = null,
        AppState? pauseState = null,
        Func<int, int, int, CancellationToken, Task>? tapOverride = null,
        Logger? logger = null,
        bool loadTemplates = true
    )
    {
        if (device is null && captureOverride is null)
        {
            throw new ArgumentNullException(
                nameof(device),
                "An AdbDevice is required unless captureOverride is provided."
            );
        }

        _capture = captureOverride ?? device!.CaptureAsync;
        _tap = tapOverride ?? (device is null ? null : device.TapAsync);
        _pauseState = pauseState;
        _logger = logger;
        try
        {
            if (loadTemplates)
            {
                LoadTemplates(templatesDirectory);
                _templatesLoaded = true;
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public static Task DelayAsync(int milliseconds, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        return milliseconds > 0 ? Task.Delay(milliseconds, cancellationToken) : Task.CompletedTask;
    }

    public async Task<ImageFrame> CaptureAsync(CancellationToken cancellationToken = default)
    {
        ReleaseCropCache();
        if (_pauseState is not null)
        {
            await _pauseState.WaitWhilePausedAsync(cancellationToken).ConfigureAwait(false);
        }

        return await _capture(cancellationToken).ConfigureAwait(false);
    }

    public bool TryMatch(
        VisionSpec spec,
        ImageFrame frame,
        CancellationToken cancellationToken,
        out Point? center
    )
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(frame);

        center = null;
        if (MatchPixels(frame, spec))
        {
            return true;
        }

        if (spec.Templates is { Count: > 0 })
        {
            var hit = SearchCore(
                spec.Templates,
                frame,
                roi: null,
                allMatches: null,
                findBest: false,
                cancellationToken
            );
            center = hit?.Center;
            return hit is not null;
        }

        return false;
    }

    public Task ClickAsync(VisionSpec spec, CancellationToken cancellationToken = default) =>
        TapClickSpecAsync(EnsureClickable(spec), cancellationToken);

    public async Task<bool> TryClickAsync(
        VisionSpec spec,
        ImageFrame frame,
        CancellationToken cancellationToken = default
    )
    {
        var click = EnsureClickable(spec);
        ArgumentNullException.ThrowIfNull(frame);
        if (!TryMatch(spec, frame, cancellationToken, out _))
        {
            return false;
        }

        await TapClickSpecAsync(click, cancellationToken).ConfigureAwait(false);
        return true;
    }

    public void Dispose()
    {
        ReleaseCropCache();
        _matchBuffer?.Dispose();
        _matchBuffer = null;

        foreach (var variant in _variantByKey.Values)
        {
            variant?.Template.Dispose();
        }

        _templatePaths.Clear();
        _variantByKey.Clear();
        _resolvedByKey.Clear();
        _templatesByPrefix.Clear();
        _warnedMissingTemplates.Clear();
    }

    private void EnsureTemplatesLoaded()
    {
        if (!_templatesLoaded)
        {
            throw new InvalidOperationException("Vision was created without loading templates.");
        }
    }

    private ClickSpec EnsureClickable(VisionSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (_tap is null)
        {
            throw new InvalidOperationException(
                "Vision has no tap handler configured for click operations."
            );
        }

        if (spec.Pixels is not { Count: > 0 } && spec.Templates is not { Count: > 0 })
        {
            throw new InvalidOperationException(
                "VisionSpec must define Pixels or Templates to verify the screen before clicking."
            );
        }

        var click = spec.Click;
        if (click is not ({ Rectangle: { Width: > 0, Height: > 0 } } or { Point: not null }))
        {
            throw new InvalidOperationException(
                "VisionSpec has no valid click target; cannot click."
            );
        }

        return click;
    }

    private async Task TapClickSpecAsync(ClickSpec click, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var resolved = click.Rectangle is { Width: > 0, Height: > 0 } region
            ? new Point(
                Random.Shared.Next(region.X, region.Right),
                Random.Shared.Next(region.Y, region.Bottom)
            )
            : click.Point!.Value;

        await _tap!(resolved.X, resolved.Y, click.DelayMs, cancellationToken).ConfigureAwait(false);
    }

    private OpenCvSharp.Mat GetCrop(ImageFrame frame, Rectangle searchArea)
    {
        if (!ReferenceEquals(_cropFrame, frame))
        {
            ReleaseCropCache();
            _cropFrame = frame;
        }

        if (!_cropCache.TryGetValue(searchArea, out var crop))
        {
            var fullArea = new Rectangle(0, 0, frame.Width, frame.Height);
            crop =
                searchArea != fullArea && _cropCache.TryGetValue(fullArea, out var fullBgr)
                    ? fullBgr.SubMat(
                        new OpenCvSharp.Rect(
                            searchArea.X,
                            searchArea.Y,
                            searchArea.Width,
                            searchArea.Height
                        )
                    )
                    : CreateBgr(frame, searchArea);
            _cropCache[searchArea] = crop;
        }

        return crop;
    }

    private void ReleaseCropCache()
    {
        foreach (var crop in _cropCache.Values)
        {
            crop.Dispose();
        }

        _cropCache.Clear();
        _cropFrame = null;
    }

    private void ReclaimMemory()
    {
        ReleaseCropCache();
        _matchBuffer?.Dispose();
        _matchBuffer = null;

        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    private static bool IsAllocationFailure(OpenCvSharp.OpenCVException ex) =>
        ex.Message.Contains("Failed to allocate", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("Insufficient memory", StringComparison.OrdinalIgnoreCase);

    private static string FormatMemoryDiagnostics()
    {
        using var process = Process.GetCurrentProcess();
        var gcInfo = GC.GetGCMemoryInfo();
        const double bytesPerMb = 1024.0 * 1024.0;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"procPrivate={process.PrivateMemorySize64 / bytesPerMb:0.0}MB procWS={process.WorkingSet64 / bytesPerMb:0.0}MB "
                + $"gcHeap={gcInfo.HeapSizeBytes / bytesPerMb:0.0}MB gcCommitted={gcInfo.TotalCommittedBytes / bytesPerMb:0.0}MB "
                + $"gcFrag={gcInfo.FragmentedBytes / bytesPerMb:0.0}MB sysLoad={gcInfo.MemoryLoadBytes / bytesPerMb:0.0}MB/{gcInfo.TotalAvailableMemoryBytes / bytesPerMb:0.0}MB "
                + $"is64Bit={Environment.Is64BitProcess}"
        );
    }

    private static Rectangle ResolveRoi(Rectangle? roi, ImageFrame frame)
    {
        if (roi is null)
        {
            return new Rectangle(0, 0, frame.Width, frame.Height);
        }
        return Rectangle.Intersect(roi.Value, new Rectangle(0, 0, frame.Width, frame.Height));
    }

    public IReadOnlyList<MatchResult> SearchTemplates(
        IReadOnlyList<TemplateSpec> templates,
        ImageFrame frame,
        CancellationToken cancellationToken,
        Rectangle? roi = null
    )
    {
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentNullException.ThrowIfNull(frame);
        cancellationToken.ThrowIfCancellationRequested();

        if (frame.Width <= 0 || frame.Height <= 0 || templates.Count == 0)
        {
            return [];
        }

        List<MatchResult> matches = [];
        SearchCore(templates, frame, roi, matches, findBest: false, cancellationToken);
        return matches;
    }

    public IReadOnlyList<MatchResult> SearchTemplatesByPrefix(
        string prefix,
        ImageFrame frame,
        CancellationToken cancellationToken,
        Rectangle? roi = null
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        return SearchTemplates(PrefixTemplates(prefix), frame, cancellationToken, roi);
    }

    public MatchResult? SearchBest(
        IReadOnlyList<TemplateSpec> templates,
        ImageFrame frame,
        CancellationToken cancellationToken,
        Rectangle? roi = null
    )
    {
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentNullException.ThrowIfNull(frame);
        cancellationToken.ThrowIfCancellationRequested();
        return SearchCore(
            templates,
            frame,
            roi,
            allMatches: null,
            findBest: true,
            cancellationToken
        );
    }

    public MatchResult? SearchBestByPrefix(
        string prefix,
        ImageFrame frame,
        CancellationToken cancellationToken,
        Rectangle? roi = null
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        return SearchBest(PrefixTemplates(prefix), frame, cancellationToken, roi);
    }

    private MatchResult? SearchCore(
        IReadOnlyList<TemplateSpec> templates,
        ImageFrame frame,
        Rectangle? roi,
        List<MatchResult>? allMatches,
        bool findBest,
        CancellationToken cancellationToken
    )
    {
        if (frame.Width <= 0 || frame.Height <= 0 || templates.Count == 0)
        {
            return null;
        }

        var methodArea = ResolveRoi(roi, frame);
        if (methodArea.Width <= 0 || methodArea.Height <= 0)
        {
            return null;
        }

        MatchResult? best = null;
        foreach (var spec in templates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryPrepareSearch(spec, methodArea, out var searchArea, out var variants))
            {
                continue;
            }

            var specStartIndex = allMatches?.Count ?? 0;
            OpenCvSharp.Mat? crop = null;
            foreach (var variant in variants)
            {
                var template = variant.Template;
                if (template.Width > searchArea.Width || template.Height > searchArea.Height)
                {
                    continue;
                }

                var threshold = variant.MinScore ?? TemplateThreshold;
                var retryStartCount = allMatches?.Count ?? 0;
                Stopwatch? allocationTimer = null;
                MatchResult? candidate = null;
                while (true)
                {
                    try
                    {
                        crop ??= GetCrop(frame, searchArea);
                        _matchBuffer ??= new OpenCvSharp.Mat();
                        if (allMatches is not null)
                        {
                            FindAll(
                                template,
                                crop,
                                _matchBuffer,
                                searchArea,
                                threshold,
                                allMatches,
                                spec.Key,
                                specStartIndex,
                                cancellationToken
                            );
                        }
                        else
                        {
                            candidate = Find(
                                spec.Key,
                                template,
                                crop,
                                _matchBuffer,
                                searchArea,
                                threshold
                            );
                        }
                        break;
                    }
                    catch (OpenCvSharp.OpenCVException ex) when (IsAllocationFailure(ex))
                    {
                        if (allMatches is not null && allMatches.Count > retryStartCount)
                        {
                            allMatches.RemoveRange(
                                retryStartCount,
                                allMatches.Count - retryStartCount
                            );
                        }

                        if (
                            !TryRecoverFromAllocationFailure(
                                variant,
                                searchArea,
                                threshold,
                                ref allocationTimer,
                                ex,
                                cancellationToken
                            )
                        )
                        {
                            throw;
                        }

                        crop = null;
                    }
                }

                if (allMatches is not null || candidate is null)
                {
                    continue;
                }

                if (!findBest)
                {
                    return candidate;
                }

                if (best is null || candidate.Score > best.Score)
                {
                    best = candidate;
                }
            }
        }

        return best;
    }

    private bool TryRecoverFromAllocationFailure(
        TemplateVariant variant,
        Rectangle searchArea,
        double threshold,
        ref Stopwatch? allocationTimer,
        OpenCvSharp.OpenCVException ex,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var context = string.Create(
            CultureInfo.InvariantCulture,
            $"templateSize={variant.Template.Width}x{variant.Template.Height} roi={searchArea.Width}x{searchArea.Height} threshold={threshold:0.00} limit={AppConstants.TimeoutMs / 1000}s"
        );

        if (allocationTimer is null)
        {
            allocationTimer = Stopwatch.StartNew();
            _logger?.Warn(
                $"OpenCV allocation failed for template '{variant.Key}'; reclaiming memory and retrying"
            );
            _logger?.Debug($"{context} err='{ex.Message}' {FormatMemoryDiagnostics()}");
            ReclaimMemory();
            return true;
        }

        if (allocationTimer.ElapsedMilliseconds >= AppConstants.TimeoutMs)
        {
            _logger?.Debug(
                $"elapsed={allocationTimer.Elapsed.TotalSeconds:0.0}s {context} {FormatMemoryDiagnostics()}"
            );
            _logger?.Error(
                $"OpenCV allocation failed for template '{variant.Key}' after {allocationTimer.Elapsed.TotalSeconds:0.0}s",
                ex
            );
            return false;
        }

        cancellationToken.WaitHandle.WaitOne(AppConstants.DelayMs);
        cancellationToken.ThrowIfCancellationRequested();
        _logger?.Warn(
            $"OpenCV allocation retry still failing for template '{variant.Key}'; reclaiming memory again"
        );
        _logger?.Debug(
            $"elapsed={allocationTimer.Elapsed.TotalSeconds:0.0}s {context} err='{ex.Message}' {FormatMemoryDiagnostics()}"
        );
        ReclaimMemory();
        return true;
    }

    private bool TryPrepareSearch(
        TemplateSpec spec,
        Rectangle methodArea,
        out Rectangle searchArea,
        out TemplateVariant[] variants
    )
    {
        if (string.IsNullOrWhiteSpace(spec.Key))
        {
            if (_warnedMissingTemplates.Add("<blank>"))
            {
                _logger?.Warn("Blank template key in VisionSpec; skipping");
            }
            searchArea = default;
            variants = [];
            return false;
        }

        searchArea = spec.Roi is { } specRoi
            ? Rectangle.Intersect(methodArea, specRoi)
            : methodArea;
        if (searchArea.Width <= 0 || searchArea.Height <= 0)
        {
            if (spec.Roi is { Width: > 0, Height: > 0 } originalRoi)
            {
                _logger?.Debug(
                    $"Skipping template='{spec.Key}': roi={originalRoi.X},{originalRoi.Y},{originalRoi.Width}x{originalRoi.Height} clipped outside searchArea={methodArea.X},{methodArea.Y},{methodArea.Width}x{methodArea.Height}"
                );
            }
            variants = [];
            return false;
        }

        variants = ResolveKey(spec.Key);
        if (variants.Length == 0 && _warnedMissingTemplates.Add(spec.Key))
        {
            _logger?.Warn($"No loaded template matches '{spec.Key}'; check Assets/Templates");
            _logger?.Debug($"loadedCount={_templatePaths.Count}");
        }
        return variants.Length > 0;
    }

    private static double? ParseTemplateMinScore(string name)
    {
        var lastSep = name.LastIndexOf('_');
        if (lastSep <= 0)
        {
            return null;
        }

        var last = name.AsSpan(lastSep + 1);
        if (
            last.Length == 2
            && int.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out var score)
        )
        {
            return Math.Min(0.90, score / 100.0 - 0.04);
        }

        return null;
    }

    private TemplateVariant? GetOrLoadVariant(string key)
    {
        if (_variantByKey.TryGetValue(key, out var cached))
        {
            return cached;
        }

        if (!_templatePaths.TryGetValue(key, out var entry))
        {
            return null;
        }

        var template = OpenCvSharp.Cv2.ImRead(entry.Path, OpenCvSharp.ImreadModes.Color);
        if (template.Empty())
        {
            template.Dispose();
            _variantByKey[entry.Key] = null;
            _logger?.Warn(
                $"Skipping unreadable or empty template '{Path.GetFileName(entry.Path)}'"
            );
            _logger?.Debug($"path='{entry.Path}'");
            return null;
        }

        var variant = new TemplateVariant(entry.Key, template, ParseTemplateMinScore(entry.Key));
        _variantByKey[entry.Key] = variant;
        return variant;
    }

    private TemplateVariant[] ResolveKey(string key)
    {
        EnsureTemplatesLoaded();

        if (_resolvedByKey.TryGetValue(key, out var cached))
        {
            return cached;
        }

        if (GetOrLoadVariant(key) is { } exact)
        {
            TemplateVariant[] exactResult = [exact];
            _resolvedByKey[key] = exactResult;
            return exactResult;
        }

        List<TemplateVariant> resolved = [];
        var suffixPrefix = key + "_";
        foreach (var templateKey in _templatePaths.Keys)
        {
            if (
                templateKey.StartsWith(suffixPrefix, StringComparison.OrdinalIgnoreCase)
                && IsNumericSuffix(templateKey.AsSpan(suffixPrefix.Length))
                && GetOrLoadVariant(templateKey) is { } variant
            )
            {
                resolved.Add(variant);
            }
        }

        resolved.Sort(
            (left, right) => string.Compare(left.Key, right.Key, StringComparison.OrdinalIgnoreCase)
        );
        var result = resolved.ToArray();
        _resolvedByKey[key] = result;
        return result;
    }

    private static bool IsNumericSuffix(ReadOnlySpan<char> suffix)
    {
        if (suffix.IsEmpty)
        {
            return false;
        }

        var segmentLength = 0;
        foreach (var c in suffix)
        {
            if (c == '_')
            {
                if (segmentLength == 0)
                {
                    return false;
                }
                segmentLength = 0;
            }
            else if (char.IsAsciiDigit(c))
            {
                segmentLength++;
            }
            else
            {
                return false;
            }
        }
        return segmentLength > 0;
    }

    private static MatchResult? Find(
        string key,
        OpenCvSharp.Mat template,
        OpenCvSharp.Mat color,
        OpenCvSharp.Mat result,
        Rectangle searchArea,
        double threshold
    )
    {
        OpenCvSharp.Cv2.MatchTemplate(
            color,
            template,
            result,
            OpenCvSharp.TemplateMatchModes.CCoeffNormed
        );
        OpenCvSharp.Cv2.MinMaxLoc(result, out _, out var maxValue, out _, out var location);

        if (maxValue < threshold)
        {
            return null;
        }

        return new MatchResult(
            key,
            new Rectangle(
                searchArea.X + location.X,
                searchArea.Y + location.Y,
                template.Width,
                template.Height
            ),
            maxValue
        );
    }

    private static void FindAll(
        OpenCvSharp.Mat template,
        OpenCvSharp.Mat color,
        OpenCvSharp.Mat result,
        Rectangle searchArea,
        double threshold,
        List<MatchResult> matches,
        string key,
        int startIndex,
        CancellationToken cancellationToken
    )
    {
        OpenCvSharp.Cv2.MatchTemplate(
            color,
            template,
            result,
            OpenCvSharp.TemplateMatchModes.CCoeffNormed
        );

        var maxIterations = result.Rows * result.Cols;
        for (var iteration = 0; iteration < maxIterations; iteration++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OpenCvSharp.Cv2.MinMaxLoc(result, out _, out var maxValue, out _, out var location);
            if (maxValue < threshold)
            {
                break;
            }

            var bounds = new Rectangle(
                searchArea.X + location.X,
                searchArea.Y + location.Y,
                template.Width,
                template.Height
            );

            var suppressed = false;
            for (var i = startIndex; i < matches.Count; i++)
            {
                if (OverlapRatio(matches[i].Bounds, bounds) > SuppressionOverlap)
                {
                    suppressed = true;
                    break;
                }
            }
            if (!suppressed)
            {
                matches.Add(new MatchResult(key, bounds, maxValue));
            }

            Suppress(result, location, template.Width, template.Height);
        }
    }

    private static OpenCvSharp.Mat CreateBgr(ImageFrame frame, Rectangle searchArea)
    {
        using var full = OpenCvSharp.Mat.WrapPixelData(
            frame.Height,
            frame.Width,
            OpenCvSharp.MatType.CV_8UC4,
            frame.Rgba,
            0
        );
        var bgr = new OpenCvSharp.Mat();
        try
        {
            if (
                searchArea.X == 0
                && searchArea.Y == 0
                && searchArea.Width == frame.Width
                && searchArea.Height == frame.Height
            )
            {
                OpenCvSharp.Cv2.CvtColor(full, bgr, OpenCvSharp.ColorConversionCodes.RGBA2BGR);
            }
            else
            {
                using var roi = full.SubMat(
                    new OpenCvSharp.Rect(
                        searchArea.X,
                        searchArea.Y,
                        searchArea.Width,
                        searchArea.Height
                    )
                );
                OpenCvSharp.Cv2.CvtColor(roi, bgr, OpenCvSharp.ColorConversionCodes.RGBA2BGR);
            }

            return bgr;
        }
        catch
        {
            bgr.Dispose();
            throw;
        }
    }

    private static double OverlapRatio(Rectangle first, Rectangle second)
    {
        var intersection = Rectangle.Intersect(first, second);
        var minArea = Math.Min(
            (double)first.Width * first.Height,
            (double)second.Width * second.Height
        );
        return minArea <= 0 ? 0 : (double)intersection.Width * intersection.Height / minArea;
    }

    private static void Suppress(
        OpenCvSharp.Mat result,
        OpenCvSharp.Point location,
        int templateWidth,
        int templateHeight
    )
    {
        var maxDx = (int)Math.Ceiling(templateWidth * (1.0 - SuppressionOverlap)) - 1;
        var maxDy = (int)Math.Ceiling(templateHeight * (1.0 - SuppressionOverlap)) - 1;

        var minX = Math.Max(0, location.X - maxDx);
        var maxX = Math.Min(result.Cols - 1, location.X + maxDx);
        var minY = Math.Max(0, location.Y - maxDy);
        var maxY = Math.Min(result.Rows - 1, location.Y + maxDy);

        using var region = result.SubMat(minY, maxY + 1, minX, maxX + 1);
        region.SetTo(OpenCvSharp.Scalar.All(-10.0));
    }

    public static bool MatchPixels(ImageFrame frame, VisionSpec spec)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.Pixels is not { Count: > 0 } patterns)
        {
            return false;
        }

        foreach (var pattern in patterns)
        {
            if (MatchPattern(frame, pattern))
            {
                return true;
            }
        }

        return false;
    }

    public static bool MatchPattern(ImageFrame frame, PixelSpec pattern)
    {
        foreach (var check in pattern.Target)
        {
            switch (check)
            {
                case PixelRectangle rectangle:
                    if (!RectangleHasEnoughPixels(frame, rectangle))
                    {
                        return false;
                    }
                    break;
                case PixelPoint point:
                    if (!MatchesPixel(frame, point.X, point.Y, point.Rgb, point.Tolerance))
                    {
                        return false;
                    }
                    break;
                default:
                    return false;
            }
        }
        return pattern.Target.Count > 0;
    }

    private static bool RectangleHasEnoughPixels(ImageFrame frame, PixelRectangle rectangle)
    {
        var left = Math.Max(rectangle.X, 0);
        var top = Math.Max(rectangle.Y, 0);
        var right = Math.Min(rectangle.X + rectangle.Width - 1, frame.Width - 1);
        var bottom = Math.Min(rectangle.Y + rectangle.Height - 1, frame.Height - 1);
        if (left > right || top > bottom)
        {
            return false;
        }

        var required = Math.Max(1, rectangle.MinPixels);
        var totalPixels = (long)(right - left + 1) * (bottom - top + 1);
        if (totalPixels < required)
        {
            return false;
        }

        var maxMisses = totalPixels - required;
        ReadOnlySpan<byte> rgba = frame.Rgba;
        var targetRed = (rectangle.Rgb >> 16) & 0xFF;
        var targetGreen = (rectangle.Rgb >> 8) & 0xFF;
        var targetBlue = rectangle.Rgb & 0xFF;
        var count = 0;
        var misses = 0L;
        for (var y = top; y <= bottom; y++)
        {
            var rowOffset = y * frame.Width * 4;
            for (var x = left; x <= right; x++)
            {
                var index = rowOffset + x * 4;
                if (
                    Math.Abs(rgba[index] - targetRed) <= rectangle.Tolerance
                    && Math.Abs(rgba[index + 1] - targetGreen) <= rectangle.Tolerance
                    && Math.Abs(rgba[index + 2] - targetBlue) <= rectangle.Tolerance
                )
                {
                    if (++count >= required)
                    {
                        return true;
                    }
                }
                else if (++misses > maxMisses)
                {
                    return false;
                }
            }
        }
        return false;
    }

    public static bool TryReadPixel(
        ImageFrame frame,
        int x,
        int y,
        out int red,
        out int green,
        out int blue
    )
    {
        red = 0;
        green = 0;
        blue = 0;
        if (x < 0 || y < 0 || x >= frame.Width || y >= frame.Height)
        {
            return false;
        }
        var index = (y * frame.Width + x) * 4;
        red = frame.Rgba[index];
        green = frame.Rgba[index + 1];
        blue = frame.Rgba[index + 2];
        return true;
    }

    public static bool ColorMatches(int red, int green, int blue, int rgb, int tolerance) =>
        Math.Abs(red - ((rgb >> 16) & 0xFF)) <= tolerance
        && Math.Abs(green - ((rgb >> 8) & 0xFF)) <= tolerance
        && Math.Abs(blue - (rgb & 0xFF)) <= tolerance;

    public static bool MatchesPixel(ImageFrame frame, int x, int y, int rgb, int tolerance) =>
        TryReadPixel(frame, x, y, out var red, out var green, out var blue)
        && ColorMatches(red, green, blue, rgb, tolerance);

    internal static string ResolveAssetFile(string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        if (AppConfig.RootOverride is { } root)
        {
            return Path.GetFullPath(Path.Combine(root, relativePath));
        }

        return FindAssetPath(relativePath, isDirectory: false) ?? Path.GetFullPath(relativePath);
    }

    private static string? FindAssetPath(
        string relativePath,
        bool isDirectory,
        List<string>? searched = null
    )
    {
        var starts = new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var start in starts)
        {
            for (
                var directory = new DirectoryInfo(start);
                directory is not null;
                directory = directory.Parent
            )
            {
                var candidate = Path.GetFullPath(Path.Combine(directory.FullName, relativePath));
                if (!seen.Add(candidate))
                {
                    continue;
                }

                searched?.Add(candidate);
                if (isDirectory ? Directory.Exists(candidate) : File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private void LoadTemplates(string? templatesDirectory)
    {
        var directory = templatesDirectory is not null
            ? Path.GetFullPath(templatesDirectory)
            : ResolveTemplatesDirectory();
        if (!Directory.Exists(directory))
        {
            throw new InvalidOperationException(
                $"Template directory '{directory}' does not exist."
            );
        }

        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            if (!IsTemplateExtension(Path.GetExtension(path.AsSpan())))
            {
                continue;
            }

            var key = Path.GetFileNameWithoutExtension(path);
            if (!_templatePaths.TryAdd(key, (key, path)))
            {
                throw new InvalidOperationException(
                    $"Duplicate template name '{key}' found at '{path}' under '{directory}'; template names must be unique."
                );
            }
        }

        _logger?.Debug($"Templates indexed count={_templatePaths.Count} dir='{directory}'");
    }

    private static bool IsTemplateExtension(ReadOnlySpan<char> extension) =>
        extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
        || extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase)
        || extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase);

    private static string ResolveTemplatesDirectory()
    {
        var relativePath = Path.Combine("Assets", "Templates");
        if (AppConfig.RootOverride is { } root)
        {
            return Path.GetFullPath(Path.Combine(root, relativePath));
        }

        List<string> searched = [];
        return FindAssetPath(relativePath, isDirectory: true, searched)
            ?? throw new InvalidOperationException(
                "No Assets/Templates directory found from the working directory or the executable "
                    + $"directory or their parents (searched: {string.Join(", ", searched)})."
            );
    }

    private TemplateSpec[] PrefixTemplates(string prefix)
    {
        EnsureTemplatesLoaded();

        if (!_templatesByPrefix.TryGetValue(prefix, out var entry))
        {
            var prefixWithSep = prefix + "_";
            entry = _templatePaths
                .Keys.Where(k => k.StartsWith(prefixWithSep, StringComparison.OrdinalIgnoreCase))
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                .Select(GetOrLoadVariant)
                .OfType<TemplateVariant>()
                .Select(variant => new TemplateSpec(variant.Key))
                .ToArray();
            _templatesByPrefix[prefix] = entry;
            if (entry.Length == 0 && _warnedMissingTemplates.Add($"prefix:{prefix}"))
            {
                _logger?.Warn($"No loaded templates match prefix '{prefix}_'");
                _logger?.Debug($"loadedCount={_templatePaths.Count}");
            }
        }
        return entry;
    }
}
