using System.Drawing;
using System.Globalization;
using Anata.Catalog;
using Anata.Core;

namespace Anata.Csv;

internal readonly record struct DropPointDetails(Point Base, Point RandomOffset, Point Clamp);

internal readonly record struct MapDiamond(Point Top, Point Right, Point Bottom, Point Left)
{
    public const string TopLeft = "TOP-LEFT";
    public const string TopRight = "TOP-RIGHT";
    public const string BottomRight = "BOTTOM-RIGHT";
    public const string BottomLeft = "BOTTOM-LEFT";

    public static readonly IReadOnlyList<string> Quadrants =
    [
        TopLeft,
        TopRight,
        BottomRight,
        BottomLeft,
    ];

    public int MinX => Math.Min(Math.Min(Top.X, Right.X), Math.Min(Bottom.X, Left.X));

    public int MaxX => Math.Max(Math.Max(Top.X, Right.X), Math.Max(Bottom.X, Left.X));

    public int MinY => Math.Min(Math.Min(Top.Y, Right.Y), Math.Min(Bottom.Y, Left.Y));

    public int MaxY => Math.Max(Math.Max(Top.Y, Right.Y), Math.Max(Bottom.Y, Left.Y));

    public (Point Start, Point End) EdgeFor(string quarter) =>
        string.Equals(quarter, TopLeft, StringComparison.OrdinalIgnoreCase) ? (Left, Top)
        : string.Equals(quarter, BottomLeft, StringComparison.OrdinalIgnoreCase) ? (Left, Bottom)
        : string.Equals(quarter, TopRight, StringComparison.OrdinalIgnoreCase) ? (Top, Right)
        : (Bottom, Right);

    public Point EdgeMidpoint(string quarter)
    {
        var (start, end) = EdgeFor(quarter);
        return new Point((start.X + end.X) / 2, (start.Y + end.Y) / 2);
    }

    public bool IsInside(int x, int y)
    {
        if (y > ExternalEdges.MaxY)
        {
            return false;
        }

        var point = new Point(x, y);
        return Cross(Top, Right, point) >= 0
            && Cross(Right, Bottom, point) >= 0
            && Cross(Bottom, Left, point) >= 0
            && Cross(Left, Top, point) >= 0;
    }

    internal (double X, double Y) DiagonalCenter()
    {
        var d1x = Bottom.X - Top.X;
        var d1y = Bottom.Y - Top.Y;
        var d2x = Right.X - Left.X;
        var d2y = Right.Y - Left.Y;
        var denom = (double)d1x * d2y - (double)d1y * d2x;
        if (Math.Abs(denom) < 1e-9)
        {
            return (
                (Top.X + Right.X + Bottom.X + Left.X) / 4.0,
                (Top.Y + Right.Y + Bottom.Y + Left.Y) / 4.0
            );
        }

        var dx = Left.X - Top.X;
        var dy = Left.Y - Top.Y;
        var t = ((double)dx * d2y - (double)dy * d2x) / denom;
        return (Top.X + d1x * t, Top.Y + d1y * t);
    }

    internal static long Cross(Point a, Point b, Point p) =>
        (long)(b.X - a.X) * (p.Y - a.Y) - (long)(b.Y - a.Y) * (p.X - a.X);
}

internal sealed class ExternalEdges
{
    private const int OutZonePointCount = 101;

    internal static readonly int MaxY = Math.Min(
        ScreenCatalog.AttackBarProtectY,
        AppConstants.ScreenHeight - 1
    );

    private readonly Point _center;
    private readonly (Point A, Point B)[] _clampSegments;
    private readonly Dictionary<string, Point[]> _outZones;
    private readonly Dictionary<string, Point[]> _edgeLines;
    private readonly Dictionary<string, Point[]> _halfLines;

    public MapDiamond Diamond { get; }

    public Point Center => _center;

    public ExternalEdges(MapDiamond diamond)
    {
        Diamond = diamond;
        var center = diamond.DiagonalCenter();
        _center = new Point(
            (int)Math.Round(center.X, MidpointRounding.AwayFromZero),
            (int)Math.Round(center.Y, MidpointRounding.AwayFromZero)
        );
        _clampSegments = BuildClampSegments(diamond);
        _outZones = new Dictionary<string, Point[]>(
            MapDiamond.Quadrants.Count,
            StringComparer.OrdinalIgnoreCase
        );
        _edgeLines = new Dictionary<string, Point[]>(
            MapDiamond.Quadrants.Count,
            StringComparer.OrdinalIgnoreCase
        );
        _halfLines = new Dictionary<string, Point[]>(
            MapDiamond.Quadrants.Count * 2,
            StringComparer.OrdinalIgnoreCase
        );

        foreach (var quarter in MapDiamond.Quadrants)
        {
            var (start, end) = diamond.EdgeFor(quarter);
            _outZones[quarter] = SampleEdge(start, end, OutZonePointCount - 1);

            var steps = Math.Max(Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y));
            var edgeLine = SampleEdge(start, end, steps);
            _edgeLines[quarter] = edgeLine;

            var firstCount = steps / 2 + 1;
            var firstHalf = edgeLine[..firstCount];
            var secondHalf = edgeLine[firstCount..];
            var firstIsDown =
                string.Equals(quarter, MapDiamond.TopLeft, StringComparison.OrdinalIgnoreCase)
                || string.Equals(
                    quarter,
                    MapDiamond.BottomRight,
                    StringComparison.OrdinalIgnoreCase
                );
            _halfLines[$"{quarter}-DOWN"] = firstIsDown ? firstHalf : secondHalf;
            _halfLines[$"{quarter}-UP"] = firstIsDown ? secondHalf : firstHalf;
        }
    }

    public IReadOnlyList<Point> OutZoneFor(string quarter) =>
        _outZones.TryGetValue(quarter, out var zone) ? zone : _outZones[MapDiamond.BottomRight];

    public IReadOnlyList<Point> EdgeLineFor(string quarter) =>
        _edgeLines.TryGetValue(quarter, out var line) ? line : _edgeLines[MapDiamond.BottomRight];

    public IReadOnlyList<Point> HalfLineFor(string side) =>
        _halfLines.TryGetValue(side, out var line) ? line : [];

    internal bool ContainsHalfLine(string side) => _halfLines.ContainsKey(side);

    public Point PickDropPoint(string quarter, Random random) =>
        PickDropPointWithDetails(quarter, random).Clamp;

    internal DropPointDetails PickDropPointWithDetails(string quarter, Random random)
    {
        var (start, end) = Diamond.EdgeFor(quarter);
        var t = random.NextDouble();
        return ApplyRandomAndClampDetailed(
            start.X + (end.X - start.X) * t,
            start.Y + (end.Y - start.Y) * t,
            random
        );
    }

    public Point ApplyRandomAndClamp(
        double x,
        double y,
        Random random,
        int rangeX = DropGeometry.RandomPixelRange,
        int rangeY = DropGeometry.RandomPixelRange
    ) => ApplyRandomAndClampDetailed(x, y, random, rangeX, rangeY).Clamp;

    internal DropPointDetails ApplyRandomAndClampDetailed(
        double x,
        double y,
        Random random,
        int rangeX = DropGeometry.RandomPixelRange,
        int rangeY = DropGeometry.RandomPixelRange
    )
    {
        var basePoint = new Point(
            (int)Math.Round(x, MidpointRounding.AwayFromZero),
            (int)Math.Round(y, MidpointRounding.AwayFromZero)
        );

        var offsetX = 0;
        var offsetY = 0;
        if (rangeX != 0)
        {
            var absX = Math.Abs(rangeX);
            offsetX = random.Next(-absX, absX + 1);
            x += offsetX;
        }
        if (rangeY != 0)
        {
            var absY = Math.Abs(rangeY);
            offsetY = random.Next(-absY, absY + 1);
            y += offsetY;
        }

        var randomized = new Point(
            (int)Math.Round(x, MidpointRounding.AwayFromZero),
            (int)Math.Round(y, MidpointRounding.AwayFromZero)
        );
        var clamp = ClampInside(randomized);
        return new DropPointDetails(basePoint, new Point(offsetX, offsetY), clamp);
    }

    public Point ClampInside(Point point)
    {
        var maxX = AppConstants.ScreenWidth - 1;
        if (
            point.X >= 0
            && point.X <= maxX
            && point.Y >= 0
            && point.Y <= MaxY
            && Diamond.IsInside(point.X, point.Y)
        )
        {
            return point;
        }

        double bestX = _center.X;
        double bestY = _center.Y;
        var bestDistSq = double.PositiveInfinity;
        foreach (var (a, b) in _clampSegments)
        {
            var (cx, cy) = ClosestPointOnSegment(point, a, b);
            var dx = cx - point.X;
            var dy = cy - point.Y;
            var distSq = dx * dx + dy * dy;
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                bestX = cx;
                bestY = cy;
            }
        }

        var rx = Math.Clamp((int)Math.Round(bestX, MidpointRounding.AwayFromZero), 0, maxX);
        var ry = Math.Clamp((int)Math.Round(bestY, MidpointRounding.AwayFromZero), 0, MaxY);
        // Integer rounding on a diagonal boundary can land outside by a pixel; nudge toward center.
        for (var step = 0; step < 4 && !Diamond.IsInside(rx, ry); step++)
        {
            rx = Math.Clamp(rx + Math.Sign(_center.X - rx), 0, maxX);
            ry = Math.Clamp(ry + Math.Sign(_center.Y - ry), 0, MaxY);
        }

        return Diamond.IsInside(rx, ry) ? new Point(rx, ry) : _center;
    }

    private static (Point A, Point B)[] BuildClampSegments(MapDiamond d)
    {
        if (d.Bottom.Y <= MaxY)
        {
            return [(d.Left, d.Top), (d.Top, d.Right), (d.Right, d.Bottom), (d.Bottom, d.Left)];
        }

        var leftX = (int)
            Math.Ceiling(
                d.Left.X
                    + (double)(d.Bottom.X - d.Left.X) * (MaxY - d.Left.Y) / (d.Bottom.Y - d.Left.Y)
            );
        var rightX = (int)
            Math.Floor(
                d.Right.X
                    + (double)(d.Bottom.X - d.Right.X)
                        * (MaxY - d.Right.Y)
                        / (d.Bottom.Y - d.Right.Y)
            );
        var bottomLeft = new Point(leftX, MaxY);
        var bottomRight = new Point(rightX, MaxY);
        return
        [
            (d.Left, d.Top),
            (d.Top, d.Right),
            (d.Right, bottomRight),
            (bottomRight, bottomLeft),
            (bottomLeft, d.Left),
        ];
    }

    private static (double X, double Y) ClosestPointOnSegment(Point p, Point a, Point b)
    {
        var abx = (double)(b.X - a.X);
        var aby = (double)(b.Y - a.Y);
        var lenSq = abx * abx + aby * aby;
        if (lenSq == 0)
        {
            return (a.X, a.Y);
        }

        var t = Math.Clamp(((p.X - a.X) * abx + (p.Y - a.Y) * aby) / lenSq, 0.0, 1.0);
        return (a.X + abx * t, a.Y + aby * t);
    }

    private static Point[] SampleEdge(Point start, Point end, int steps)
    {
        var maxX = AppConstants.ScreenWidth - 1;
        Point ClampPoint(double x, double y) =>
            new(
                Math.Clamp((int)Math.Round(x, MidpointRounding.AwayFromZero), 0, maxX),
                Math.Clamp((int)Math.Round(y, MidpointRounding.AwayFromZero), 0, MaxY)
            );

        if (steps <= 0)
        {
            return [ClampPoint(start.X, start.Y)];
        }

        var points = new Point[steps + 1];
        var dx = (double)(end.X - start.X);
        var dy = (double)(end.Y - start.Y);
        for (var i = 0; i <= steps; i++)
        {
            points[i] = ClampPoint(start.X + (dx * i) / steps, start.Y + (dy * i) / steps);
        }

        return points;
    }
}

internal static class DropGeometry
{
    public const string DefaultMainSide = MapDiamond.BottomRight;

    internal const int RandomPixelRange = 4;

    private readonly struct SliceQuadrant(
        int slice1,
        int slice2,
        double e1x,
        double e1y,
        double e2x,
        double e2y,
        double det
    )
    {
        public readonly int Slice1 = slice1;
        public readonly int Slice2 = slice2;
        public readonly double E1x = e1x;
        public readonly double E1y = e1y;
        public readonly double E2x = e2x;
        public readonly double E2y = e2y;
        public readonly double Det = det;
    }

    private static readonly (int Dx, int Dy)[] NeighborOffsets =
    [
        (1, 0),
        (1, 1),
        (0, 1),
        (-1, 1),
        (-1, 0),
        (-1, -1),
        (0, -1),
        (1, -1),
    ];

    private static readonly int[] TopLeftDirections = [5, 6, 4, 7, 3, 2, 0, 1];
    private static readonly int[] TopRightDirections = [7, 6, 0, 1, 5, 4, 2, 3];
    private static readonly int[] BottomLeftDirections = [3, 2, 4, 1, 5, 6, 0, 7];
    private static readonly int[] BottomRightDirections = [1, 2, 0, 3, 7, 4, 6, 5];

    private const double SliceInclusionLimit = 1.01;

    internal static readonly MapDiamond HomeVillageDiamond = new(
        Top: ScreenCatalog.HVTop,
        Right: ScreenCatalog.HVRight,
        Bottom: ScreenCatalog.HVBottom,
        Left: ScreenCatalog.HVLeft
    );

    internal static readonly ExternalEdges HomeVillageEdges = new(HomeVillageDiamond);

    private static readonly (double X, double Y) DiamondCenter =
        HomeVillageDiamond.DiagonalCenter();

    internal static Point CenterPoint => HomeVillageEdges.Center;

    private static readonly SliceQuadrant SliceTopLeft = CreateSliceQuadrant(
        HomeVillageDiamond.Left,
        HomeVillageDiamond.Top,
        6,
        5
    );

    private static readonly SliceQuadrant SliceTopRight = CreateSliceQuadrant(
        HomeVillageDiamond.Top,
        HomeVillageDiamond.Right,
        4,
        3
    );

    private static readonly SliceQuadrant SliceBottomLeft = CreateSliceQuadrant(
        HomeVillageDiamond.Left,
        HomeVillageDiamond.Bottom,
        7,
        8
    );

    private static readonly SliceQuadrant SliceBottomRight = CreateSliceQuadrant(
        HomeVillageDiamond.Bottom,
        HomeVillageDiamond.Right,
        1,
        2
    );

    private static readonly Dictionary<string, Dictionary<string, string>> Aliases = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        [MapDiamond.BottomRight] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["FRONT-LEFT"] = "BOTTOM-RIGHT-DOWN",
            ["FRONT-RIGHT"] = "BOTTOM-RIGHT-UP",
            ["RIGHT-FRONT"] = "TOP-RIGHT-DOWN",
            ["RIGHT-BACK"] = "TOP-RIGHT-UP",
            ["LEFT-FRONT"] = "BOTTOM-LEFT-DOWN",
            ["LEFT-BACK"] = "BOTTOM-LEFT-UP",
            ["BACK-LEFT"] = "TOP-LEFT-DOWN",
            ["BACK-RIGHT"] = "TOP-LEFT-UP",
        },
        [MapDiamond.BottomLeft] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["FRONT-LEFT"] = "BOTTOM-LEFT-UP",
            ["FRONT-RIGHT"] = "BOTTOM-LEFT-DOWN",
            ["RIGHT-FRONT"] = "BOTTOM-RIGHT-DOWN",
            ["RIGHT-BACK"] = "BOTTOM-RIGHT-UP",
            ["LEFT-FRONT"] = "TOP-LEFT-DOWN",
            ["LEFT-BACK"] = "TOP-LEFT-UP",
            ["BACK-LEFT"] = "TOP-RIGHT-UP",
            ["BACK-RIGHT"] = "TOP-RIGHT-DOWN",
        },
        [MapDiamond.TopLeft] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["FRONT-LEFT"] = "TOP-LEFT-UP",
            ["FRONT-RIGHT"] = "TOP-LEFT-DOWN",
            ["RIGHT-FRONT"] = "BOTTOM-LEFT-UP",
            ["RIGHT-BACK"] = "BOTTOM-LEFT-DOWN",
            ["LEFT-FRONT"] = "TOP-RIGHT-UP",
            ["LEFT-BACK"] = "TOP-RIGHT-DOWN",
            ["BACK-LEFT"] = "BOTTOM-RIGHT-UP",
            ["BACK-RIGHT"] = "BOTTOM-RIGHT-DOWN",
        },
        [MapDiamond.TopRight] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["FRONT-LEFT"] = "TOP-RIGHT-DOWN",
            ["FRONT-RIGHT"] = "TOP-RIGHT-UP",
            ["RIGHT-FRONT"] = "TOP-LEFT-UP",
            ["RIGHT-BACK"] = "TOP-LEFT-DOWN",
            ["LEFT-FRONT"] = "BOTTOM-RIGHT-UP",
            ["LEFT-BACK"] = "BOTTOM-RIGHT-DOWN",
            ["BACK-LEFT"] = "BOTTOM-LEFT-DOWN",
            ["BACK-RIGHT"] = "BOTTOM-LEFT-UP",
        },
    };

    private static readonly Dictionary<string, (int Down, int Up)> QuadrantSlices = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        [MapDiamond.TopLeft] = (6, 5),
        [MapDiamond.TopRight] = (3, 4),
        [MapDiamond.BottomLeft] = (8, 7),
        [MapDiamond.BottomRight] = (1, 2),
    };

    internal static int NextRandomDelayMs(Random random) => random.Next(10, 100);

    internal static string FormatTapCoordinates(in DropPointDetails details) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"base=({details.Base.X},{details.Base.Y}) random=({details.RandomOffset.X:+#;-#;0},{details.RandomOffset.Y:+#;-#;0}) clamp=({details.Clamp.X},{details.Clamp.Y})"
        );

    internal static (int Down, int Up) SlicesFor(string quadrant) => QuadrantSlices[quadrant];

    internal static Point? ResolveTownHallPoint(
        IEnumerable<CsvDropPoint> definitions,
        Point townHallCenter,
        string mainSide,
        Random random,
        out bool usedFallback,
        Logger? logger = null
    )
    {
        foreach (var definition in definitions)
        {
            if (definition.BuildingTarget != CsvBuildingTarget.TownHall)
            {
                continue;
            }

            if (!townHallCenter.IsEmpty)
            {
                usedFallback = false;
                return townHallCenter;
            }

            usedFallback = true;
            var resolvedSide = CsvMakeSideResolver.Resolve(definition.Side, random);
            var side = TryResolveSide(resolvedSide, mainSide, out var found) ? found : string.Empty;
            logger?.Debug(
                $"Town Hall fallback side='{side}' rawSide='{definition.Side}' mainSide={mainSide}"
            );
            return RandomPointOnSide(side, random);
        }

        usedFallback = false;
        return null;
    }

    internal static IReadOnlyList<Point> BuildDropVector(
        string label,
        CsvDropPoint definition,
        string mainSide,
        Point? townHallPoint,
        CsvWallLocations wallLocations,
        Random random,
        Logger? logger = null,
        bool clamp = true
    )
    {
        if (definition.BuildingTarget == CsvBuildingTarget.None)
        {
            return MakePoints(definition, mainSide, random, logger, label, clamp);
        }

        var targetPoint = definition.BuildingTarget switch
        {
            CsvBuildingTarget.TownHall => townHallPoint,
            CsvBuildingTarget.ExternalWall => wallLocations.External,
            CsvBuildingTarget.InternalWall => wallLocations.Internal,
            _ => null,
        };
        var targetEdge =
            targetPoint is not null && definition.Count == 5
                ? HomeVillageEdges.EdgeLineFor(mainSide)
                : [];
        return MakeTargetPoints(
            definition,
            targetPoint,
            targetEdge,
            mainSide,
            random,
            logger,
            clamp
        );
    }

    internal static Dictionary<string, IReadOnlyList<Point>> BuildDropVectors(
        IEnumerable<KeyValuePair<string, CsvDropPoint>> definitions,
        string mainSide,
        Point? townHallPoint,
        CsvWallLocations wallLocations,
        Random random,
        Logger? logger = null,
        bool clamp = true
    )
    {
        Dictionary<string, IReadOnlyList<Point>> dropVectors = new(
            StringComparer.OrdinalIgnoreCase
        );
        foreach (var (label, definition) in definitions)
        {
            dropVectors[label] = BuildDropVector(
                label,
                definition,
                mainSide,
                townHallPoint,
                wallLocations,
                random,
                logger,
                clamp
            );
        }

        return dropVectors;
    }

    public static IReadOnlyList<Point> MakePoints(
        CsvDropPoint point,
        string mainSide,
        Random random,
        Logger? logger = null,
        string label = "",
        bool clamp = true
    )
    {
        var makeSide = CsvMakeSideResolver.Resolve(point.Side, random);
        if (!TryResolveSide(makeSide, mainSide, out var side))
        {
            logger?.Warn(
                $"Vector '{label}': invalid side '{point.Side}'; falling back to map center"
            );
            logger?.Debug(
                $"mainSide={mainSide} fallback=({ScreenCatalog.MapCenterFallback.X},{ScreenCatalog.MapCenterFallback.Y})"
            );
            return [ScreenCatalog.MapCenterFallback];
        }

        var line = HomeVillageEdges.HalfLineFor(side);
        if (line.Count == 0)
        {
            logger?.Warn(
                $"Vector '{label}': drop line '{side}' is empty; falling back to map center"
            );
            logger?.Debug(
                $"fallback=({ScreenCatalog.MapCenterFallback.X},{ScreenCatalog.MapCenterFallback.Y})"
            );
            return [ScreenCatalog.MapCenterFallback];
        }

        var extInt =
            string.Equals(point.Direction, "IGNORE", StringComparison.OrdinalIgnoreCase)
            || string.Equals(point.Direction, "EXT-INT", StringComparison.OrdinalIgnoreCase);
        var reversed = side
            is "TOP-LEFT-DOWN"
                or "TOP-RIGHT-UP"
                or "BOTTOM-LEFT-UP"
                or "BOTTOM-RIGHT-DOWN"
            ? !extInt
            : extInt;

        var count = Math.Max(1, Math.Abs(point.Count));
        var p = Math.Max(1, line.Count / count);

        List<Point> result = new(line.Count / p);
        int sumX = 0,
            sumY = 0,
            inGroup = 0;
        for (var step = 1; step <= line.Count; step++)
        {
            var pixel = line[reversed ? line.Count - step : step - 1];
            sumX += pixel.X;
            sumY += pixel.Y;
            inGroup++;
            if (step % p != 0)
            {
                continue;
            }

            var mean = new Point(
                (int)Math.Round(sumX / (double)inGroup, MidpointRounding.AwayFromZero),
                (int)Math.Round(sumY / (double)inGroup, MidpointRounding.AwayFromZero)
            );
            var raw = OffsetPointRaw(mean, side, point.Offset);
            result.Add(clamp ? HomeVillageEdges.ClampInside(raw) : raw);
            sumX = 0;
            sumY = 0;
            inGroup = 0;
        }

        logger?.Debug(
            $"Built vector='{label}' side='{side}' rawSide='{point.Side}' points={result.Count} offset={point.Offset} dir={point.Direction} clamp={clamp}"
        );
        return result;
    }

    private static Point OffsetPointRaw(Point center, string side, int offset)
    {
        var left =
            side.StartsWith("TOP-LEFT", StringComparison.OrdinalIgnoreCase)
            || side.StartsWith("BOTTOM-LEFT", StringComparison.OrdinalIgnoreCase);
        var top = side.StartsWith("TOP-", StringComparison.OrdinalIgnoreCase);
        var l = 8 * offset;
        return new Point(center.X + (left ? -l : l), center.Y + (top ? -l : l));
    }

    private static bool IsLeftHalf(Point point) =>
        MapDiamond.Cross(HomeVillageDiamond.Top, HomeVillageDiamond.Bottom, point) >= 0;

    private static bool IsTopHalf(Point point) =>
        MapDiamond.Cross(HomeVillageDiamond.Left, HomeVillageDiamond.Right, point) <= 0;

    internal static bool TryResolveSide(string csvSide, string mainSide, out string side)
    {
        if (
            Aliases.TryGetValue(mainSide, out var aliases)
            && aliases.TryGetValue(csvSide, out var alias)
        )
        {
            side = alias;
            return true;
        }

        if (HomeVillageEdges.ContainsHalfLine(csvSide))
        {
            side = csvSide;
            return true;
        }

        side = "";
        return false;
    }

    private static SliceQuadrant CreateSliceQuadrant(
        Point corner1,
        Point corner2,
        int slice1,
        int slice2
    )
    {
        var e1x = corner1.X - DiamondCenter.X;
        var e1y = corner1.Y - DiamondCenter.Y;
        var e2x = corner2.X - DiamondCenter.X;
        var e2y = corner2.Y - DiamondCenter.Y;
        return new SliceQuadrant(slice1, slice2, e1x, e1y, e2x, e2y, e1x * e2y - e1y * e2x);
    }

    private static string BestSide(long topLeft, long topRight, long bottomLeft, long bottomRight)
    {
        var maxValue = bottomRight;
        var side = DefaultMainSide;
        if (topLeft > maxValue)
        {
            maxValue = topLeft;
            side = MapDiamond.TopLeft;
        }

        if (topRight > maxValue)
        {
            maxValue = topRight;
            side = MapDiamond.TopRight;
        }

        if (bottomLeft > maxValue)
        {
            side = MapDiamond.BottomLeft;
        }
        return side;
    }

    internal static string SelectMainSide(
        IReadOnlyList<CsvSideRow> plan,
        Point townHall,
        Random random,
        Logger? logger = null
    )
    {
        long topLeft = 0,
            topRight = 0,
            bottomLeft = 0,
            bottomRight = 0;
        var totalWeight = 0L;
        var sawWeightedRow = false;
        foreach (var row in plan)
        {
            var forcedSide = row.ForcedSide;
            var forcedPool = CsvMakeSideResolver.ForcedPool(forcedSide);
            if (forcedPool is not null)
            {
                var side =
                    forcedPool.Count == 1
                        ? forcedPool[0]
                        : forcedPool[random.Next(0, forcedPool.Count)];
                logger?.Debug(
                    $"mainSide={side} source=forced pool='{forcedSide}' poolSize={forcedPool.Count}"
                );
                return side;
            }

            sawWeightedRow = true;
            totalWeight += row.TownHallWeight;
        }

        var thSlice = 0;
        if (totalWeight != 0 && !townHall.IsEmpty)
        {
            thSlice = Slice8(townHall);
            switch (thSlice)
            {
                case 1 or 2:
                    bottomRight = totalWeight;
                    break;
                case 3 or 4:
                    topRight = totalWeight;
                    break;
                case 5 or 6:
                    topLeft = totalWeight;
                    break;
                case 7 or 8:
                    bottomLeft = totalWeight;
                    break;
            }
        }

        var mainSide = BestSide(topLeft, topRight, bottomLeft, bottomRight);
        if (sawWeightedRow)
        {
            var thText = townHall.IsEmpty ? "none" : $"({townHall.X},{townHall.Y}),slice={thSlice}";
            logger?.Debug(
                $"mainSide={mainSide} source=th_weight th={thText} weights=[TL={topLeft},TR={topRight},BL={bottomLeft},BR={bottomRight}] totalWeight={totalWeight}"
            );
        }
        else if (plan.Count == 0)
        {
            logger?.Debug($"mainSide={DefaultMainSide} source=default_no_side_rows");
        }
        return mainSide;
    }

    internal static int Slice8(Point pixel)
    {
        if (IsLeftHalf(pixel))
        {
            return IsTopHalf(pixel)
                ? ClassifySlice(pixel, in SliceTopLeft)
                : ClassifySlice(pixel, in SliceBottomLeft);
        }

        return IsTopHalf(pixel)
            ? ClassifySlice(pixel, in SliceTopRight)
            : ClassifySlice(pixel, in SliceBottomRight);
    }

    private static int ClassifySlice(Point pixel, in SliceQuadrant q)
    {
        if (Math.Abs(q.Det) < 1e-9)
        {
            return 0;
        }

        var ux = pixel.X - DiamondCenter.X;
        var uy = pixel.Y - DiamondCenter.Y;
        var alpha = (ux * q.E2y - uy * q.E2x) / q.Det;
        var beta = (q.E1x * uy - q.E1y * ux) / q.Det;
        if (alpha < -1e-9 || beta < -1e-9 || alpha + beta > SliceInclusionLimit)
        {
            return 0;
        }

        return alpha >= beta ? q.Slice1 : q.Slice2;
    }

    private static string TargetDisplayName(CsvBuildingTarget target) =>
        target switch
        {
            CsvBuildingTarget.TownHall => "Town Hall",
            CsvBuildingTarget.ExternalWall => "External Wall",
            CsvBuildingTarget.InternalWall => "Internal Wall",
            _ => "",
        };

    public static IReadOnlyList<Point> MakeTargetPoints(
        CsvDropPoint point,
        Point? targetPoint,
        IReadOnlyList<Point> edgePoints,
        string mainSide,
        Random random,
        Logger? logger = null,
        bool clamp = true
    )
    {
        if (point.BuildingTarget == CsvBuildingTarget.None)
        {
            logger?.Warn($"CSV row {point.RowNumber}: MAKE target is None; skipping");
            return [];
        }

        var displayName = TargetDisplayName(point.BuildingTarget);
        var makeSide = CsvMakeSideResolver.Resolve(point.Side, random);
        if (!TryResolveSide(makeSide, mainSide, out var side))
        {
            logger?.Warn(
                $"CSV row {point.RowNumber}: invalid side '{makeSide}' for target '{displayName}'; skipping"
            );
            logger?.Debug($"mainSide={mainSide}");
            return [];
        }

        if (targetPoint is null)
        {
            logger?.Warn($"CSV row {point.RowNumber}: target '{displayName}' not found; skipping");
            return [];
        }

        var location = targetPoint.Value;
        switch (point.Count)
        {
            case 1:
            {
                var raw = OffsetPointRaw(location, side, point.Offset);
                var drop = clamp ? HomeVillageEdges.ClampInside(raw) : raw;
                var clampNote =
                    clamp && drop != raw ? $" raw=({raw.X},{raw.Y}) clamped=true" : string.Empty;
                logger?.Debug(
                    $"Target point row={point.RowNumber} target='{displayName}' side='{side}' offset={point.Offset} clamp={clamp} drop=({drop.X},{drop.Y}){clampNote}"
                );
                return [drop];
            }
            case 5:
                if (edgePoints.Count == 0)
                {
                    logger?.Warn(
                        $"CSV row {point.RowNumber}: empty edge line for target '{displayName}' (count=5); skipping"
                    );
                    return [];
                }

                var result = DeployableNextTo(location, side, edgePoints);
                if (result.Length == 0)
                {
                    logger?.Warn(
                        $"CSV row {point.RowNumber}: no deployable points found near target '{displayName}'"
                    );
                    logger?.Debug($"anchor=({location.X},{location.Y}) side='{side}'");
                    return result;
                }

                logger?.Debug(
                    $"Target points row={point.RowNumber} target='{displayName}' anchor=({location.X},{location.Y}) side='{side}' points=[{string.Join(", ", result.Select(p => $"({p.X},{p.Y})"))}]"
                );
                return result;
            default:
                logger?.Warn(
                    $"CSV row {point.RowNumber}: unsupported count {point.Count} for target '{displayName}'; expected 1 or 5"
                );
                return [];
        }
    }

    private static Point[] DeployableNextTo(
        Point location,
        string side,
        IReadOnlyList<Point> edgePoints
    )
    {
        var directions = side switch
        {
            "TOP-LEFT-UP" or "TOP-LEFT-DOWN" => TopLeftDirections,
            "TOP-RIGHT-UP" or "TOP-RIGHT-DOWN" => TopRightDirections,
            "BOTTOM-LEFT-UP" or "BOTTOM-LEFT-DOWN" => BottomLeftDirections,
            _ => BottomRightDirections,
        };
        List<Point> result = [];
        HashSet<Point> seen = [];
        for (var distance = 10; distance <= 64 && result.Count < 16; distance += 4)
        {
            foreach (var direction in directions)
            {
                (var dx, var dy) = NeighborOffsets[direction];
                var scale =
                    dx != 0 && dy != 0 ? (int)Math.Round(distance / Math.Sqrt(2)) : distance;
                var candidate = new Point(location.X + dx * scale, location.Y + dy * scale);
                if (!seen.Add(candidate) || !HomeVillageDiamond.IsInside(candidate.X, candidate.Y))
                {
                    continue;
                }

                result.Add(candidate);
                if (result.Count == 16)
                {
                    break;
                }
            }
        }

        return result
            .OrderBy(candidate => MinManhattanDistance(candidate, edgePoints))
            .ThenBy(candidate =>
                Math.Abs(candidate.X - location.X) + Math.Abs(candidate.Y - location.Y)
            )
            .Take(5)
            .ToArray();
    }

    private static int MinManhattanDistance(Point candidate, IReadOnlyList<Point> points)
    {
        var best = int.MaxValue;
        for (var i = 0; i < points.Count; i++)
        {
            var distance =
                Math.Abs(points[i].X - candidate.X) + Math.Abs(points[i].Y - candidate.Y);
            if (distance < best)
            {
                best = distance;
            }
        }
        return best;
    }

    public static Point RandomPointOnSide(string side, Random random)
    {
        var line = HomeVillageEdges.HalfLineFor(side);
        if (line.Count == 0)
        {
            line = HomeVillageEdges.HalfLineFor("BOTTOM-RIGHT-DOWN");
        }

        return line.Count == 0 ? CenterPoint : line[random.Next(line.Count)];
    }
}
