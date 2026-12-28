using System.Drawing;
using System.Globalization;
using System.Text;
using Anata.Catalog;

namespace Anata.Core;

internal sealed class Reader
{
    private const int BW = 24,
        BH = 32,
        Cells = BW * BH,
        Waves = 124,
        Pool = Waves + 48,
        NGeom = 6,
        MaxGroup = 6,
        OutlineDark = 55;
    private const double SkipPenalty = 0.05,
        ClassWeight = 0.1,
        OutlineLine = 0.85,
        OutlineKeep = 0.50;
    private static readonly double[][] Basis = BuildBasis();
    private static readonly Lazy<Reader> Shared = new(LoadDefault);

    private readonly (byte R, byte G, byte B)[] colors;
    private readonly int tolerance;
    private readonly double space,
        maxWidth;
    private readonly string[] symbols;
    private readonly byte[] ids;
    private readonly double[][] weights;
    private readonly double[] bias;

    private readonly record struct Run(int Y, int X0, int X1);

    private readonly record struct Box(int X0, int Y0, int X1, int Y1);

    private readonly record struct Component(List<Run> Runs, Box Box, int Ink);

    public Reader(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var r = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (
            !ReadExact(r, 4).AsSpan().SequenceEqual("FOCR"u8)
            || r.ReadUInt16() != 1
            || r.ReadByte() != BW
            || r.ReadByte() != BH
        )
        {
            throw new InvalidDataException("Not a FOCR v1 model.");
        }

        int k = r.ReadUInt16(),
            nwave = r.ReadByte(),
            bits = r.ReadByte(),
            ngeom = r.ReadByte();
        if (ngeom != NGeom || bits is < 1 or > 8)
            throw new InvalidDataException("Not a FOCR v1 model.");

        colors = new (byte, byte, byte)[r.ReadByte()];
        for (var i = 0; i < colors.Length; i++)
            colors[i] = (r.ReadByte(), r.ReadByte(), r.ReadByte());
        tolerance = r.ReadByte();
        space = r.ReadSingle();
        maxWidth = r.ReadSingle();

        symbols = new string[k];
        for (var i = 0; i < k; i++)
            symbols[i] = Encoding.UTF8.GetString(ReadExact(r, r.ReadByte()));

        ids = ReadExact(r, nwave);
        if (ids.Any(id => id >= Pool))
            throw new InvalidDataException("Invalid feature id in FOCR model.");

        var nf = nwave + NGeom;
        var scales = new double[nf];
        for (var i = 0; i < nf; i++)
            scales[i] = (double)r.ReadHalf();
        bias = new double[k + 1];
        for (var i = 0; i <= k; i++)
            bias[i] = (double)r.ReadHalf();

        var packed = ReadExact(r, (nf * (k + 1) * bits + 7) / 8);
        weights = new double[k + 1][];
        for (var c = 0; c <= k; c++)
        {
            weights[c] = new double[nf];
            for (var f = 0; f < nf; f++)
            {
                var at = (f * (k + 1) + c) * bits;
                var raw = 0;
                for (var b = 0; b < bits; b++)
                    raw |= ((packed[(at + b) >> 3] >> ((at + b) & 7)) & 1) << b;
                weights[c][f] = (raw - (1 << (bits - 1))) * scales[f];
            }
        }
    }

    private static Reader LoadDefault()
    {
        using var stream = typeof(Reader).Assembly.GetManifestResourceStream(
            "Anata.Ocr.weights.bin"
        )
            ?? throw new InvalidOperationException(
                "Embedded OCR resource 'Anata.Ocr.weights.bin' is missing."
            );
        return new Reader(stream);
    }

    internal static Reader Default => Shared.Value;

    public string Read(
        ImageFrame frame,
        Rectangle region,
        Func<string, bool>? allow = null,
        (byte R, byte G, byte B)[]? textColors = null,
        double? maxGap = null,
        int? capHeight = null,
        int? tolerance = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(frame);
        var clip = Rectangle.Intersect(region, new Rectangle(0, 0, frame.Width, frame.Height));
        if (clip.IsEmpty)
            return string.Empty;

        var activeTolerance = tolerance ?? this.tolerance;
        if (activeTolerance < 0)
            return string.Empty;

        var allowedList = new List<int>(symbols.Length);
        var disallowedList = new List<int>(symbols.Length + 1);
        for (var i = 0; i < symbols.Length; i++)
        {
            if (allow?.Invoke(symbols[i]) ?? true)
                allowedList.Add(i);
            else
                disallowedList.Add(i);
        }
        if (allowedList.Count == 0)
            return string.Empty;

        // Blank/skip class is always disallowed as a glyph so it contributes to skip probability.
        disallowedList.Add(symbols.Length);
        var allowed = allowedList.ToArray();
        var disallowed = disallowedList.ToArray();

        var activeColors = textColors is { Length: > 0 } ? textColors : colors;
        var tolSq = activeTolerance * activeTolerance;
        ReadOnlySpan<byte> rgba = frame.Rgba;
        var mask = new bool[clip.Height][];
        for (var y = 0; y < clip.Height; y++)
        {
            var row = mask[y] = new bool[clip.Width];
            for (var x = 0; x < clip.Width; x++)
            {
                var p = ((clip.Y + y) * frame.Width + clip.X + x) * 4;
                foreach (var (cr, cg, cb) in activeColors)
                {
                    int dr = rgba[p] - cr,
                        dg = rgba[p + 1] - cg,
                        db = rgba[p + 2] - cb;
                    if (dr * dr + dg * dg + db * db <= tolSq)
                    {
                        row[x] = true;
                        break;
                    }
                }
            }
        }

        var lines = new List<string>();
        foreach (var (top, bottom) in SplitLines(mask))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = ReadLine(
                mask,
                top,
                bottom,
                frame,
                clip.X,
                clip.Y + top,
                allowed,
                disallowed,
                maxGap,
                capHeight
            );
            if (text.Length > 0)
                lines.Add(text);
        }
        return string.Join('\n', lines);
    }

    public static (long Value, bool Valid) ReadLoot(
        ImageFrame frame,
        Rectangle region,
        CancellationToken cancellationToken = default
    )
    {
        var text = Default.Read(frame, region, cancellationToken: cancellationToken);
        var value = TryParseLong(text);
        return value is { } parsed ? (parsed, true) : (0L, false);
    }

    public static int ReadBonusPercent(
        ImageFrame frame,
        Rectangle region,
        CancellationToken cancellationToken = default
    ) =>
        TryParseDigits(
            Default.Read(frame, region, allow: IsDigit, cancellationToken: cancellationToken)
        ) ?? 0;

    public static string ReadDamageText(
        ImageFrame frame,
        CancellationToken cancellationToken = default
    ) =>
        Default.Read(
            frame,
            ScreenCatalog.BattleDamage,
            allow: IsDigit,
            cancellationToken: cancellationToken
        );

    public static string ReadQuantity(
        ImageFrame frame,
        Rectangle region,
        CancellationToken cancellationToken = default
    ) => Default.Read(frame, region, allow: IsDigit, cancellationToken: cancellationToken);

    public static (int Free, int Total, bool Valid) ReadBuilders(
        ImageFrame frame,
        CancellationToken cancellationToken = default
    ) =>
        ParseBuilders(
            Default.Read(frame, ScreenCatalog.VillageBuilder, cancellationToken: cancellationToken)
        );

    public static int ParseQuantity(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        long value = 0;
        foreach (var character in text)
        {
            if (character is >= '0' and <= '9')
            {
                value = (value * 10) + (character - '0');
                if (value > int.MaxValue)
                {
                    return 0;
                }
            }
        }

        return (int)value;
    }

    public static int ParseDamage(string? text) => Math.Clamp(ParseQuantity(text), 0, 100);

    public static int? TryParseDigits(string? text) =>
        TryParseLong(text) is { } value && value <= int.MaxValue ? (int)value : null;

    public static (int Free, int Total, bool Valid) ParseBuilders(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return (0, 0, false);
        }

        var parts = text.Split('/');
        if (
            parts.Length != 2
            || !int.TryParse(
                parts[0].Trim(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var free
            )
            || !int.TryParse(
                parts[1].Trim(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var total
            )
        )
        {
            return (0, 0, false);
        }

        var valid = total >= 1 && free <= total;
        return valid ? (free, total, true) : (0, 0, false);
    }

    public static long? TryParseLong(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var span = text.AsSpan().Trim();
        if (span[0] == '+')
        {
            span = span[1..];
        }

        long value = 0;
        var hasDigits = false;
        foreach (var character in span)
        {
            if (character is >= '0' and <= '9')
            {
                hasDigits = true;
                var digit = character - '0';
                if (value > (long.MaxValue - digit) / 10)
                {
                    return null;
                }

                value = (value * 10) + digit;
            }
            else if (character is not (' ' or '\t' or '\r' or '\n'))
            {
                return null;
            }
        }

        return hasDigits ? value : null;
    }

    private static bool IsDigit(string symbol) =>
        symbol.Length == 1 && symbol[0] is >= '0' and <= '9';

    private static double LogSumExp(double[] values, int[] indices)
    {
        var peak = double.NegativeInfinity;
        foreach (var index in indices)
        {
            if (values[index] > peak)
                peak = values[index];
        }
        var sum = 0.0;
        foreach (var index in indices)
            sum += Math.Exp(values[index] - peak);
        return peak + Math.Log(sum);
    }

    private static byte[] ReadExact(BinaryReader reader, int count)
    {
        var bytes = reader.ReadBytes(count);
        if (bytes.Length != count)
            throw new EndOfStreamException("Truncated FOCR model stream.");
        return bytes;
    }

    private static List<(int Top, int Bottom)> SplitLines(bool[][] mask)
    {
        var bands = new List<(int A, int B)>();
        for (var y = 0; y < mask.Length; )
        {
            if (!mask[y].AsSpan().Contains(true))
            {
                y++;
                continue;
            }
            var start = y;
            while (y < mask.Length && mask[y].AsSpan().Contains(true))
                y++;
            bands.Add((start, y));
        }
        for (var changed = true; changed && bands.Count > 1; )
        {
            changed = false;
            for (var i = 0; i < bands.Count && !changed; i++)
            {
                var (a, b) = bands[i];
                int best = -1,
                    bestGap = int.MaxValue;
                for (var j = i - 1; j <= i + 1; j += 2)
                {
                    if (j < 0 || j >= bands.Count)
                        continue;
                    var (c, d) = bands[j];
                    var gap = j < i ? a - d : c - b;
                    if (b - a <= 0.45 * (d - c) && gap <= 0.35 * (d - c) && gap < bestGap)
                        (best, bestGap) = (j, gap);
                }
                if (best < 0)
                    continue;
                int lo = Math.Min(i, best),
                    hi = Math.Max(i, best);
                bands[lo] = (bands[lo].A, bands[hi].B);
                bands.RemoveAt(hi);
                changed = true;
            }
        }
        if (bands.Count == 0)
            return bands;
        var tallest = bands.Max(v => v.B - v.A);
        bands.RemoveAll(v => v.B - v.A < 0.4 * tallest);
        return bands;
    }

    private static List<Component> Components(bool[][] mask, int top, int bottom)
    {
        var parent = new List<int>();
        var runs = new List<Run>();
        var previous = new List<int>();
        var current = new List<int>();
        int Find(int i)
        {
            while (parent[i] != i)
                i = parent[i] = parent[parent[i]];
            return i;
        }
        for (var y = top; y < bottom; y++)
        {
            var row = mask[y];
            var localY = y - top;
            current.Clear();
            for (var x = 0; x < row.Length; x++)
            {
                if (!row[x])
                    continue;
                var x0 = x;
                while (x + 1 < row.Length && row[x + 1])
                    x++;
                var me = runs.Count;
                runs.Add(new Run(localY, x0, x));
                parent.Add(me);
                foreach (var other in previous)
                {
                    if (runs[other].X0 <= x + 1 && runs[other].X1 >= x0 - 1)
                        parent[Find(other)] = Find(me);
                }
                current.Add(me);
            }
            (previous, current) = (current, previous);
        }
        var groupIndex = new Dictionary<int, int>();
        var order = new List<Component>();
        for (var i = 0; i < runs.Count; i++)
        {
            var root = Find(i);
            var run = runs[i];
            var runInk = run.X1 - run.X0 + 1;
            if (!groupIndex.TryGetValue(root, out var index))
            {
                groupIndex[root] = order.Count;
                order.Add(new Component([run], new Box(run.X0, run.Y, run.X1, run.Y), runInk));
            }
            else
            {
                var comp = order[index];
                comp.Runs.Add(run);
                order[index] = new Component(
                    comp.Runs,
                    new Box(
                        Math.Min(comp.Box.X0, run.X0),
                        Math.Min(comp.Box.Y0, run.Y),
                        Math.Max(comp.Box.X1, run.X1),
                        Math.Max(comp.Box.Y1, run.Y)
                    ),
                    comp.Ink + runInk
                );
            }
        }
        return order;
    }

    private static (int Cap, int Baseline) LineMetrics(List<Component> comps, int? capHeight)
    {
        var maxH = comps.Max(c => c.Box.Y1 - c.Box.Y0 + 1);
        var big = comps
            .Select(c => c.Box.Y1 - c.Box.Y0 + 1)
            .Where(h => h >= 0.5 * maxH)
            .Order()
            .ToList();
        var cap = Math.Max(
            capHeight is > 0 ? capHeight.Value : big[(int)(0.75 * (big.Count - 1))],
            4
        );
        var bottoms = comps
            .Where(c => c.Box.Y1 - c.Box.Y0 + 1 >= 0.6 * cap)
            .Select(c => c.Box.Y1 + 1)
            .Order()
            .ToList();
        if (bottoms.Count == 0)
            bottoms = comps.Select(c => c.Box.Y1 + 1).Order().ToList();
        return (cap, bottoms[bottoms.Count / 2]);
    }

    private static bool[] ExteriorBackground(bool[] comp, int ph, int pw)
    {
        int ew = pw + 2,
            eh = ph + 2;
        var bg = new bool[eh * ew];
        Array.Fill(bg, true);
        for (var y = 0; y < ph; y++)
        for (var x = 0; x < pw; x++)
            if (comp[y * pw + x])
                bg[(y + 1) * ew + x + 1] = false;
        if (ph * pw > 20000)
            return bg;

        var reached = new bool[eh * ew];
        var queue = new int[eh * ew];
        int head = 0,
            tail = 0;
        void Enqueue(int idx)
        {
            if (!reached[idx] && bg[idx])
            {
                reached[idx] = true;
                queue[tail++] = idx;
            }
        }
        for (var x = 0; x < ew; x++)
        {
            Enqueue(x);
            Enqueue((eh - 1) * ew + x);
        }
        for (var y = 1; y < eh - 1; y++)
        {
            Enqueue(y * ew);
            Enqueue(y * ew + ew - 1);
        }
        while (head < tail)
        {
            var idx = queue[head++];
            int y = idx / ew,
                x = idx % ew;
            if (y > 0)
                Enqueue(idx - ew);
            if (y + 1 < eh)
                Enqueue(idx + ew);
            if (x > 0)
                Enqueue(idx - 1);
            if (x + 1 < ew)
                Enqueue(idx + 1);
        }
        return reached;
    }

    private static double OutlineScore(
        Component component,
        ImageFrame frame,
        int xOffset,
        int yOffset,
        int radius,
        int darkMax = OutlineDark
    )
    {
        var b = component.Box;
        int gx0 = b.X0 + xOffset,
            gy0 = b.Y0 + yOffset,
            gx1 = b.X1 + xOffset,
            gy1 = b.Y1 + yOffset;
        int px0 = Math.Max(0, gx0 - radius),
            py0 = Math.Max(0, gy0 - radius);
        int px1 = Math.Min(frame.Width - 1, gx1 + radius),
            py1 = Math.Min(frame.Height - 1, gy1 + radius);
        int pw = px1 - px0 + 1,
            ph = py1 - py0 + 1;

        var comp = new bool[ph * pw];
        foreach (var r in component.Runs)
            comp.AsSpan((r.Y + yOffset - py0) * pw + r.X0 + xOffset - px0, r.X1 - r.X0 + 1)
                .Fill(true);

        var ext = ExteriorBackground(comp, ph, pw);
        var ew = pw + 2;
        ReadOnlySpan<byte> rgba = frame.Rgba;
        var lumLimit = darkMax * 1000;
        var dark = new bool[ph * pw];
        for (var y = 0; y < ph; y++)
        for (var x = 0; x < pw; x++)
        {
            if (!ext[(y + 1) * ew + x + 1])
                continue;
            var p = ((py0 + y) * frame.Width + px0 + x) * 4;
            if (299 * rgba[p] + 587 * rgba[p + 1] + 114 * rgba[p + 2] <= lumLimit)
                dark[y * pw + x] = true;
        }

        var nearH = new bool[ph * pw];
        for (var y = 0; y < ph; y++)
        {
            var row = y * pw;
            for (var x = 0; x < pw; x++)
            {
                if (!dark[row + x])
                    continue;
                int lo = Math.Max(0, x - radius),
                    hi = Math.Min(pw - 1, x + radius);
                nearH.AsSpan(row + lo, hi - lo + 1).Fill(true);
            }
        }
        var nearDark = new bool[ph * pw];
        for (var y = 0; y < ph; y++)
        {
            var row = y * pw;
            for (var x = 0; x < pw; x++)
            {
                if (!nearH[row + x])
                    continue;
                int lo = Math.Max(0, y - radius),
                    hi = Math.Min(ph - 1, y + radius);
                for (var ny = lo; ny <= hi; ny++)
                    nearDark[ny * pw + x] = true;
            }
        }

        int total = 0,
            hits = 0;
        for (var y = 0; y < ph; y++)
        {
            if ((y == 0 && py0 == 0) || (y == ph - 1 && py1 == frame.Height - 1))
                continue;
            for (var x = 0; x < pw; x++)
            {
                if ((x == 0 && px0 == 0) || (x == pw - 1 && px1 == frame.Width - 1))
                    continue;
                var idx = y * pw + x;
                if (!comp[idx])
                    continue;
                var ei = (y + 1) * ew + x + 1;
                if (!ext[ei - ew] && !ext[ei + ew] && !ext[ei - 1] && !ext[ei + 1])
                    continue;
                total++;
                if (nearDark[idx])
                    hits++;
            }
        }
        return total == 0 ? 1.0 : (double)hits / total;
    }

    private static double Percentile75(List<double> values)
    {
        var sorted = values.Order().ToArray();
        var pos = 0.75 * (sorted.Length - 1);
        var lo = (int)Math.Floor(pos);
        var hi = (int)Math.Ceiling(pos);
        return sorted[lo] + (pos - lo) * (sorted[hi] - sorted[lo]);
    }

    private static List<Component> FilterOutlined(
        List<Component> comps,
        ImageFrame frame,
        int xOffset,
        int yOffset,
        int cap
    )
    {
        if (comps.Count < 2)
            return comps;
        var radius = Math.Clamp((int)Math.Round(0.16 * cap), 2, 5);
        var scores = new double[comps.Count];
        var tallScores = new List<double>();
        for (var i = 0; i < comps.Count; i++)
        {
            scores[i] = OutlineScore(comps[i], frame, xOffset, yOffset, radius);
            var b = comps[i].Box;
            if (b.Y1 - b.Y0 + 1 >= 0.6 * cap)
                tallScores.Add(scores[i]);
        }
        if (tallScores.Count >= 3)
        {
            var strong = tallScores.Count(s => s >= OutlineLine);
            if (
                Percentile75(tallScores) < OutlineLine
                && strong < Math.Max(2, tallScores.Count / 3)
            )
            {
                return comps;
            }
        }
        else if (tallScores.Count == 2)
        {
            if (
                Math.Max(tallScores[0], tallScores[1]) < 0.90
                || Math.Min(tallScores[0], tallScores[1]) >= 0.30
            )
            {
                return comps;
            }
        }
        else
        {
            return comps;
        }

        var kept = new List<Component>(comps.Count);
        for (var i = 0; i < comps.Count; i++)
        {
            if (scores[i] >= OutlineKeep)
                kept.Add(comps[i]);
        }
        return kept.Count > 0 ? kept : comps;
    }

    private static IEnumerable<Component> CutWide(Component comp, int cap)
    {
        var box = comp.Box;
        if (box.X1 - box.X0 + 1 <= 0.75 * cap)
        {
            yield return comp;
            yield break;
        }
        var runs = comp.Runs;
        var column = new int[box.X1 - box.X0 + 1];
        foreach (var r in runs)
            for (var x = r.X0; x <= r.X1; x++)
                column[x - box.X0]++;
        var limit = 0.55 * (box.Y1 - box.Y0 + 1);
        var valleys = new List<int>();
        for (var x = 2; x < column.Length - 2; x++)
        {
            if (column[x] <= limit && column[x] <= column[x - 1] && column[x] <= column[x + 1])
                valleys.Add(x);
        }
        valleys.Sort(
            (a, b) =>
            {
                var byCount = column[a].CompareTo(column[b]);
                return byCount != 0 ? byCount : a.CompareTo(b);
            }
        );
        var cuts = new List<int>();
        foreach (var x in valleys)
        {
            if (cuts.Count >= 4)
                break;
            var tooClose = false;
            foreach (var c in cuts)
            {
                if (Math.Abs(x - c) < 3)
                {
                    tooClose = true;
                    break;
                }
            }
            if (!tooClose)
                cuts.Add(x);
        }
        cuts.Sort();
        var edges = new List<int>(cuts.Count + 2) { 0 };
        foreach (var c in cuts)
            edges.Add(c + 1);
        edges.Add(column.Length);
        for (var i = 0; i + 1 < edges.Count; i++)
        {
            int lo = box.X0 + edges[i],
                hi = box.X0 + edges[i + 1] - 1;
            var part = new List<Run>();
            int minX = int.MaxValue,
                minY = int.MaxValue,
                maxX = int.MinValue,
                maxY = int.MinValue,
                ink = 0;
            foreach (var r in runs)
            {
                if (r.X1 < lo || r.X0 > hi)
                    continue;
                int rx0 = Math.Max(r.X0, lo),
                    rx1 = Math.Min(r.X1, hi);
                part.Add(new Run(r.Y, rx0, rx1));
                if (rx0 < minX)
                    minX = rx0;
                if (r.Y < minY)
                    minY = r.Y;
                if (rx1 > maxX)
                    maxX = rx1;
                if (r.Y > maxY)
                    maxY = r.Y;
                ink += rx1 - rx0 + 1;
            }
            if (part.Count > 0)
                yield return new Component(part, new Box(minX, minY, maxX, maxY), ink);
        }
    }

    private string ReadLine(
        bool[][] mask,
        int top,
        int bottom,
        ImageFrame frame,
        int xOffset,
        int yOffset,
        int[] allowed,
        int[] disallowed,
        double? maxGap,
        int? capHeight
    )
    {
        var comps = Components(mask, top, bottom);
        comps.RemoveAll(c => c.Ink < 2);
        if (comps.Count == 0)
            return string.Empty;

        var (cap, baseline) = LineMetrics(comps, capHeight);
        comps.RemoveAll(c =>
            c.Box.Y1 + 1 <= baseline - 1.2 * cap || c.Box.Y0 >= baseline + 0.35 * cap
        );
        if (comps.Count == 0)
            return string.Empty;

        var kept = FilterOutlined(comps, frame, xOffset, yOffset, cap);
        if (kept.Count < comps.Count)
        {
            comps = kept;
            (cap, baseline) = LineMetrics(comps, capHeight);
        }

        var atoms = comps
            .SelectMany(c => CutWide(c, cap))
            .OrderBy(a => a.Box.X0 + a.Box.X1)
            .ThenBy(a => a.Box.Y0)
            .ThenBy(a => a.Box.X0)
            .ToList();

        var candidates = new List<(int I, int J, Box Box, int Ink)>();
        for (var i = 0; i < atoms.Count; i++)
        {
            var box = atoms[i].Box;
            var ink = 0;
            for (var j = i; j < Math.Min(atoms.Count, i + MaxGroup); j++)
            {
                var b = atoms[j].Box;
                box = new Box(
                    Math.Min(box.X0, b.X0),
                    Math.Min(box.Y0, b.Y0),
                    Math.Max(box.X1, b.X1),
                    Math.Max(box.Y1, b.Y1)
                );
                ink += atoms[j].Ink;
                if (j > i && box.X1 - box.X0 + 1 > maxWidth * cap)
                    break;
                candidates.Add((i, j + 1, box, ink));
            }
        }
        candidates.Sort(
            static (a, b) =>
            {
                var byJ = a.J.CompareTo(b.J);
                return byJ != 0 ? byJ : a.I.CompareTo(b.I);
            }
        );

        var best = new double[atoms.Count + 1];
        Array.Fill(best, double.NegativeInfinity);
        best[0] = 0;
        var back = new (int I, int Symbol, Box Box)[atoms.Count + 1];
        foreach (var (i, j, box, ink) in candidates)
        {
            var logp = LogProbabilities(atoms, i, j, box, cap, baseline);
            var s = allowed[0];
            var bestLogp = logp[s];
            for (var k = 1; k < allowed.Length; k++)
            {
                var n = allowed[k];
                if (logp[n] > bestLogp)
                {
                    s = n;
                    bestLogp = logp[n];
                }
            }

            // Count only allowed classes as "is a glyph" so disallowed symbols can be discarded.
            var glyph = LogSumExp(logp, allowed);
            var value = best[i] + ink * (glyph + ClassWeight * (bestLogp - glyph));
            if (value > best[j])
                (best[j], back[j]) = (value, (i, s, box));
            if (j == i + 1)
            {
                var skipP = LogSumExp(logp, disallowed);
                value = best[i] + ink * (skipP - SkipPenalty);
                if (value > best[j])
                    (best[j], back[j]) = (value, (i, -1, box));
            }
        }

        var chosen = new List<(int Symbol, Box Box)>();
        for (var j = atoms.Count; j > 0; j = back[j].I)
        {
            if (back[j].Symbol >= 0)
                chosen.Add((back[j].Symbol, back[j].Box));
        }
        chosen.Reverse();

        if (maxGap is { } limit)
        {
            for (var n = 1; n < chosen.Count; n++)
            {
                if (chosen[n].Box.X0 - chosen[n - 1].Box.X1 - 1 > limit * cap)
                {
                    chosen.RemoveRange(n, chosen.Count - n);
                    break;
                }
            }
        }

        var text = new StringBuilder();
        for (var n = 0; n < chosen.Count; n++)
        {
            if (n > 0 && chosen[n].Box.X0 - chosen[n - 1].Box.X1 - 1 > space * cap)
                text.Append(' ');
            text.Append(symbols[chosen[n].Symbol]);
        }
        return text.ToString();
    }

    private double[] LogProbabilities(
        List<Component> atoms,
        int i,
        int j,
        Box b,
        int cap,
        int baseline
    )
    {
        int w = b.X1 - b.X0 + 1,
            h = b.Y1 - b.Y0 + 1;
        var crop = new bool[w * h];
        for (var a = i; a < j; a++)
            foreach (var r in atoms[a].Runs)
                crop.AsSpan((r.Y - b.Y0) * w + r.X0 - b.X0, r.X1 - r.X0 + 1).Fill(true);

        var box = new double[Cells];
        var scale = Math.Min((double)BW / w, (double)BH / h);
        int sw = Math.Max(1, (int)Math.Round(w * scale)),
            sh = Math.Max(1, (int)Math.Round(h * scale));
        for (var y = 0; y < sh; y++)
        for (var x = 0; x < sw; x++)
            if (crop[Math.Min(h - 1, (int)(y / scale)) * w + Math.Min(w - 1, (int)(x / scale))])
                box[((BH - sh) / 2 + y) * BW + (BW - sw) / 2 + x] = 1;

        double[] gx = Gradient(box, true),
            gy = Gradient(box, false);
        var gdiff = new double[Cells];
        for (var n = 0; n < Cells; n++)
            gdiff[n] = gx[n] - gy[n];
        double[][] channels = [Gradient(gx, true), Gradient(gy, false), Gradient(gx, false), gdiff];

        var features = new double[ids.Length + NGeom];
        for (var n = 0; n < ids.Length; n++)
        {
            var id = ids[n];
            var sum = 0.0;
            if (id < Waves)
            {
                var channel = channels[id % 4];
                var wave = Basis[id / 4];
                for (var p = 0; p < Cells; p++)
                    sum += box[p] * channel[p] * wave[p];
            }
            else
            {
                int row = (id - Waves) / 6,
                    col = (id - Waves) % 6;
                for (var y = 0; y < 4; y++)
                for (var x = 0; x < 4; x++)
                    sum += box[(row * 4 + y) * BW + col * 4 + x];
                sum /= 16;
            }
            features[n] = sum;
        }
        double gh = (double)h / cap,
            drop = (double)(b.Y1 + 1 - baseline) / cap,
            gw = (double)w / cap;
        features[ids.Length] = gh;
        features[ids.Length + 1] = drop;
        features[ids.Length + 2] = gw;
        features[ids.Length + 3] = gh * gh;
        features[ids.Length + 4] = drop * drop;
        features[ids.Length + 5] = gw * gw;

        var z = new double[weights.Length];
        for (var c = 0; c < z.Length; c++)
        {
            z[c] = bias[c];
            for (var f = 0; f < features.Length; f++)
                z[c] += weights[c][f] * features[f];
        }
        var top = double.NegativeInfinity;
        for (var c = 0; c < z.Length; c++)
        {
            if (z[c] > top)
                top = z[c];
        }
        var expSum = 0.0;
        for (var c = 0; c < z.Length; c++)
            expSum += Math.Exp(z[c] - top);
        var total = Math.Log(expSum);
        for (var c = 0; c < z.Length; c++)
            z[c] -= top + total;
        return z;
    }

    private static double[] Gradient(double[] source, bool horizontal)
    {
        var target = new double[Cells];
        int step = horizontal ? 1 : BW,
            length = horizontal ? BW : BH;
        for (var i = 0; i < Cells; i++)
        {
            var at = horizontal ? i % BW : i / BW;
            var low = at > 0 ? i - step : i;
            var high = at < length - 1 ? i + step : i;
            target[i] = (source[high] - source[low]) / (at > 0 && at < length - 1 ? 2 : 1);
        }
        return target;
    }

    private static double[][] BuildBasis()
    {
        var waves = new List<double[]>();
        for (var order = 0; order <= 6; order++)
        for (var u = 0; u <= 3; u++)
        {
            var v = order - u;
            if (v is < 0 or > 3)
                continue;
            for (var part = 0; part < (order == 0 ? 1 : 2); part++)
            {
                var wave = new double[Cells];
                for (var i = 0; i < Cells; i++)
                {
                    var phase =
                        2 * Math.PI * ((double)(u * (i / BW)) / BH + (double)(v * (i % BW)) / BW);
                    wave[i] = part == 0 ? Math.Cos(phase) : Math.Sin(phase);
                }
                waves.Add(wave);
            }
        }
        return [.. waves];
    }
}
