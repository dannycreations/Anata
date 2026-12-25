using System.Drawing;
using Anata.Android;
using Anata.Config;
using Anata.Core;
using Anata.Workflow;
using Xunit;

namespace Anata.Tests;

internal sealed class WorkflowTestHarness : IDisposable
{
    private readonly string _templatesDirectory = Path.Combine(
        Path.GetTempPath(),
        "anata-workflow-test-" + Guid.NewGuid().ToString("N")
    );

    public WorkflowEngine Engine { get; } = new();
    public AppConfig Config { get; }
    public AppState State { get; } = new() { RunState = true };
    public Logger Logger { get; }
    public AdbDevice Device { get; }
    public Vision Vision { get; }
    public WorkflowContext Context { get; }
    public List<string> Logs { get; } = [];
    public List<(int X, int Y, int DelayMs)> Taps { get; } = [];
    public int CaptureCount { get; private set; }
    public ImageFrame NextFrame { get; set; }

    public WorkflowTestHarness(
        bool builderBase = false,
        bool runOnce = false,
        AppConfig? config = null,
        Action? onCycleReturnedHome = null
    )
    {
        Directory.CreateDirectory(_templatesDirectory);
        Config = config ?? new AppConfig();
        Logger = new Logger(lineSink: Logs.Add);
        Device = new AdbDevice("adb.exe", "127.0.0.1:5555", Logger);
        NextFrame = BlankFrame();
        Vision = new Vision(
            device: null,
            captureOverride: _ =>
            {
                CaptureCount++;
                return Task.FromResult(NextFrame);
            },
            templatesDirectory: _templatesDirectory,
            tapOverride: (x, y, delayMs, _) =>
            {
                Taps.Add((x, y, delayMs));
                return Task.CompletedTask;
            },
            logger: Logger
        );
        Context = new WorkflowContext(
            Logger,
            Config,
            State,
            Device,
            Vision,
            builderBase,
            runOnce,
            onCycleReturnedHome
        );
    }

    public static ImageFrame BlankFrame() =>
        new(
            new byte[AndroidConstants.ScreenWidth * AndroidConstants.ScreenHeight * 4],
            AndroidConstants.ScreenWidth,
            AndroidConstants.ScreenHeight
        );

    public static ImageFrame FrameWithSpecs(params VisionSpec[] specs)
    {
        var rgba = new byte[AndroidConstants.ScreenWidth * AndroidConstants.ScreenHeight * 4];
        foreach (var spec in specs)
        {
            StampSpec(rgba, AndroidConstants.ScreenWidth, AndroidConstants.ScreenHeight, spec);
        }

        return new ImageFrame(rgba, AndroidConstants.ScreenWidth, AndroidConstants.ScreenHeight);
    }

    public static ImageFrame FrameWithPixels(params (int X, int Y, int Rgb)[] pixels)
    {
        var rgba = new byte[AndroidConstants.ScreenWidth * AndroidConstants.ScreenHeight * 4];
        foreach (var (x, y, rgb) in pixels)
        {
            SetPixel(rgba, AndroidConstants.ScreenWidth, x, y, rgb);
        }

        return new ImageFrame(rgba, AndroidConstants.ScreenWidth, AndroidConstants.ScreenHeight);
    }

    public ScreenRule? Match(params VisionSpec[] specs)
    {
        Context.Frame = FrameWithSpecs(specs);
        return Engine.MatchRule(Context);
    }

    public async Task<(ScreenRule? Matched, int DelayMs)> StepAsync(params VisionSpec[] specs)
    {
        NextFrame = FrameWithSpecs(specs);
        return await Engine.StepAsync(Context, CancellationToken.None);
    }

    public static void AssertTappedClickTarget(ClickSpec click, (int X, int Y, int DelayMs) tap)
    {
        if (click.Rectangle is { } rect)
        {
            Assert.InRange(tap.X, rect.X, rect.Right - 1);
            Assert.InRange(tap.Y, rect.Y, rect.Bottom - 1);
        }
        else if (click.Point is { } point)
        {
            Assert.Equal(point.X, tap.X);
            Assert.Equal(point.Y, tap.Y);
        }
        else
        {
            Assert.Fail("ClickSpec had neither a Point nor a Rectangle.");
        }
    }

    public void Dispose()
    {
        Vision.Dispose();
        Device.Dispose();
        Logger.Dispose();
        if (Directory.Exists(_templatesDirectory))
        {
            Directory.Delete(_templatesDirectory, recursive: true);
        }
    }

    private static void StampSpec(byte[] rgba, int width, int height, VisionSpec spec)
    {
        if (spec.Pixels is not [{ Target: var targets }, ..])
        {
            throw new InvalidOperationException("VisionSpec does not define a pixel pattern.");
        }

        foreach (var target in targets)
        {
            switch (target)
            {
                case PixelPoint point:
                    SetPixel(rgba, width, point.X, point.Y, point.Rgb);
                    break;
                case PixelRectangle rect:
                    var maxX = Math.Min(width, rect.X + rect.Width);
                    var maxY = Math.Min(height, rect.Y + rect.Height);
                    for (var y = Math.Max(0, rect.Y); y < maxY; y++)
                    {
                        for (var x = Math.Max(0, rect.X); x < maxX; x++)
                        {
                            SetPixel(rgba, width, x, y, rect.Rgb);
                        }
                    }
                    break;
            }
        }
    }

    private static void SetPixel(byte[] rgba, int width, int x, int y, int rgb)
    {
        var index = (y * width + x) * 4;
        rgba[index] = (byte)((rgb >> 16) & 0xFF);
        rgba[index + 1] = (byte)((rgb >> 8) & 0xFF);
        rgba[index + 2] = (byte)(rgb & 0xFF);
        rgba[index + 3] = 255;
    }
}
