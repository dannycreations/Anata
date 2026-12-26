using System.Drawing;
using Anata.Catalog;
using Anata.Core;
using Anata.Workflow;
using Xunit;

namespace Anata.Tests;

public sealed class ScreenReaderTests
{
    private const string BattleLootCategory = "BattleLoot";

    [Fact]
    public void Tables_LoadsOnlyUsedTables()
    {
        Assert.Equal(17, Reader.Tables.Count);
        Assert.Contains("coc-build", Reader.Tables.Keys);
        Assert.Contains("coc-Builders", Reader.Tables.Keys);
        Assert.Contains("coc-tbb", Reader.Tables.Keys);
        Assert.Contains("coc-overalldamage", Reader.Tables.Keys);
        Assert.Contains(((byte)255, (byte)255, (byte)255), Reader.Tables["coc-t-s"].Prototypes);
    }

    [Fact]
    public void ReadRegion_RendersDamageGlyphs()
    {
        var frame = RenderGlyphs(
            "coc-overalldamage",
            "85",
            glyphWidth: 24,
            glyphHeight: 32,
            padding: 4,
            gap: 3
        );

        var text = Reader.ReadRegion(
            frame,
            new Rectangle(0, 0, frame.Width, frame.Height),
            "coc-overalldamage"
        );

        Assert.Equal("85", text);
    }

    [Theory]
    [InlineData("1797180175005-damage", "54")]
    [InlineData("1796622641753-damage", "53")]
    [InlineData("1796582327833-damage", "0")]
    public void ReadRegion_Damage_ExcludesPercentSign_FromRealBattle(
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
        var frame = EmbedAt(crop, ScreenCatalog.BattleDamage);
        var text = Reader.ReadRegion(frame, ScreenCatalog.BattleDamage, "coc-overalldamage");

        Assert.Equal(expected, text);
    }

    private static ImageFrame EmbedAt(ImageFrame crop, Rectangle region)
    {
        var width = region.X + crop.Width;
        var height = region.Y + crop.Height;
        var pixels = new byte[width * height * 4];
        for (var row = 0; row < crop.Height; row++)
        {
            Array.Copy(
                crop.Rgba,
                row * crop.Width * 4,
                pixels,
                ((region.Y + row) * width + region.X) * 4,
                crop.Width * 4
            );
        }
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

        var text = Reader.ReadRegion(
            frame,
            new Rectangle(0, 0, frame.Width, frame.Height),
            "coc-t-s",
            skipCenterX: 15
        );

        Assert.Equal(expected, text);
    }

    [Fact]
    public void ReadRegion_RendersBuildLetterGlyph()
    {
        var frame = RenderGlyphs("coc-build", "A");

        var text = Reader.ReadRegion(
            frame,
            new Rectangle(0, 0, frame.Width, frame.Height),
            "coc-build"
        );

        Assert.Equal("A", text);
    }

    [Theory]
    [InlineData("3#7", 3, 7, true)]
    [InlineData("0#6", 0, 6, true)]
    [InlineData("7#7", 7, 7, true)]
    [InlineData("9#6", 0, 0, false)]
    [InlineData("0#0", 0, 0, false)]
    [InlineData("3/7", 0, 0, false)]
    [InlineData("3#7#9", 0, 0, false)]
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
    [InlineData(" 1,234 ", 1234)]
    [InlineData("12x", null)]
    [InlineData("99999999999", null)]
    [InlineData("\u0661\u0662", null)]
    public void TryParseDigits_ParsesValidQuantitiesAndRejectsInvalidInput(
        string? text,
        int? expected
    )
    {
        Assert.Equal(expected, OcrNumericText.TryParseDigits(text));
    }

    [Fact]
    public void ReadBuilders_RendersBuildersGlyphs()
    {
        var rendered = RenderGlyphs(Reader.BuildersTable, "2#5");
        var frame = EmbedAt(rendered, ScreenCatalog.VillageBuilder);

        var (free, total, valid) = Reader.ReadBuilders(frame);

        Assert.True(valid);
        Assert.Equal(2, free);
        Assert.Equal(5, total);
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
        Assert.Equal(1331194, report.Gold);
        Assert.Equal(1700920, report.Elixir);
        Assert.Equal(94, report.BonusPercent);
        Assert.Equal(282000, report.BonusGold);
        Assert.Equal(282000, report.BonusElixir);
    }

    private static ImageFrame BuildEndBattleFrame()
    {
        const int width = 860;
        const int height = 720;
        var pixels = new byte[width * height * 4];
        EmbedRegion(pixels, width, ScreenCatalog.EndBattleGold, "1795932104067", "gold");
        EmbedRegion(pixels, width, ScreenCatalog.EndBattleElixir, "1795932104067", "elixir");
        EmbedRegion(
            pixels,
            width,
            ScreenCatalog.EndBattleBonusPercent,
            "1795932104067",
            "bonus-percent"
        );
        EmbedRegion(pixels, width, ScreenCatalog.EndBattleBonusGold, "1795932104067", "bonus-gold");
        EmbedRegion(
            pixels,
            width,
            ScreenCatalog.EndBattleBonusElixir,
            "1795932104067",
            "bonus-elixir"
        );

        return new ImageFrame(pixels, width, height);
    }

    private static void EmbedRegion(
        byte[] pixels,
        int width,
        Rectangle region,
        string image,
        string field
    )
    {
        var crop = ScreenFixtures.Load("BattleLootEnd", image, field);
        for (var y = 0; y < crop.Height; y++)
        {
            for (var x = 0; x < crop.Width; x++)
            {
                var sourceIndex = (y * crop.Width + x) * 4;
                var targetIndex = ((region.Y + y) * width + region.X + x) * 4;
                pixels[targetIndex] = crop.Rgba[sourceIndex];
                pixels[targetIndex + 1] = crop.Rgba[sourceIndex + 1];
                pixels[targetIndex + 2] = crop.Rgba[sourceIndex + 2];
                pixels[targetIndex + 3] = crop.Rgba[sourceIndex + 3];
            }
        }
    }

    internal static ImageFrame RenderGlyphs(
        string tableName,
        string text,
        int glyphWidth = 11,
        int glyphHeight = 16,
        int padding = 1,
        int gap = 1
    )
    {
        var glyphs = text.Select(name =>
                Reader.Tables[tableName].Glyphs.First(glyph => glyph.Name == name.ToString())
            )
            .ToArray();
        const int boxWidth = 24;
        const int boxHeight = 32;
        var width = glyphs.Length * glyphWidth + gap * (glyphs.Length - 1) + padding * 2;
        var height = glyphHeight + padding * 2;
        var pixels = new byte[width * height * 4];
        for (var offset = 3; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = 255;
        }

        var x = padding;
        foreach (var glyph in glyphs)
        {
            for (var gy = 0; gy < glyphHeight; gy++)
            {
                for (var gx = 0; gx < glyphWidth; gx++)
                {
                    var srcY0 = gy * boxHeight / glyphHeight;
                    var srcY1 = Math.Max(srcY0 + 1, (gy + 1) * boxHeight / glyphHeight);
                    var srcX0 = gx * boxWidth / glyphWidth;
                    var srcX1 = Math.Max(srcX0 + 1, (gx + 1) * boxWidth / glyphWidth);
                    var on = false;
                    for (var sy = srcY0; sy < srcY1 && !on; sy++)
                    {
                        for (var sx = srcX0; sx < srcX1; sx++)
                        {
                            var cell = sy * boxWidth + sx;
                            if ((glyph.Fitted[cell >> 6] >> (cell & 63) & 1) != 0)
                            {
                                on = true;
                                break;
                            }
                        }
                    }
                    if (!on)
                    {
                        continue;
                    }
                    var index = ((padding + gy) * width + x + gx) * 4;
                    pixels[index] = 255;
                    pixels[index + 1] = 255;
                    pixels[index + 2] = 255;
                    pixels[index + 3] = 255;
                }
            }
            x += glyphWidth + gap;
        }
        return new ImageFrame(pixels, width, height);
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
            "gold" => ScreenCatalog.VillageGold,
            "elixir" => ScreenCatalog.VillageElixir,
            _ => ScreenCatalog.VillageDarkElixir,
        };

    private static ImageFrame LoadBattleLoot(string image, string field) =>
        ScreenFixtures.Load(BattleLootCategory, image, field);
}
