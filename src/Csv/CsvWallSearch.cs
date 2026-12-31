using System.Drawing;
using Anata.Catalog;
using Anata.Core;

namespace Anata.Csv;

internal sealed record CsvWallLocations(Point? External, Point? Internal)
{
    public static readonly CsvWallLocations None = new(null, null);
}

internal static class CsvWallSearch
{
    private const int InnerWallMinEdgeDistance = 40;

    public static CsvWallLocations Find(
        Vision vision,
        ImageFrame frame,
        string mainSide,
        CancellationToken cancellationToken,
        Logger? logger = null
    )
    {
        ArgumentNullException.ThrowIfNull(vision);
        ArgumentNullException.ThrowIfNull(frame);
        var bands = SearchBands(mainSide);
        List<Point> candidates = [];
        foreach (var band in bands)
        {
            foreach (
                var match in vision.SearchTemplatesByPrefix(
                    ScreenCatalog.WallTemplatePrefix,
                    frame,
                    cancellationToken,
                    band
                )
            )
            {
                candidates.Add(match.Center);
            }
        }

        var locations = Select(candidates, mainSide);
        if (locations.External is { } external)
        {
            var internalText = locations.Internal is { } internalWall
                ? $"({internalWall.X},{internalWall.Y})"
                : "none";
            logger?.Debug(
                $"Wall search side={mainSide} ext=({external.X},{external.Y}) int={internalText} candidates={candidates.Count} bands={bands.Count} minInnerDist={InnerWallMinEdgeDistance}"
            );
        }
        else
        {
            logger?.Debug(
                $"Wall search side={mainSide} ext=none candidates={candidates.Count} bands={bands.Count}"
            );
        }

        return locations;
    }

    internal static IReadOnlyList<Rectangle> SearchBands(string mainSide)
    {
        var edge = DropGeometry.HomeVillageDiamond.EdgeMidpoint(mainSide);
        var center = DropGeometry.CenterPoint;
        var signX = edge.X < center.X ? 1 : -1;
        var signY = edge.Y < center.Y ? 1 : -1;
        List<Rectangle> bands = [];
        for (var band = 0; band < ScreenCatalog.WallBandCount; band++)
        {
            var x1 = edge.X + band * signX * ScreenCatalog.WallBandStepX;
            var y1 = edge.Y + band * signY * ScreenCatalog.WallBandStepY;
            var x2 = x1 + signX * ScreenCatalog.WallBandWidth;
            var y2 = y1 + signY * ScreenCatalog.WallBandHeight;
            bands.Add(
                new Rectangle(
                    Math.Min(x1, x2),
                    Math.Min(y1, y2),
                    ScreenCatalog.WallBandWidth,
                    ScreenCatalog.WallBandHeight
                )
            );
        }

        return bands;
    }

    internal static CsvWallLocations Select(IReadOnlyList<Point> candidates, string mainSide)
    {
        if (candidates.Count == 0)
        {
            return CsvWallLocations.None;
        }

        var edge = DropGeometry.HomeVillageDiamond.EdgeMidpoint(mainSide);
        Span<double> distances =
            candidates.Count <= 256
                ? stackalloc double[candidates.Count]
                : new double[candidates.Count];

        var external = candidates[0];
        var externalDistance = EdgeDistance(external, edge);
        distances[0] = externalDistance;
        for (var i = 1; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            var distance = EdgeDistance(candidate, edge);
            distances[i] = distance;
            if (IsBetterWall(candidate, distance, external, externalDistance))
            {
                external = candidate;
                externalDistance = distance;
            }
        }

        Point? internalWall = null;
        var internalDistance = double.PositiveInfinity;
        for (var i = 0; i < candidates.Count; i++)
        {
            var distance = distances[i];
            if (distance - externalDistance < InnerWallMinEdgeDistance)
            {
                continue;
            }

            var candidate = candidates[i];
            if (
                internalWall is not { } best
                || IsBetterWall(candidate, distance, best, internalDistance)
            )
            {
                internalWall = candidate;
                internalDistance = distance;
            }
        }

        return new CsvWallLocations(external, internalWall);
    }

    private static bool IsBetterWall(
        Point candidate,
        double distance,
        Point current,
        double currentDistance
    ) =>
        distance != currentDistance ? distance < currentDistance
        : candidate.X != current.X ? candidate.X < current.X
        : candidate.Y < current.Y;

    private static double EdgeDistance(Point point, Point edge)
    {
        var dx = (double)(point.X - edge.X);
        var dy = (double)(point.Y - edge.Y);
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
