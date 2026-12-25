namespace Anata.Csv;

internal enum CsvBuildingTarget
{
    None,

    TownHall,

    ExternalWall,

    InternalWall,
}

internal sealed record CsvDropPoint(
    string Side,
    int Count,
    int Offset,
    string Direction,
    int? RandomX,
    int? RandomY,
    CsvBuildingTarget BuildingTarget = CsvBuildingTarget.None,
    int RowNumber = 0
);

internal readonly record struct CsvRange(int Min, int Max, bool Parsed)
{
    public int Pick(Random random) => Parsed && Min < Max ? random.Next(Min, Max + 1) : Min;
}

internal sealed record CsvDropAction(
    IReadOnlyList<string> Vectors,
    IReadOnlyList<int> Indexes,
    CsvRange Quantity,
    string Troop,
    CsvRange TapDelay,
    CsvRange IndexChangeDelay,
    CsvRange SleepAfter
)
{
    internal static CsvDropAction Create(
        string pointLabel,
        string indexRange,
        string quantityRange,
        string troop,
        string tapDelayRange,
        string indexChangeDelayRange,
        string sleepAfterRange
    ) =>
        new(
            CsvAttackParser.SplitVectors(pointLabel),
            CsvAttackParser.ParseIndexes(indexRange),
            CsvAttackParser.TryParseRange(quantityRange, out var quantityMin, out var quantityMax)
                ? new CsvRange(quantityMin, quantityMax, true)
                : new CsvRange(1, 1, false),
            troop,
            DelayRange(tapDelayRange),
            DelayRange(indexChangeDelayRange),
            DelayRange(sleepAfterRange)
        );

    private static CsvRange DelayRange(string value) =>
        CsvAttackParser.TryParseDelayRange(value, out var min, out var max)
            ? new CsvRange(min, max, true)
            : new CsvRange(0, 0, false);
}

internal sealed record CsvWaitBreakConditions(
    bool BreakImmediately,
    bool BreakOnTownHall,
    bool BreakOnSiege,
    bool BreakOnTownHallAndSiege,
    bool BreakOnFiftyPercent,
    bool BreakOnQueenAndKingActivation,
    int HeroActivationMask
)
{
    public static readonly CsvWaitBreakConditions None = new(
        false,
        false,
        false,
        false,
        false,
        false,
        0
    );

    public CsvWaitBreakConditions Resolve(CsvHeroDeployment heroes, bool hasDroppedSiege)
    {
        var breakOnTownHall = BreakOnTownHall;
        var breakOnSiege = BreakOnSiege;
        var breakOnTownHallAndSiege = BreakOnTownHallAndSiege;
        if ((breakOnSiege || breakOnTownHallAndSiege) && !hasDroppedSiege)
        {
            breakOnTownHall |= breakOnTownHallAndSiege;
            breakOnSiege = false;
            breakOnTownHallAndSiege = false;
        }

        var effectiveMask = 0;
        for (var index = 0; index < CsvHeroDeployment.Names.Length; index++)
        {
            var bit = 1 << index;
            if ((HeroActivationMask & bit) != 0 && heroes.IsPowerCheckPending(index))
            {
                effectiveMask |= bit;
            }
        }

        var combined = false;
        if (BreakOnQueenAndKingActivation)
        {
            var queenPending = heroes.IsPowerCheckPending(CsvHeroDeployment.QueenIndex);
            var kingPending = heroes.IsPowerCheckPending(CsvHeroDeployment.KingIndex);
            combined = queenPending && kingPending;
            if (queenPending && !combined)
            {
                effectiveMask |= 1 << CsvHeroDeployment.QueenIndex;
            }
            if (kingPending && !combined)
            {
                effectiveMask |= 1 << CsvHeroDeployment.KingIndex;
            }
        }

        return this with
        {
            BreakImmediately =
                BreakImmediately
                && !combined
                && effectiveMask == 0
                && !breakOnSiege
                && !breakOnTownHallAndSiege,
            BreakOnTownHall = breakOnTownHall,
            BreakOnSiege = breakOnSiege,
            BreakOnTownHallAndSiege = breakOnTownHallAndSiege,
            BreakOnQueenAndKingActivation = combined,
            HeroActivationMask = effectiveMask,
        };
    }

    public bool IsActivationTriggered(CsvHeroDeployment heroes)
    {
        if (
            BreakOnQueenAndKingActivation
            && !heroes.IsPowerCheckPending(CsvHeroDeployment.QueenIndex)
            && !heroes.IsPowerCheckPending(CsvHeroDeployment.KingIndex)
        )
        {
            return true;
        }

        for (var index = 0; index < CsvHeroDeployment.Names.Length; index++)
        {
            if ((HeroActivationMask & (1 << index)) != 0 && !heroes.IsPowerCheckPending(index))
            {
                return true;
            }
        }
        return false;
    }

    public override string ToString()
    {
        List<string> active = [];
        if (BreakImmediately)
        {
            active.Add("Immediate");
        }
        if (BreakOnTownHall)
        {
            active.Add("TH");
        }
        if (BreakOnSiege)
        {
            active.Add("Siege");
        }
        if (BreakOnTownHallAndSiege)
        {
            active.Add("TH+Siege");
        }
        if (BreakOnFiftyPercent)
        {
            active.Add("50%");
        }
        if (BreakOnQueenAndKingActivation)
        {
            active.Add("AQ+BK");
        }
        for (var i = 0; i < CsvHeroDeployment.Names.Length; i++)
        {
            if ((HeroActivationMask & (1 << i)) != 0)
            {
                active.Add(CsvHeroDeployment.Names[i]);
            }
        }

        return active.Count > 0 ? string.Join(", ", active) : "None";
    }
}

internal sealed record CsvWaitAction(int MinMs, int MaxMs, CsvWaitBreakConditions Breaks);
