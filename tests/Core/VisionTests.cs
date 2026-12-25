using System.Drawing;
using Anata.Core;
using Xunit;

namespace Anata.Tests;

public sealed class VisionTests : IDisposable
{
    private readonly string _templatesDirectory = Path.Combine(
        Path.GetTempPath(),
        "anata-vision-test-" + Guid.NewGuid().ToString("N")
    );

    public VisionTests()
    {
        Directory.CreateDirectory(_templatesDirectory);
    }

    public void Dispose()
    {
        Directory.Delete(_templatesDirectory, recursive: true);
    }

    private static ImageFrame BlankFrame() => new(new byte[16 * 16 * 4], 16, 16);

    private static ImageFrame RedCornerFrame()
    {
        var rgba = new byte[16 * 16 * 4];
        rgba[0] = 0xFF;
        rgba[3] = 0xFF;
        return new ImageFrame(rgba, 16, 16);
    }

    private static VisionSpec RedPixelSpec(ClickSpec? click) =>
        new(Pixels: [new([new PixelPoint(0, 0, 0xFF0000)])], Click: click);

    private Vision CreateVision(
        Func<CancellationToken, Task<ImageFrame>> capture,
        List<(int X, int Y, int DelayMs)> taps
    ) =>
        new(
            device: null,
            captureOverride: capture,
            templatesDirectory: _templatesDirectory,
            tapOverride: (x, y, delayMs, _) =>
            {
                taps.Add((x, y, delayMs));
                return Task.CompletedTask;
            }
        );

    [Fact]
    public void MatchPixels_WithoutPixelSpecs_ReturnsFalse()
    {
        Assert.False(Vision.MatchPixels(RedCornerFrame(), new VisionSpec(Pixels: null)));
        Assert.False(Vision.MatchPixels(RedCornerFrame(), new VisionSpec(Pixels: [])));
    }

    [Fact]
    public void MatchPixels_MatchesWhenAnyPatternMatches_AndReturnsFalseOtherwise()
    {
        var spec = new VisionSpec(
            Pixels: [new([new PixelPoint(0, 0, 0x00FF00)]), new([new PixelPoint(0, 0, 0xFF0000)])]
        );

        Assert.True(Vision.MatchPixels(RedCornerFrame(), spec));
        Assert.False(Vision.MatchPixels(BlankFrame(), spec));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void DelayAsync_NonPositiveMilliseconds_ReturnsCompletedTask(int milliseconds)
    {
        var task = Vision.DelayAsync(milliseconds);

        Assert.Same(Task.CompletedTask, task);
    }

    [Fact]
    public void DelayAsync_CanceledToken_ReturnsCanceledTask()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var task = Vision.DelayAsync(1000, cts.Token);

        Assert.True(task.IsCanceled);
    }

    [Fact]
    public async Task TryClickAsync_WithoutTapHandler_ThrowsInvalidOperationException()
    {
        using var vision = new Vision(
            null,
            _ => Task.FromResult(BlankFrame()),
            _templatesDirectory
        );
        var spec = RedPixelSpec(new ClickSpec(new Point(1, 1)));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            vision.TryClickAsync(spec, RedCornerFrame())
        );
    }

    [Fact]
    public async Task TryClickAsync_WithoutMatchers_ThrowsInvalidOperationException()
    {
        List<(int X, int Y, int DelayMs)> taps = [];
        using var vision = CreateVision(_ => Task.FromResult(BlankFrame()), taps);
        var spec = new VisionSpec(Click: new ClickSpec(new Point(1, 1)));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            vision.TryClickAsync(spec, RedCornerFrame())
        );
        Assert.Empty(taps);
    }

    [Fact]
    public async Task TryClickAsync_WithoutClickTarget_ThrowsInvalidOperationException()
    {
        List<(int X, int Y, int DelayMs)> taps = [];
        using var vision = CreateVision(_ => Task.FromResult(BlankFrame()), taps);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            vision.TryClickAsync(RedPixelSpec(click: null), RedCornerFrame())
        );
        Assert.Empty(taps);
    }

    [Fact]
    public async Task TryClickAsync_WithNonPositiveClickRectangle_ThrowsInvalidOperationException()
    {
        List<(int X, int Y, int DelayMs)> taps = [];
        using var vision = CreateVision(_ => Task.FromResult(BlankFrame()), taps);
        var spec = RedPixelSpec(new ClickSpec(new Rectangle(0, 0, 0, 0)));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            vision.TryClickAsync(spec, RedCornerFrame())
        );
        Assert.Empty(taps);
    }

    [Fact]
    public async Task TryClickAsync_WhenScreenDoesNotMatch_ReturnsFalseWithoutTapping()
    {
        List<(int X, int Y, int DelayMs)> taps = [];
        using var vision = CreateVision(_ => Task.FromResult(BlankFrame()), taps);
        var spec = RedPixelSpec(new ClickSpec(new Point(1, 1)));

        Assert.False(await vision.TryClickAsync(spec, BlankFrame()));
        Assert.Empty(taps);
    }

    [Fact]
    public async Task TryClickAsync_WhenScreenMatchesPoint_ReturnsTrueAndTapsPointWithDelay()
    {
        List<(int X, int Y, int DelayMs)> taps = [];
        using var vision = CreateVision(_ => Task.FromResult(BlankFrame()), taps);
        var spec = RedPixelSpec(new ClickSpec(new Point(1, 2), delayMs: 120));

        Assert.True(await vision.TryClickAsync(spec, RedCornerFrame()));
        Assert.Equal([(1, 2, 120)], taps);
    }

    [Fact]
    public async Task TryClickAsync_WhenScreenMatchesRectangle_TapsInsideBoundsWithDelay()
    {
        List<(int X, int Y, int DelayMs)> taps = [];
        using var vision = CreateVision(_ => Task.FromResult(BlankFrame()), taps);
        var rect = new Rectangle(10, 20, 5, 6);
        var spec = RedPixelSpec(new ClickSpec(rect, delayMs: 75));

        Assert.True(await vision.TryClickAsync(spec, RedCornerFrame()));
        var tap = Assert.Single(taps);
        Assert.InRange(tap.X, rect.X, rect.Right - 1);
        Assert.InRange(tap.Y, rect.Y, rect.Bottom - 1);
        Assert.Equal(75, tap.DelayMs);
    }

    [Fact]
    public async Task TryClickAsync_WhenCanceled_ThrowsWithoutTapping()
    {
        List<(int X, int Y, int DelayMs)> taps = [];
        using var vision = CreateVision(_ => Task.FromResult(BlankFrame()), taps);
        var spec = RedPixelSpec(new ClickSpec(new Point(1, 2)));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            vision.TryClickAsync(spec, RedCornerFrame(), cts.Token)
        );
        Assert.Empty(taps);
    }

    [Fact]
    public async Task WaitAndClickAsync_WithoutMatchers_ThrowsBeforeCapturing()
    {
        var captures = 0;
        List<(int X, int Y, int DelayMs)> taps = [];
        using var vision = CreateVision(
            _ =>
            {
                captures++;
                return Task.FromResult(BlankFrame());
            },
            taps
        );
        var spec = new VisionSpec(Click: new ClickSpec(new Point(1, 1)));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            vision.WaitAndClickAsync(spec, timeoutMs: 0)
        );
        Assert.Equal(0, captures);
        Assert.Empty(taps);
    }

    [Fact]
    public async Task WaitAndClickAsync_WithNegativeTimeout_ThrowsArgumentOutOfRangeException()
    {
        List<(int X, int Y, int DelayMs)> taps = [];
        using var vision = CreateVision(_ => Task.FromResult(BlankFrame()), taps);
        var spec = RedPixelSpec(new ClickSpec(new Point(1, 1)));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            vision.WaitAndClickAsync(spec, timeoutMs: -1)
        );
        Assert.Empty(taps);
    }

    [Fact]
    public async Task WaitAndClickAsync_WhenScreenNeverMatches_ReturnsFalseWithoutTapping()
    {
        List<(int X, int Y, int DelayMs)> taps = [];
        using var vision = CreateVision(_ => Task.FromResult(BlankFrame()), taps);
        var spec = RedPixelSpec(new ClickSpec(new Point(1, 1)));

        Assert.False(await vision.WaitAndClickAsync(spec, timeoutMs: 0));
        Assert.Empty(taps);
    }

    [Fact]
    public async Task WaitAndClickAsync_PollsUntilMatchThenTapsOnce()
    {
        var captures = 0;
        List<(int X, int Y, int DelayMs)> taps = [];
        using var vision = CreateVision(
            _ =>
            {
                captures++;
                return Task.FromResult(captures == 1 ? BlankFrame() : RedCornerFrame());
            },
            taps
        );
        var spec = RedPixelSpec(new ClickSpec(new Point(3, 4), delayMs: 50));

        Assert.True(await vision.WaitAndClickAsync(spec, timeoutMs: 5000));
        Assert.Equal(2, captures);
        Assert.Equal([(3, 4, 50)], taps);
    }
}
