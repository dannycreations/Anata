namespace Anata.Csv;

internal abstract record CsvAttackStep;

internal sealed record CsvDropStep(CsvDropAction Action) : CsvAttackStep;

internal sealed record CsvWaitStep(CsvWaitAction Wait) : CsvAttackStep;

internal sealed record CsvRecalcStep : CsvAttackStep;

internal sealed record CsvSideRow(int TownHallWeight, string? ForcedSide);

internal sealed record CsvAttackScript(
    IReadOnlyDictionary<string, CsvDropPoint> Points,
    IReadOnlyList<CsvAttackStep> Steps,
    IReadOnlyDictionary<string, int> Train,
    IReadOnlyList<CsvSideRow> SidePlan,
    bool NeedsTownHallForSide,
    bool NeedsTownHallForPoints,
    bool NeedsWall
)
{
    public bool NeedsTownHall => NeedsTownHallForSide || NeedsTownHallForPoints;

    public static readonly CsvAttackScript Empty = new(
        new Dictionary<string, CsvDropPoint>(),
        [],
        new Dictionary<string, int>(),
        [],
        false,
        false,
        false
    );
}
