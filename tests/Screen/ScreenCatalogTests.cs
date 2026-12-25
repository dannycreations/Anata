using Anata.Catalog;
using Anata.Core;
using Xunit;

namespace Anata.Tests;

public sealed class ScreenCatalogTests
{
    private const int CenterX = 100;

    private static ImageFrame FrameWithPixel(int x, int y, byte red, byte green, byte blue)
    {
        const int width = 200;
        const int height = 720;
        var rgba = new byte[width * height * 4];
        var index = (y * width + x) * 4;
        rgba[index] = red;
        rgba[index + 1] = green;
        rgba[index + 2] = blue;
        rgba[index + 3] = 255;
        return new ImageFrame(rgba, width, height);
    }

    private static ImageFrame FrameWithPixels(params (int X, int Y, int Rgb)[] pixels)
    {
        const int width = 860;
        const int height = 720;
        var rgba = new byte[width * height * 4];
        foreach (var (x, y, rgb) in pixels)
        {
            var index = (y * width + x) * 4;
            rgba[index] = (byte)((rgb >> 16) & 0xFF);
            rgba[index + 1] = (byte)((rgb >> 8) & 0xFF);
            rgba[index + 2] = (byte)(rgb & 0xFF);
            rgba[index + 3] = 255;
        }
        return new ImageFrame(rgba, width, height);
    }

    private static readonly (int X, int Y, int Rgb)[] NextButtonPixels =
    [
        (700, 580, 0xF57626),
        (760, 580, 0xF57626),
        (820, 580, 0xF57626),
        (700, 595, 0xF57626),
        (720, 596, 0xF57626),
        (760, 600, 0xF57626),
        (820, 600, 0xF57626),
    ];

    private static readonly (int X, int Y, int Rgb)[] EndBattleButtonPixels =
    [
        (18, 582, 0xF80F17),
        (116, 581, 0xF80D18),
        (18, 609, 0xB20D0D),
        (119, 611, 0x650D0D),
    ];

    [Theory]
    [InlineData(false, new[] { "BBCaveS1", "BBForestS1" })]
    [InlineData(true, new[] { "BBCaveS2", "BBForestS2" })]
    public void BBScenerySpecsForStage_ReturnsOnlyMatchingStageSceneries(
        bool isSecondStage,
        string[] expectedKeys
    )
    {
        var specs = ScreenCatalog.BBScenerySpecsForStage(isSecondStage);

        Assert.Equal(expectedKeys, specs.Select(spec => spec.Key));
        Assert.All(specs, spec => Assert.Contains(spec, ScreenCatalog.BBScenerySpecs));
    }

    [Fact]
    public void IsNextButtonVisible_NextButtonWithoutEndBattle_ReturnsTrue()
    {
        var frame = FrameWithPixels(NextButtonPixels);

        Assert.True(Vision.MatchPixels(frame, ScreenCatalog.NextButton));
    }

    [Fact]
    public void IsNextButtonVisible_BlankOrPartialNextButton_ReturnsFalse()
    {
        Assert.False(Vision.MatchPixels(FrameWithPixels(), ScreenCatalog.NextButton));
        Assert.False(
            Vision.MatchPixels(FrameWithPixels(NextButtonPixels[..^1]), ScreenCatalog.NextButton)
        );
    }

    [Fact]
    public void IsNextButtonVisible_NextButtonWithEndBattle_ReturnsTrue()
    {
        var frame = FrameWithPixels(NextButtonPixels.Concat(EndBattleButtonPixels).ToArray());

        Assert.True(Vision.MatchPixels(frame, ScreenCatalog.NextButton));
    }

    private static readonly (int X, int Y, int Rgb)[] SearchingBannerPixels =
    [
        (280, 392, 0xFFF5AE),
        (520, 392, 0xFFF5AE),
    ];

    private static readonly (int X, int Y, int Rgb)[] UnableBannerPixels =
    [
        (239, 386, 0xFEC2C1),
        (248, 396, 0xBF9E9C),
        (607, 387, 0xE3B8B6),
        (615, 397, 0x383030),
        (618, 394, 0x3E3736),
        (620, 397, 0x6E5E5D),
    ];

    [Fact]
    public void IsSearchingForOpponentsVisible_YellowBannerInBothRegions_ReturnsTrue()
    {
        var frame = FrameWithPixels(SearchingBannerPixels);

        Assert.True(Vision.MatchPixels(frame, ScreenCatalog.SearchingForOpponents));
        Assert.False(Vision.MatchPixels(frame, ScreenCatalog.UnableToAttackVillage));
    }

    [Fact]
    public void IsUnableToAttackVillageVisible_AnchorPixels_ReturnsTrue()
    {
        var frame = FrameWithPixels(UnableBannerPixels);

        Assert.True(Vision.MatchPixels(frame, ScreenCatalog.UnableToAttackVillage));
        Assert.False(Vision.MatchPixels(frame, ScreenCatalog.SearchingForOpponents));
    }

    [Fact]
    public void SearchingAndUnableBanners_RequireBothRegions_AndRejectBlankFrames()
    {
        Assert.False(
            Vision.MatchPixels(
                FrameWithPixels(SearchingBannerPixels[..1]),
                ScreenCatalog.SearchingForOpponents
            )
        );
        Assert.False(
            Vision.MatchPixels(
                FrameWithPixels(UnableBannerPixels[..1]),
                ScreenCatalog.UnableToAttackVillage
            )
        );
        Assert.False(Vision.MatchPixels(FrameWithPixels(), ScreenCatalog.SearchingForOpponents));
        Assert.False(Vision.MatchPixels(FrameWithPixels(), ScreenCatalog.UnableToAttackVillage));
    }

    [Fact]
    public void NetworkConnection_MatchesOnlyWithEnoughPixels()
    {
        var spec = ScreenCatalog.NetworkConnection.Pixels![3];
        (int X, int Y, int Width, int Height, int MinPixels)[] arcs =
        [
            (408, 342, 40, 16, 12),
            (408, 374, 40, 18, 25),
            (398, 355, 16, 23, 25),
            (444, 355, 17, 23, 20),
        ];
        (int X, int Y, int Width, int Height)[] cores =
        [
            (408, 342, 40, 12),
            (408, 376, 40, 16),
            (398, 358, 16, 20),
            (444, 358, 17, 20),
        ];
        (int X, int Y, int Rgb)[] Stamp(int arc, int count) =>
            Enumerable
                .Range(cores[arc].Y, cores[arc].Height)
                .SelectMany(y =>
                    Enumerable.Range(cores[arc].X, cores[arc].Width).Select(x => (x, y))
                )
                .Take(count)
                .Select(point => (point.x, point.y, 0xFF7824))
                .ToArray();
        var allArcs = arcs.Select((_, arc) => Stamp(arc, arcs[arc].MinPixels))
            .SelectMany(stamp => stamp)
            .ToArray();

        Assert.True(Vision.MatchPattern(FrameWithPixels(allArcs), spec));
        var shortRightArc = arcs.Select(
                (_, arc) => Stamp(arc, arcs[arc].MinPixels - (arc == 3 ? 1 : 0))
            )
            .SelectMany(stamp => stamp)
            .ToArray();
        Assert.False(Vision.MatchPattern(FrameWithPixels(shortRightArc), spec));
        var missingTopArc = arcs.Skip(1)
            .Select((arc, index) => Stamp(index + 1, arc.MinPixels))
            .SelectMany(stamp => stamp)
            .ToArray();
        Assert.False(Vision.MatchPattern(FrameWithPixels(missingTopArc), spec));
        Assert.False(Vision.MatchPattern(FrameWithPixels(), spec));
    }

    [Fact]
    public void NetworkConnection_PointPatterns_RequireAllAnchors()
    {
        var pointSpecs = ScreenCatalog.NetworkConnection.Pixels!.Take(3).ToArray();

        for (var i = 0; i < pointSpecs.Length; i++)
        {
            var points = pointSpecs[i]
                .Target.OfType<PixelPoint>()
                .Select(point => (point.X, point.Y, point.Rgb))
                .ToArray();
            Assert.Equal(2, points.Length);

            Assert.True(Vision.MatchPattern(FrameWithPixels(points), pointSpecs[i]));
            Assert.False(Vision.MatchPattern(FrameWithPixels(points[..1]), pointSpecs[i]));
        }
    }

    [Fact]
    public void ErrorDialog_RequiresFilledGreyBandAndTealFooterText()
    {
        var spec = ScreenCatalog.ErrorDialog.Pixels![0];
        var band = Enumerable
            .Range(230, 391)
            .SelectMany(x => Enumerable.Range(292, 16).Select(y => (x, y, 0x424242)))
            .ToArray();
        var footer = Enumerable
            .Range(200, 80)
            .SelectMany(x => Enumerable.Range(412, 10).Select(y => (x, y, 0x80CBC4)))
            .ToArray();

        Assert.True(Vision.MatchPattern(FrameWithPixels(band.Concat(footer).ToArray()), spec));
        Assert.False(Vision.MatchPattern(FrameWithPixels(band), spec));
        Assert.False(
            Vision.MatchPattern(FrameWithPixels(band[..2813].Concat(footer).ToArray()), spec)
        );
        Assert.False(
            Vision.MatchPattern(FrameWithPixels(band.Concat(footer[..39]).ToArray()), spec)
        );
        Assert.False(Vision.MatchPattern(FrameWithPixels(footer), spec));
        Assert.False(Vision.MatchPattern(FrameWithPixels(), spec));
    }

    [Theory]
    [InlineData(0, 629, 10, 0xD5)]
    [InlineData(1, 629, 5, 0xD5)]
    [InlineData(2, 628, 8, 0xD5)]
    [InlineData(3, 627, 10, 0xD5)]
    [InlineData(4, 626, 2, 0xD5)]
    [InlineData(5, 627, 10, 0xFF)]
    public void HeroHealthIsGreen_ExactGreenAtHeroPixel_RedAndBlueIgnored(
        int heroIndex,
        int y,
        int offset,
        int green
    )
    {
        var frame = FrameWithPixel(CenterX - offset, y, 255, (byte)green, 255);

        Assert.True(ScreenCatalog.HeroHealthIsGreen(frame, heroIndex, CenterX));
    }

    [Theory]
    [InlineData(0, 629, 10, 0xD5 - 15, true)]
    [InlineData(0, 629, 10, 0xD5 - 16, false)]
    [InlineData(0, 629, 10, 0xD5 + 15, true)]
    [InlineData(0, 629, 10, 0xD5 + 16, false)]
    [InlineData(5, 627, 10, 0xFF - 15, true)]
    [InlineData(5, 627, 10, 0xFF - 16, false)]
    [InlineData(5, 627, 10, 0xD5, false)]
    public void HeroHealthIsGreen_ComparesGreenWithinTolerance(
        int heroIndex,
        int y,
        int offset,
        int pixelGreen,
        bool expected
    )
    {
        var frame = FrameWithPixel(CenterX - offset, y, 0, (byte)pixelGreen, 0);

        Assert.Equal(expected, ScreenCatalog.HeroHealthIsGreen(frame, heroIndex, CenterX));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(6)]
    public void HeroHealthIsGreen_UnknownHeroIndex_CountsAsHealthy(int heroIndex)
    {
        var frame = FrameWithPixel(CenterX - 10, 629, 0, 0, 0);

        Assert.True(ScreenCatalog.HeroHealthIsGreen(frame, heroIndex, CenterX));
    }

    [Fact]
    public void HeroHealthIsGreen_PixelOutsideFrame_CountsAsHealthy()
    {
        var frame = FrameWithPixel(90, 629, 0, 0, 0);

        Assert.True(ScreenCatalog.HeroHealthIsGreen(frame, 0, 5));
    }

    [Fact]
    public void SiegeIsDestroyed_ExactGreyAtSlotOffset_ReturnsTrue()
    {
        var frame = FrameWithPixel(105, 113, 0x47, 0x47, 0x47);

        Assert.True(ScreenCatalog.SiegeIsDestroyed(frame, new System.Drawing.Point(100, 100)));
    }

    [Theory]
    [InlineData(0x47 + 10, 0x47, 0x47, true)]
    [InlineData(0x47 + 11, 0x47, 0x47, false)]
    [InlineData(0x47, 0x47 - 10, 0x47, true)]
    [InlineData(0x47, 0x47, 0x47 - 11, false)]
    public void SiegeIsDestroyed_ComparesEachChannelWithinTolerance(
        int red,
        int green,
        int blue,
        bool expected
    )
    {
        var frame = FrameWithPixel(105, 113, (byte)red, (byte)green, (byte)blue);

        Assert.Equal(
            expected,
            ScreenCatalog.SiegeIsDestroyed(frame, new System.Drawing.Point(100, 100))
        );
    }

    [Fact]
    public void SiegeIsDestroyed_PixelOutsideFrame_ReturnsFalse()
    {
        var frame = FrameWithPixel(105, 113, 0x47, 0x47, 0x47);

        Assert.False(ScreenCatalog.SiegeIsDestroyed(frame, new System.Drawing.Point(199, 100)));
    }
}
