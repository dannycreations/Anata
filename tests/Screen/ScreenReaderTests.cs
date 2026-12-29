using System.Diagnostics;
using System.Drawing;
using Anata.Catalog;
using Anata.Core;
using Anata.Workflow;
using Xunit;

namespace Anata.Tests;

public sealed class ScreenReaderTests
{
    private const string BattleLootCategory = "BattleLoot";

    [Theory]
    [InlineData("1797180175005-damage", "54")]
    [InlineData("1796622641753-damage", "53")]
    [InlineData("1796582327833-damage", "0")]
    public void ReadDamage_ReadsValueWithoutPercentSign_FromRealBattle(
        string fixture,
        string expected
    )
    {
        var crop = ScreenFixtures.LoadPng(
            Path.Combine(
                AppContext.BaseDirectory,
                "Screen",
                "Fixtures",
                "BattleLoot",
                fixture + ".png"
            )
        );
        var frame = EmbedAt(crop, ScreenCatalog.BattlePercent);

        var text = Reader.ReadDamageText(frame);

        Assert.Equal(expected, text);
    }

    private static ImageFrame EmbedAt(ImageFrame crop, Rectangle region)
    {
        var width = region.X + crop.Width;
        var height = region.Y + crop.Height;
        var pixels = new byte[width * height * 4];
        EmbedRegion(pixels, width, crop, region);
        return new ImageFrame(pixels, width, height);
    }

    [Theory]
    [InlineData("1796582316676-x53", "42")]
    [InlineData("1796582316676-x135", "4")]
    [InlineData("1796582316676-x593", "11")]
    public void ReadQuantity_SkipsMarkerGlyph_FromRealBadge(string fixture, string expected)
    {
        var frame = ScreenFixtures.LoadPng(
            Path.Combine(
                AppContext.BaseDirectory,
                "Screen",
                "Fixtures",
                "Quantity",
                fixture + ".png"
            )
        );

        var text = Reader.ReadQuantity(frame, new Rectangle(0, 0, frame.Width, frame.Height));

        Assert.Equal(expected, text);
    }

    [Fact]
    public void ReadBuilders_ReadsFreeAndTotal_FromRealBadge()
    {
        var crop = ScreenFixtures.LoadPng(
            Path.Combine(
                AppContext.BaseDirectory,
                "Screen",
                "Fixtures",
                "Builders",
                "1797705955615.png"
            )
        );
        var frame = EmbedAt(crop, ScreenCatalog.VillageBuilder);

        var (free, total, valid) = Reader.ReadBuilders(frame);

        Assert.True(valid);
        Assert.Equal(0, free);
        Assert.Equal(2, total);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadVillageResources_HandlesDarkElixirPresenceAndSelectsGemsRegion(
        bool hasDarkElixir
    )
    {
        const int width = AppConstants.ScreenWidth;
        const int height = AppConstants.ScreenHeight;
        var pixels = new byte[width * height * 4];
        for (var offset = 3; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = 255;
        }

        var source = LoadBattleLoot("1795932037353", "gold");
        StampGlyph(
            pixels,
            width,
            source,
            ScreenCatalog.VillageGold.X + 3,
            ScreenCatalog.VillageGold.Y + 1,
            count: 1
        );
        StampGlyph(
            pixels,
            width,
            source,
            ScreenCatalog.VillageElixir.X + 3,
            ScreenCatalog.VillageElixir.Y + 1,
            count: 3
        );
        StampGlyph(
            pixels,
            width,
            source,
            ScreenCatalog.VillageGemsWithoutDarkElixir.X + 3,
            ScreenCatalog.VillageGemsWithoutDarkElixir.Y + 1,
            count: 2
        );
        StampGlyph(
            pixels,
            width,
            source,
            ScreenCatalog.VillageGemsWithDarkElixir.X + 3,
            ScreenCatalog.VillageGemsWithDarkElixir.Y + 1,
            count: 1
        );

        var buildersCrop = ScreenFixtures.LoadPng(
            Path.Combine(
                AppContext.BaseDirectory,
                "Screen",
                "Fixtures",
                "Builders",
                "1797705955615.png"
            )
        );
        EmbedRegion(pixels, width, buildersCrop, ScreenCatalog.VillageBuilder);

        if (hasDarkElixir)
        {
            var darkIconIndex = (96 * width + 828) * 4;
            pixels[darkIconIndex] = 0x4F;
            pixels[darkIconIndex + 1] = 0x3C;
            pixels[darkIconIndex + 2] = 0x57;
            pixels[darkIconIndex + 3] = 255;
        }

        var resources = VillageResources.Read(new ImageFrame(pixels, width, height));

        Assert.Equal(8L, resources.Gold);
        Assert.Equal(888L, resources.Elixir);
        Assert.Equal(hasDarkElixir, resources.HasDarkElixir);
        Assert.Equal(hasDarkElixir ? 88L : null, resources.DarkElixir);
        Assert.Equal(hasDarkElixir ? 8L : 88L, resources.Gems);
        Assert.Equal((0, 2), resources.Builders);
    }

    [Fact]
    public void FormatVillageResources_FormatsValuesAndMissingPlaceholders()
    {
        Assert.Equal("-", VillageResources.FormatAmount(null));
        Assert.Equal("1,234,567", VillageResources.FormatAmount(1_234_567));
        Assert.Equal("-", VillageResources.FormatBuilders(null));
        Assert.Equal("3/5", VillageResources.FormatBuilders((3, 5)));
    }

    [Theory]
    [InlineData("3/7", 3, 7, true)]
    [InlineData("9#6", 0, 0, false)]
    [InlineData("0#0", 0, 0, false)]
    [InlineData("3#7#9", 0, 0, false)]
    [InlineData("3/7/9", 0, 0, false)]
    [InlineData("abc", 0, 0, false)]
    [InlineData("", 0, 0, false)]
    public void ParseBuilders_ParsesFreeTotalCounts(string text, int free, int total, bool valid)
    {
        Assert.Equal((free, total, valid), Reader.ParseBuilders(text));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("+-.,", null)]
    [InlineData("0", 0)]
    [InlineData("42", 42)]
    [InlineData("1 872 318", 1872318)]
    [InlineData("+282000", 282000)]
    [InlineData("12x", null)]
    [InlineData("99999999999", null)]
    [InlineData("\u0661\u0662", null)]
    public void TryParseDigits_ParsesValidQuantitiesAndRejectsInvalidInput(
        string? text,
        int? expected
    )
    {
        Assert.Equal(expected, Reader.TryParseDigits(text));
    }

    [Theory]
    [InlineData("0%", 0)]
    [InlineData("53%", 53)]
    [InlineData("54%", 54)]
    [InlineData("100%", 100)]
    public void ParseDamage_ClampsAndStripsPercent(string text, int expected)
    {
        Assert.Equal(expected, Reader.ParseDamage(text));
    }

    [Theory]
    [MemberData(nameof(BattleLootCases))]
    public void ReadLoot_ReadsResourceFromRealCroppedBattleLootImage(
        string screenshot,
        string resource,
        long expected
    )
    {
        var frame = LoadBattleLoot(screenshot, resource);

        (var value, var valid) = Reader.ReadLoot(
            frame,
            new Rectangle(0, 0, frame.Width, frame.Height)
        );

        Assert.True(valid);
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("gold")]
    [InlineData("elixir")]
    [InlineData("dark")]
    public void CroppedFixtures_MatchScreenReaderResourceRegions(string resource)
    {
        var target = BattleLootTarget(resource);
        var frame = LoadBattleLoot("1795932037353", resource);

        Assert.Equal(target.Width, frame.Width);
        Assert.Equal(target.Height, frame.Height);
    }

    [Fact]
    public void ReadLoot_ReadsEightDigitValue_FromRealGlyph()
    {
        const int width = 100;
        const int height = 20;
        const int glyphX = 24;
        const int glyphWidth = 9;
        var source = LoadBattleLoot("1795932037353", "gold");
        var pixels = new byte[width * height * 4];
        for (var offset = 3; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = 255;
        }

        for (var digit = 0; digit < 8; digit++)
        {
            var targetX = 3 + digit * 11;
            for (var y = 2; y < 17; y++)
            {
                for (var x = 0; x < glyphWidth; x++)
                {
                    var sourceIndex = (y * source.Width + glyphX + x) * 4;
                    var targetIndex = (y * width + targetX + x) * 4;
                    pixels[targetIndex] = source.Rgba[sourceIndex];
                    pixels[targetIndex + 1] = source.Rgba[sourceIndex + 1];
                    pixels[targetIndex + 2] = source.Rgba[sourceIndex + 2];
                }
            }
        }

        (var value, var valid) = Reader.ReadLoot(
            new ImageFrame(pixels, width, height),
            new Rectangle(0, 0, width, height)
        );

        Assert.True(valid);
        Assert.Equal(88888888, value);
    }

    public static IEnumerable<object[]> EndBattleLootCases()
    {
        yield return ["1795932104067", "gold", 1331194L];
        yield return ["1795932104067", "elixir", 1700920L];
        yield return ["1795932104067", "dark", 12194L];
        yield return ["1795932104067", "bonus-gold", 282000L];
        yield return ["1795932104067", "bonus-elixir", 282000L];
        yield return ["1795932104067", "bonus-dark", 1927L];
        yield return ["1796047335421", "gold", 557268L];
        yield return ["1796047335421", "elixir", 556975L];
        yield return ["1796047335421", "dark", 2453L];
        yield return ["1796047335421", "bonus-gold", 300000L];
        yield return ["1796047335421", "bonus-elixir", 300000L];
        yield return ["1796047335421", "bonus-dark", 2050L];
    }

    public static IEnumerable<object[]> EndBattleBonusPercentCases()
    {
        yield return ["1795932104067", 94];
        yield return ["1796047335421", 100];
    }

    [Theory]
    [MemberData(nameof(EndBattleLootCases))]
    public void ReadEndBattleLoot_ReadsExpectedValue(string image, string field, long expected)
    {
        var crop = ScreenFixtures.Load("BattleLootEnd", image, field);
        var (value, valid) = Reader.ReadLoot(crop, new Rectangle(0, 0, crop.Width, crop.Height));

        Assert.True(valid);
        Assert.Equal(expected, value);
    }

    [Theory]
    [MemberData(nameof(EndBattleBonusPercentCases))]
    public void ReadEndBattleBonusPercent_ReadsExpectedValue(string image, int expected)
    {
        var crop = ScreenFixtures.Load("BattleLootEnd", image, "bonus-percent");

        Assert.Equal(
            expected,
            Reader.ReadBonusPercent(crop, new Rectangle(0, 0, crop.Width, crop.Height))
        );
    }

    [Fact]
    public void ReadEndBattleReport_ReadsLootAndBonusFromRealFixtures()
    {
        var frame = BuildEndBattleFrame();

        Assert.True(EndBattleReport.TryRead(frame, out var report));
        Assert.Equal(1, report.Stars);
        Assert.Equal(1331194, report.Gold);
        Assert.Equal(1700920, report.Elixir);
        Assert.Equal(94, report.BonusPercent);
        Assert.Equal(282000, report.BonusGold);
        Assert.Equal(282000, report.BonusElixir);
        Assert.Null(report.Damage);
    }

    [Fact]
    public void ReadEndBattleReport_SkipsBonusOnZeroStarReport()
    {
        var frame = BuildEndBattleFrame(withStar: false);

        Assert.True(EndBattleReport.TryRead(frame, out var report));
        Assert.Equal(0, report.Stars);
        Assert.Equal(0, report.BonusPercent);
        Assert.Null(report.BonusGold);
        Assert.Null(report.BonusElixir);
        Assert.Null(report.BonusDarkElixir);
    }

    [Fact]
    public async Task ReadEndBattleReport_WaitsForBonusBeforeReadingAmounts()
    {
        var firstFrame = BuildEndBattleFrame();
        ClearBonusAmounts(firstFrame);
        var secondFrame = BuildEndBattleFrame();
        var captures = 0;
        var settleDelay = TimeSpan.FromMilliseconds(100);
        var stopwatch = Stopwatch.StartNew();

        var report = await EndBattleReport.ReadAsync(
            _ =>
            {
                captures++;
                return Task.FromResult(secondFrame);
            },
            CancellationToken.None,
            initialFrame: firstFrame,
            bonusSettleDelay: settleDelay
        );

        Assert.NotNull(report);
        Assert.Equal(94, report.BonusPercent);
        Assert.Equal(282000, report.BonusGold);
        Assert.Equal(282000, report.BonusElixir);
        Assert.Equal(1, captures);
        Assert.True(stopwatch.Elapsed >= settleDelay);
    }

    [Fact]
    public async Task ReadEndBattleReport_DoesNotSettle_WhenBonusIsNotActive()
    {
        var frame = BuildEndBattleFrame(withStar: false);
        var captures = 0;
        var stopwatch = Stopwatch.StartNew();

        var report = await EndBattleReport.ReadAsync(
            _ =>
            {
                captures++;
                return Task.FromResult(frame);
            },
            CancellationToken.None,
            bonusSettleDelay: TimeSpan.FromSeconds(2)
        );

        Assert.NotNull(report);
        Assert.Equal(0, report.BonusPercent);
        Assert.Equal(1, captures);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1));
    }

    private static void ClearBonusAmounts(ImageFrame frame)
    {
        ClearRegion(frame, ScreenCatalog.EndBattleBonusGold);
        ClearRegion(frame, ScreenCatalog.EndBattleBonusElixir);
    }

    private static void ClearRegion(ImageFrame frame, Rectangle region)
    {
        for (var y = region.Y; y < region.Y + region.Height; y++)
        {
            for (var x = region.X; x < region.X + region.Width; x++)
            {
                var index = (y * frame.Width + x) * 4;
                frame.Rgba[index] = 0;
                frame.Rgba[index + 1] = 0;
                frame.Rgba[index + 2] = 0;
                frame.Rgba[index + 3] = 0;
            }
        }
    }

    private static ImageFrame BuildEndBattleFrame(bool withStar = true)
    {
        const int width = 860;
        const int height = 720;
        var pixels = new byte[width * height * 4];
        void Embed(Rectangle region, string field) =>
            EmbedRegion(
                pixels,
                width,
                ScreenFixtures.Load("BattleLootEnd", "1795932104067", field),
                region
            );

        Embed(ScreenCatalog.EndBattleGold, "gold");
        Embed(ScreenCatalog.EndBattleElixir, "elixir");
        Embed(ScreenCatalog.EndBattleBonusPercent, "bonus-percent");
        Embed(ScreenCatalog.EndBattleBonusGold, "bonus-gold");
        Embed(ScreenCatalog.EndBattleBonusElixir, "bonus-elixir");
        if (withStar)
        {
            EmbedStar(pixels, width, 1);
        }

        return new ImageFrame(pixels, width, height);
    }

    private static void EmbedStar(byte[] pixels, int width, int star)
    {
        var (x, y, rgb) = star switch
        {
            1 => (325, 180, 0xD9E0EA),
            2 => (398, 180, 0xD3DCE9),
            _ => (534, 180, 0xD9E0EA),
        };
        var offset = ((y * width) + x) * 4;
        pixels[offset] = (byte)((rgb >> 16) & 0xFF);
        pixels[offset + 1] = (byte)((rgb >> 8) & 0xFF);
        pixels[offset + 2] = (byte)(rgb & 0xFF);
        pixels[offset + 3] = 255;
    }

    private static void StampGlyph(
        byte[] pixels,
        int frameWidth,
        ImageFrame source,
        int targetX,
        int targetY,
        int count
    )
    {
        const int glyphX = 24;
        const int glyphWidth = 9;
        for (var digit = 0; digit < count; digit++)
        {
            var xOffset = targetX + digit * 11;
            for (var y = 2; y < 17; y++)
            {
                for (var x = 0; x < glyphWidth; x++)
                {
                    var sourceIndex = (y * source.Width + glyphX + x) * 4;
                    var targetIndex = ((targetY + y - 2) * frameWidth + xOffset + x) * 4;
                    pixels[targetIndex] = source.Rgba[sourceIndex];
                    pixels[targetIndex + 1] = source.Rgba[sourceIndex + 1];
                    pixels[targetIndex + 2] = source.Rgba[sourceIndex + 2];
                }
            }
        }
    }

    private static void EmbedRegion(
        byte[] pixels,
        int frameWidth,
        ImageFrame crop,
        Rectangle region
    )
    {
        for (var row = 0; row < crop.Height; row++)
        {
            Array.Copy(
                crop.Rgba,
                row * crop.Width * 4,
                pixels,
                ((region.Y + row) * frameWidth + region.X) * 4,
                crop.Width * 4
            );
        }
    }

    public static IEnumerable<object[]> BattleLootCases()
    {
        foreach (var entry in ScreenFixtures.ValuedEntries(BattleLootCategory))
        {
            yield return
            [
                entry.GetProperty("Image").GetString()!,
                entry.GetProperty("Field").GetString()!,
                entry.GetProperty("Value").GetInt64(),
            ];
        }
    }

    private static Rectangle BattleLootTarget(string field) =>
        field switch
        {
            "gold" => ScreenCatalog.BattleGold,
            "elixir" => ScreenCatalog.BattleElixir,
            _ => ScreenCatalog.BattleDarkElixir,
        };

    private static ImageFrame LoadBattleLoot(string image, string field) =>
        ScreenFixtures.Load(BattleLootCategory, image, field);
}
