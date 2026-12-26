using System.Drawing;
using System.Globalization;
using System.Numerics;
using System.Text;
using Anata.Catalog;

namespace Anata.Core;

internal sealed record SymbolGlyph(string Name, ulong[] Fitted, ulong[] Dilated);

internal sealed record SymbolTable(
    (byte Red, byte Green, byte Blue)[] Prototypes,
    SymbolGlyph[] Glyphs,
    int MaxGlyphWidth
);

internal static class Reader
{
    private const string ResourceName = "Anata.Ocr.listSymbols.bin";
    private const int BoxWidth = 24;
    private const int BoxHeight = 32;
    private const int BoxCells = BoxWidth * BoxHeight;

    private const int BoxWords = BoxCells / 64;
    private const uint RowMask = (1u << BoxWidth) - 1;
    private const int StackMaskLimit = 2048;
    private const int StackColumnLimit = 512;
    private const double AcceptScore = 0.42;
    private const int MaxAcceptDistance = (int)(AcceptScore * 2 * BoxCells);
    private const int PrototypeToleranceSquared = 40 * 40;
    private const int SpaceGap = 8;

    private const string BuildTable = "coc-build";

    public const string BuildersTable = "coc-Builders";

    private const string DamageTable = "coc-overalldamage";

    public const string QuantitySmallTable = "coc-t-s";

    public const string QuantityBigTable = "coc-t-b";

    public const string BbQuantityTable = "coc-tbb";

    private static readonly string[] LootTables =
    [
        "coc-purenumber",
        "coc-loot",
        "coc-report-loot",
        "coc-ms",
        "coc-v-g",
        "coc-v-e",
        "coc-v-de",
        QuantitySmallTable,
        QuantityBigTable,
        "coc-bonus",
        "coc-donate",
        "coc-forge",
        "coc-ccgold",
    ];

    private static readonly HashSet<string> NeededTables = new(
        LootTables.Concat([BuildTable, DamageTable, BuildersTable, BbQuantityTable]),
        StringComparer.OrdinalIgnoreCase
    );

    private sealed record OcrData(
        IReadOnlyDictionary<string, SymbolTable> Tables,
        SymbolGlyph[] LootGlyphs
    );

    private static readonly Lazy<OcrData> SharedData = new(LoadData);

    internal static IReadOnlyDictionary<string, SymbolTable> Tables => SharedData.Value.Tables;

    public static string ReadRegion(
        ImageFrame frame,
        Rectangle region,
        string tableName,
        int? skipCenterX = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        cancellationToken.ThrowIfCancellationRequested();

        var trimTrailingPercent = string.Equals(
            tableName,
            DamageTable,
            StringComparison.OrdinalIgnoreCase
        );
        return ReadText(
            frame,
            region,
            tableName,
            trimTrailingPercent ? null : skipCenterX,
            trimTrailingPercent
        );
    }

    public static (long Value, bool Valid) ReadLoot(
        ImageFrame frame,
        Rectangle region,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(frame);
        cancellationToken.ThrowIfCancellationRequested();
        var direct = ReadLootDigits(frame, region);
        if (direct.Valid)
        {
            return direct;
        }

        return ReadFormattedLoot(frame, region);
    }

    public static int ReadBonusPercent(
        ImageFrame frame,
        Rectangle region,
        CancellationToken cancellationToken = default
    )
    {
        var text = ReadRegion(
            frame,
            region,
            "coc-purenumber",
            cancellationToken: cancellationToken
        );
        return OcrNumericText.TryParseDigits(text) ?? 0;
    }

    public static (int Free, int Total, bool Valid) ReadBuilders(
        ImageFrame frame,
        CancellationToken cancellationToken = default
    )
    {
        var text = ReadRegion(
            frame,
            ScreenCatalog.VillageBuilder,
            BuildersTable,
            cancellationToken: cancellationToken
        );
        return ParseBuilders(text);
    }

    public static string ReadDamageText(
        ImageFrame frame,
        CancellationToken cancellationToken = default
    ) =>
        ReadRegion(
                frame,
                ScreenCatalog.BattleDamage,
                DamageTable,
                cancellationToken: cancellationToken
            )
            .Trim();

    internal static (int Free, int Total, bool Valid) ParseBuilders(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return (0, 0, false);
        }

        var parts = text.Split('#');
        if (
            parts.Length != 2
            || !int.TryParse(
                parts[0].Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var free
            )
            || !int.TryParse(
                parts[1].Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var total
            )
        )
        {
            return (0, 0, false);
        }

        var valid = total >= 1 && free >= 0 && free <= total;
        return valid ? (free, total, true) : (0, 0, false);
    }

    private static string ReadText(
        ImageFrame frame,
        Rectangle region,
        string tableName,
        int? skipCenterX,
        bool trimTrailingPercent
    )
    {
        if (!Tables.TryGetValue(tableName, out var table) || table.Prototypes.Length == 0)
        {
            return string.Empty;
        }

        var clipped = Clip(frame, region);
        if (clipped.IsEmpty)
        {
            return string.Empty;
        }

        var width = clipped.Width;
        var height = clipped.Height;
        var cellCount = width * height;
        var mask = cellCount <= StackMaskLimit ? stackalloc bool[cellCount] : new bool[cellCount];
        var columns = width <= StackColumnLimit ? stackalloc int[width] : new int[width];
        BuildMaskAndColumns(frame, clipped, table.Prototypes, mask, columns, topRow: 0, height);

        // The damage display is "<number>%" with the percent sign as the
        // trailing run. The percent run is wider than any single digit glyph
        // (MaxGlyphWidth), so it can be identified and trimmed (along with
        // the gap before it) without affecting legitimate digit runs. This
        // keeps OCR returning only the numeric portion regardless of
        // horizontal alignment.
        var readWidth = trimTrailingPercent
            ? TrimTrailingPercentWidth(columns, width, table.MaxGlyphWidth)
            : width;

        List<(int Left, int Right)>? runs = null;
        var limit = Math.Max(24, (int)(table.MaxGlyphWidth * 1.6));
        for (var x = 0; TryNextRun(columns, readWidth, ref x, out var left, out var right); )
        {
            runs ??= [];
            SplitRun(columns, left, right, limit, runs);
        }

        if (runs is null)
        {
            return string.Empty;
        }

        var glyphs = table.Glyphs;
        var text = new StringBuilder(runs.Count);
        var previousRight = -1;
        Span<uint> fittedRows = stackalloc uint[BoxHeight];
        Span<uint> dilatedRows = stackalloc uint[BoxHeight];
        Span<ulong> packedFitted = stackalloc ulong[BoxWords];
        Span<ulong> packedDilated = stackalloc ulong[BoxWords];

        foreach ((var left, var right) in runs)
        {
            if (
                !FitSegment(
                    mask,
                    width,
                    left,
                    right,
                    fittedRows,
                    out var segmentHeight,
                    rowTop: 0,
                    height
                )
                || segmentHeight < 2
            )
            {
                continue;
            }
            if (
                skipCenterX is { } center
                && left <= center
                && center <= right
                && right - left + 1 <= 14
            )
            {
                skipCenterX = null;
                continue;
            }
            var name = Classify(fittedRows, dilatedRows, packedFitted, packedDilated, glyphs);
            if (name is null)
            {
                continue;
            }
            if (text.Length > 0 && previousRight >= 0 && left - previousRight >= SpaceGap)
            {
                text.Append(' ');
            }
            text.Append(name);
            previousRight = right;
        }
        return text.ToString();
    }

    private static int TrimTrailingPercentWidth(
        ReadOnlySpan<int> columns,
        int width,
        int maxGlyphWidth
    )
    {
        var lastRight = width - 1;
        while (lastRight >= 0 && columns[lastRight] == 0)
        {
            lastRight--;
        }
        if (lastRight < 0)
        {
            return width;
        }

        var lastLeft = lastRight;
        while (lastLeft > 0 && columns[lastLeft - 1] > 0)
        {
            lastLeft--;
        }

        var percentRunWidth = lastRight - lastLeft + 1;
        if (percentRunWidth <= maxGlyphWidth || percentRunWidth > maxGlyphWidth + 6)
        {
            return width;
        }

        for (var x = lastLeft - 1; x >= 0; x--)
        {
            if (columns[x] > 0)
            {
                return lastLeft;
            }
        }

        return width;
    }

    private static (long Value, bool Valid) ReadFormattedLoot(ImageFrame frame, Rectangle region)
    {
        // Large loot values render thousands separators as spaces or 'b' glyphs.
        var text = ReadRegion(frame, region, "coc-loot");
        if (text.IndexOf(' ') < 0 && text.IndexOf('b') < 0)
        {
            return (0L, false);
        }

        Span<char> digits = stackalloc char[text.Length];
        var digitCount = 0;
        foreach (var character in text)
        {
            if (character is >= '0' and <= '9')
            {
                digits[digitCount++] = character;
            }
        }

        if (digitCount == 0)
        {
            return (0L, false);
        }

        if (
            !long.TryParse(
                digits[..digitCount],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var value
            )
        )
        {
            return (0L, false);
        }

        return (value, true);
    }

    private static (long Value, bool Valid) ReadLootDigits(ImageFrame frame, Rectangle region)
    {
        var clipped = Clip(frame, region);
        if (clipped.IsEmpty || clipped.Width < 20 || clipped.Height < 12)
        {
            return (0L, false);
        }

        var width = clipped.Width;
        var height = clipped.Height;
        var top = height / 10;
        var bottom = height * 17 / 20;
        var cellCount = width * height;
        Span<bool> mask =
            cellCount <= StackMaskLimit ? stackalloc bool[cellCount] : new bool[cellCount];
        Span<int> columns = width <= StackColumnLimit ? stackalloc int[width] : new int[width];
        BuildMaskAndColumns(frame, clipped, prototypes: null, mask, columns, top, bottom);

        var lootGlyphs = SharedData.Value.LootGlyphs;
        var value = 0L;
        var any = false;
        var rejectedAfterDigit = false;
        var previousRight = 0;
        var first = true;
        Span<uint> fittedRows = stackalloc uint[BoxHeight];
        Span<uint> dilatedRows = stackalloc uint[BoxHeight];
        Span<ulong> packedFitted = stackalloc ulong[BoxWords];
        Span<ulong> packedDilated = stackalloc ulong[BoxWords];

        for (var x = 0; TryNextRun(columns, width, ref x, out var left, out var right); )
        {
            var runWidth = right - left + 1;
            if (runWidth < 3 || runWidth > 12)
            {
                continue;
            }
            if (
                !FitSegment(
                    mask,
                    width,
                    left,
                    right,
                    fittedRows,
                    out var segmentHeight,
                    top,
                    bottom
                )
                || segmentHeight < 8
                || segmentHeight > 14
            )
            {
                continue;
            }
            if (!first && left - previousRight >= 11)
            {
                break;
            }
            first = false;
            previousRight = right;
            var name = Classify(fittedRows, dilatedRows, packedFitted, packedDilated, lootGlyphs);
            if (name is not null)
            {
                if (rejectedAfterDigit)
                {
                    return (0L, false);
                }
                // LootGlyphs holds only single ASCII-digit names (see LoadData),
                // so name[0] is strictly in '0'..'9' here.
                var digit = name[0] - '0';
                if (value > (long.MaxValue - digit) / 10)
                {
                    return (0L, false);
                }
                value = value * 10 + digit;
                any = true;
            }
            else if (any)
            {
                rejectedAfterDigit = true;
            }
        }
        return any ? (value, true) : (0L, false);
    }

    private static bool TryNextRun(
        ReadOnlySpan<int> columns,
        int end,
        ref int x,
        out int left,
        out int right
    )
    {
        while (x < end && columns[x] == 0)
        {
            x++;
        }
        if (x >= end)
        {
            left = right = 0;
            return false;
        }

        left = x;
        while (x < end && columns[x] > 0)
        {
            x++;
        }
        right = x - 1;
        return true;
    }

    private static Rectangle Clip(ImageFrame frame, Rectangle region) =>
        Rectangle.Intersect(region, new Rectangle(0, 0, frame.Width, frame.Height));

    private static void BuildMaskAndColumns(
        ImageFrame frame,
        Rectangle clipped,
        (byte Red, byte Green, byte Blue)[]? prototypes,
        Span<bool> mask,
        Span<int> columns,
        int topRow,
        int bottomRow
    )
    {
        columns.Clear();
        ReadOnlySpan<byte> rgba = frame.Rgba;
        var width = clipped.Width;
        var frameRowStride = frame.Width * 4;
        var baseOffset = (clipped.Y * frame.Width + clipped.X) * 4;
        for (var y = topRow; y < bottomRow; y++)
        {
            var row = rgba.Slice(baseOffset + y * frameRowStride, width * 4);
            var maskIndex = y * width;
            if (prototypes is null)
            {
                for (int x = 0, rgbaOffset = 0; x < width; x++, rgbaOffset += 4, maskIndex++)
                {
                    var matched = IsGlyphPixel(
                        row[rgbaOffset],
                        row[rgbaOffset + 1],
                        row[rgbaOffset + 2]
                    );
                    mask[maskIndex] = matched;
                    if (matched)
                    {
                        columns[x]++;
                    }
                }
            }
            else
            {
                ReadOnlySpan<(byte Red, byte Green, byte Blue)> prototypeSpan = prototypes;
                for (int x = 0, rgbaOffset = 0; x < width; x++, rgbaOffset += 4, maskIndex++)
                {
                    var matched = IsPrototype(
                        row[rgbaOffset],
                        row[rgbaOffset + 1],
                        row[rgbaOffset + 2],
                        prototypeSpan
                    );
                    mask[maskIndex] = matched;
                    if (matched)
                    {
                        columns[x]++;
                    }
                }
            }
        }
    }

    private static bool IsPrototype(
        int red,
        int green,
        int blue,
        ReadOnlySpan<(byte Red, byte Green, byte Blue)> prototypes
    )
    {
        for (var i = 0; i < prototypes.Length; i++)
        {
            var (pr, pg, pb) = prototypes[i];
            var dr = red - pr;
            var dg = green - pg;
            var db = blue - pb;
            if (dr * dr + dg * dg + db * db <= PrototypeToleranceSquared)
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsGlyphPixel(int red, int green, int blue) =>
        Math.Min(red, Math.Min(green, blue)) >= 200 || (red >= 245 && green >= 235 && blue <= 150);

    private static void SplitRun(
        ReadOnlySpan<int> columns,
        int left,
        int right,
        int limit,
        List<(int Left, int Right)> pieces
    )
    {
        if (right - left + 1 <= limit)
        {
            pieces.Add((left, right));
            return;
        }
        var split = WeakestColumn(columns, left, right);
        if (split < 0)
        {
            pieces.Add((left, right));
            return;
        }
        SplitRun(columns, left, split, limit, pieces);
        SplitRun(columns, split + 1, right, limit, pieces);
    }

    private static int WeakestColumn(ReadOnlySpan<int> columns, int left, int right)
    {
        var best = -1;
        var bestCount = int.MaxValue;
        var center = (left + right) / 2;
        var bestCenterDistance = int.MaxValue;
        for (var x = left + 3; x <= right - 3; x++)
        {
            var count = columns[x];
            var centerDistance = Math.Abs(x - center);
            if (count < bestCount || (count == bestCount && centerDistance < bestCenterDistance))
            {
                best = x;
                bestCount = count;
                bestCenterDistance = centerDistance;
            }
        }
        return best;
    }

    private static bool FitSegment(
        ReadOnlySpan<bool> mask,
        int width,
        int left,
        int right,
        Span<uint> fittedRows,
        out int segmentHeight,
        int rowTop,
        int rowBottom
    )
    {
        var topRow = -1;
        for (var y = rowTop; y < rowBottom && topRow < 0; y++)
        {
            var rowOffset = y * width;
            for (var x = left; x <= right; x++)
            {
                if (mask[rowOffset + x])
                {
                    topRow = y;
                    break;
                }
            }
        }
        if (topRow < 0)
        {
            segmentHeight = 0;
            return false;
        }

        var bottomRow = topRow;
        for (var y = rowBottom - 1; y > topRow && bottomRow == topRow; y--)
        {
            var rowOffset = y * width;
            for (var x = left; x <= right; x++)
            {
                if (mask[rowOffset + x])
                {
                    bottomRow = y;
                    break;
                }
            }
        }

        segmentHeight = bottomRow - topRow + 1;
        // Fit straight from the full mask at the segment origin instead of
        // copying the segment into its own array first.
        Fit(
            mask,
            right - left + 1,
            segmentHeight,
            fittedRows,
            originX: left,
            originY: topRow,
            stride: width
        );
        return true;
    }

    private static void Fit(
        ReadOnlySpan<bool> mask,
        int width,
        int height,
        Span<uint> rows,
        int originX,
        int originY,
        int stride
    )
    {
        rows.Clear();
        if (width <= 0 || height <= 0)
        {
            return;
        }
        var scale = Math.Min((double)BoxWidth / width, (double)BoxHeight / height);
        var scaledWidth = Math.Max(1, (int)Math.Round(width * scale));
        var scaledHeight = Math.Max(1, (int)Math.Round(height * scale));
        var offsetX = (BoxWidth - scaledWidth) / 2;
        var offsetY = (BoxHeight - scaledHeight) / 2;
        Span<int> sourceXs = stackalloc int[BoxWidth];
        Span<int> sourceYs = stackalloc int[BoxHeight];
        for (var x = 0; x < scaledWidth; x++)
        {
            sourceXs[x] = Math.Min(width - 1, (int)(x / scale));
        }
        for (var y = 0; y < scaledHeight; y++)
        {
            sourceYs[y] = Math.Min(height - 1, (int)(y / scale));
        }
        for (var y = 0; y < scaledHeight; y++)
        {
            var sourceRow = (originY + sourceYs[y]) * stride + originX;
            uint rowBits = 0;
            for (var x = 0; x < scaledWidth; x++)
            {
                if (mask[sourceRow + sourceXs[x]])
                {
                    rowBits |= 1u << (offsetX + x);
                }
            }
            rows[offsetY + y] = rowBits;
        }
    }

    private static void DilateRows(ReadOnlySpan<uint> rows, Span<uint> dilatedRows)
    {
        uint prev = 0;
        var curr = HorizontalDilate(rows[0]);
        for (var y = 0; y < BoxHeight - 1; y++)
        {
            var next = HorizontalDilate(rows[y + 1]);
            dilatedRows[y] = prev | curr | next;
            prev = curr;
            curr = next;
        }
        dilatedRows[BoxHeight - 1] = prev | curr;
    }

    private static uint HorizontalDilate(uint row) => (row | (row << 1) | (row >> 1)) & RowMask;

    private static void PackRows(ReadOnlySpan<uint> rows, Span<ulong> words)
    {
        for (int y = 0, w = 0; y < BoxHeight; y += 8, w += 3)
        {
            ulong r0 = rows[y];
            ulong r1 = rows[y + 1];
            ulong r2 = rows[y + 2];
            ulong r3 = rows[y + 3];
            ulong r4 = rows[y + 4];
            ulong r5 = rows[y + 5];
            ulong r6 = rows[y + 6];
            ulong r7 = rows[y + 7];

            words[w] = r0 | (r1 << 24) | (r2 << 48);
            words[w + 1] = (r2 >> 16) | (r3 << 8) | (r4 << 32) | (r5 << 56);
            words[w + 2] = (r5 >> 8) | (r6 << 16) | (r7 << 40);
        }
    }

    private static ulong[] PackNew(ReadOnlySpan<uint> rows)
    {
        var words = new ulong[BoxWords];
        PackRows(rows, words);
        return words;
    }

    private static string? Classify(
        ReadOnlySpan<uint> fittedRows,
        Span<uint> dilatedRows,
        Span<ulong> packedFitted,
        Span<ulong> packedDilated,
        ReadOnlySpan<SymbolGlyph> glyphs
    )
    {
        PackRows(fittedRows, packedFitted);
        DilateRows(fittedRows, dilatedRows);
        PackRows(dilatedRows, packedDilated);
        string? bestName = null;
        var bestTotal = MaxAcceptDistance + 1;
        foreach (var glyph in glyphs)
        {
            // A glyph can only win with a total distance below bestTotal
            // (capped at MaxAcceptDistance + 1). Stop each scan once reached.
            var first = HammingPacked(packedDilated, glyph.Fitted, bestTotal);
            if (first >= bestTotal)
            {
                continue;
            }

            var second = HammingPacked(packedFitted, glyph.Dilated, bestTotal - first);
            var total = first + second;
            if (total >= bestTotal)
            {
                continue;
            }

            bestTotal = total;
            bestName = glyph.Name;
            if (bestTotal == 0)
            {
                break;
            }
        }
        return bestName;
    }

    private static int HammingPacked(ReadOnlySpan<ulong> left, ulong[] right, int abortAt)
    {
        var count = 0;
        for (var w = 0; w < BoxWords; w++)
        {
            count += BitOperations.PopCount(left[w] ^ right[w]);
            if (count >= abortAt)
            {
                return count;
            }
        }
        return count;
    }

    private static OcrData LoadData()
    {
        var tables = Load();
        var lootGlyphs = LootTables
            .SelectMany(table => tables[table].Glyphs)
            .Where(glyph => glyph.Name.Length == 1 && char.IsAsciiDigit(glyph.Name[0]))
            .Distinct(SymbolGlyphComparer.Instance)
            .ToArray();
        return new OcrData(tables, lootGlyphs);
    }

    private static Dictionary<string, SymbolTable> Load()
    {
        using var stream = typeof(Reader).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException(
                $"Embedded OCR resource '{ResourceName}' is missing."
            );
        using var reader = new BinaryReader(stream);
        Span<byte> magic = stackalloc byte[4];
        if (
            stream.ReadAtLeast(magic, 4, throwOnEndOfStream: false) != 4
            || !magic.SequenceEqual("AOCR"u8)
        )
        {
            throw new InvalidOperationException("Embedded OCR resource has an invalid header.");
        }
        var version = reader.ReadUInt16();
        if (version != 1)
        {
            throw new InvalidOperationException($"Unsupported OCR resource version {version}.");
        }
        var tableCount = reader.ReadUInt32();
        var tables = new Dictionary<string, SymbolTable>(StringComparer.OrdinalIgnoreCase);
        Span<uint> fittedRows = stackalloc uint[BoxHeight];
        Span<uint> dilatedRows = stackalloc uint[BoxHeight];
        bool[] maskBuffer = [];
        byte[] packedBuffer = [];
        for (var t = 0; t < tableCount; t++)
        {
            var tableName = ReadName(reader);
            var keepTable = NeededTables.Contains(tableName);
            var prototypeCount = reader.ReadByte();
            (byte, byte, byte)[] prototypes;
            if (keepTable)
            {
                prototypes = new (byte, byte, byte)[prototypeCount];
                for (var i = 0; i < prototypeCount; i++)
                {
                    prototypes[i] = (reader.ReadByte(), reader.ReadByte(), reader.ReadByte());
                }
            }
            else
            {
                prototypes = [];
                SkipBytes(stream, prototypeCount * 3);
            }
            var glyphCount = reader.ReadUInt16();
            var glyphs = keepTable ? new List<SymbolGlyph>(glyphCount) : null;
            var maxGlyphWidth = 0;
            for (var g = 0; g < glyphCount; g++)
            {
                if (!keepTable)
                {
                    SkipBytes(stream, reader.ReadByte());
                    var skippedWidth = reader.ReadUInt16();
                    var skippedHeight = reader.ReadUInt16();
                    var skippedBytes = (int)(((long)skippedWidth * skippedHeight + 7) / 8);
                    SkipBytes(stream, skippedBytes);
                    continue;
                }

                var glyphName = ReadName(reader);
                var width = reader.ReadUInt16();
                var height = reader.ReadUInt16();
                if (width == 0 || height == 0)
                {
                    continue;
                }

                var pixelCount = checked(width * height);
                var packedCount = (int)(((long)pixelCount + 7) / 8);

                if (packedBuffer.Length < packedCount)
                {
                    packedBuffer = new byte[packedCount];
                }
                stream.ReadExactly(packedBuffer.AsSpan(0, packedCount));

                if (maskBuffer.Length < pixelCount)
                {
                    maskBuffer = new bool[pixelCount];
                }

                var mask = maskBuffer.AsSpan(0, pixelCount);
                for (var i = 0; i < pixelCount; i++)
                {
                    mask[i] = (packedBuffer[i / 8] >> (7 - (i % 8)) & 1) != 0;
                }
                Fit(mask, width, height, fittedRows, originX: 0, originY: 0, stride: width);
                var fitted = PackNew(fittedRows);
                DilateRows(fittedRows, dilatedRows);
                var dilated = PackNew(dilatedRows);
                glyphs!.Add(new SymbolGlyph(glyphName, fitted, dilated));
                maxGlyphWidth = Math.Max(maxGlyphWidth, width);
            }
            if (keepTable)
            {
                tables[tableName] = new SymbolTable(prototypes, [.. glyphs!], maxGlyphWidth);
            }
        }
        return tables;
    }

    private static void SkipBytes(Stream stream, int count)
    {
        if (count <= 0)
        {
            return;
        }

        if (stream.CanSeek)
        {
            stream.Seek(count, SeekOrigin.Current);
            return;
        }

        Span<byte> scratch = stackalloc byte[256];
        var remaining = count;
        while (remaining > 0)
        {
            var read = stream.Read(scratch[..Math.Min(remaining, scratch.Length)]);
            if (read == 0)
            {
                break;
            }

            remaining -= read;
        }
    }

    private static string ReadName(BinaryReader reader)
    {
        var length = reader.ReadByte();
        if (length == 0)
        {
            return string.Empty;
        }

        Span<byte> buffer = stackalloc byte[length];
        reader.BaseStream.ReadExactly(buffer);
        return Encoding.UTF8.GetString(buffer);
    }

    private sealed class SymbolGlyphComparer : IEqualityComparer<SymbolGlyph>
    {
        public static readonly SymbolGlyphComparer Instance = new();

        public bool Equals(SymbolGlyph? x, SymbolGlyph? y)
        {
            if (ReferenceEquals(x, y))
            {
                return true;
            }
            if (x is null || y is null)
            {
                return false;
            }

            return string.Equals(x.Name, y.Name, StringComparison.Ordinal)
                && x.Fitted.AsSpan().SequenceEqual(y.Fitted)
                && x.Dilated.AsSpan().SequenceEqual(y.Dilated);
        }

        public int GetHashCode(SymbolGlyph obj)
        {
            var hash = new HashCode();
            hash.Add(obj.Name, StringComparer.Ordinal);
            foreach (var word in obj.Fitted)
            {
                hash.Add(word);
            }
            foreach (var word in obj.Dilated)
            {
                hash.Add(word);
            }
            return hash.ToHashCode();
        }
    }
}

internal static class OcrNumericText
{
    public static int ParseQuantity(string? text) =>
        TryAccumulateDigits(text, allowPunctuationOnly: false) ?? 0;

    public static int ParseDamage(string? text) => Math.Clamp(ParseQuantity(text), 0, 100);

    public static int? TryParseDigits(string? text) =>
        TryAccumulateDigits(text, allowPunctuationOnly: true);

    private static int? TryAccumulateDigits(string? text, bool allowPunctuationOnly)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        long value = 0;
        var hasDigits = false;
        foreach (var character in text)
        {
            if (character is >= '0' and <= '9')
            {
                hasDigits = true;
                value = (value * 10) + (character - '0');
                if (value > int.MaxValue)
                {
                    return null;
                }
            }
            else if (
                char.IsDigit(character)
                || (
                    allowPunctuationOnly
                    && !char.IsWhiteSpace(character)
                    && character is not (',' or '.' or '+' or '-')
                )
            )
            {
                return null;
            }
        }

        return hasDigits ? (int)value : null;
    }
}
