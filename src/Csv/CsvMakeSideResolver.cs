namespace Anata.Csv;

internal static class CsvMakeSideResolver
{
    private static readonly string[] TopLeftPool = [MapDiamond.TopLeft];
    private static readonly string[] TopRightPool = [MapDiamond.TopRight];
    private static readonly string[] BottomLeftPool = [MapDiamond.BottomLeft];
    private static readonly string[] BottomRightPool = [MapDiamond.BottomRight];
    private static readonly string[] TopPool = [MapDiamond.TopLeft, MapDiamond.TopRight];
    private static readonly string[] BotPool = [MapDiamond.BottomLeft, MapDiamond.BottomRight];

    private static readonly string[] RandomSides =
    [
        "FRONT-LEFT",
        "FRONT-RIGHT",
        "BACK-LEFT",
        "BACK-RIGHT",
        "LEFT-FRONT",
        "LEFT-BACK",
        "RIGHT-FRONT",
        "RIGHT-BACK",
    ];

    private static readonly HashSet<string> ValidSides = new(
        RandomSides,
        StringComparer.OrdinalIgnoreCase
    )
    {
        "RANDOM",
    };

    internal static string NormalizeSide(string side)
    {
        var trimmed = side.Trim();
        return (trimmed.Contains('_') ? trimmed.Replace('_', '-') : trimmed).ToUpperInvariant();
    }

    public static bool IsValidSide(string side) => ValidSides.Contains(NormalizeSide(side));

    public static IReadOnlyList<string>? ForcedPool(string? side) =>
        side is null
            ? null
            : NormalizeSide(side) switch
            {
                MapDiamond.TopLeft => TopLeftPool,
                MapDiamond.TopRight => TopRightPool,
                MapDiamond.BottomLeft => BottomLeftPool,
                MapDiamond.BottomRight => BottomRightPool,
                "TOP" => TopPool,
                "BOT" => BotPool,
                "RANDOM" => MapDiamond.Quadrants,
                _ => null,
            };

    public static string Resolve(string side, Random random)
    {
        var normalized = NormalizeSide(side);
        return normalized == "RANDOM" ? RandomSides[random.Next(RandomSides.Length)] : normalized;
    }
}
