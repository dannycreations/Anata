using System.Diagnostics;

namespace Anata.Csv;

internal sealed class CsvHeroDeployment
{
    internal const int KingIndex = 0;

    internal const int QueenIndex = 1;

    internal const int PrinceIndex = 2;

    internal const int WardenIndex = 3;

    internal const int ChampionIndex = 4;

    internal const int DukeIndex = 5;

    private const int HeroAbilityCheckDelayMs = 4000;

    private enum HeroState : byte
    {
        NotDropped,
        PendingCheck,
        Checked,
    }

    public static readonly string[] Names =
    [
        "King",
        "Queen",
        "Prince",
        "Warden",
        "Champion",
        "Duke",
    ];

    public static readonly int[] CheckOrder =
    [
        QueenIndex,
        KingIndex,
        PrinceIndex,
        WardenIndex,
        ChampionIndex,
        DukeIndex,
    ];

    private readonly HeroState[] _states = new HeroState[Names.Length];
    private readonly long[] _dropTimestamps = new long[Names.Length];

    public static int IndexOf(string troopName)
    {
        for (var index = 0; index < Names.Length; index++)
        {
            if (string.Equals(troopName, Names[index], StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }

    public void MarkDropped(int heroIndex)
    {
        if (_states[heroIndex] == HeroState.NotDropped)
        {
            _states[heroIndex] = HeroState.PendingCheck;
        }

        _dropTimestamps[heroIndex] = Stopwatch.GetTimestamp();
    }

    public bool AnyDue(bool suppressWarden)
    {
        for (var index = 0; index < _states.Length; index++)
        {
            if (suppressWarden && index == WardenIndex)
            {
                continue;
            }

            if (NeedsCheck(index))
            {
                return true;
            }
        }

        return false;
    }

    public bool AnyPending(bool suppressWarden = false)
    {
        for (var index = 0; index < _states.Length; index++)
        {
            if (suppressWarden && index == WardenIndex)
            {
                continue;
            }

            if (_states[index] == HeroState.PendingCheck)
            {
                return true;
            }
        }

        return false;
    }

    public bool NeedsCheck(int heroIndex) =>
        _states[heroIndex] == HeroState.PendingCheck
        && Stopwatch.GetElapsedTime(_dropTimestamps[heroIndex]).TotalMilliseconds
            > HeroAbilityCheckDelayMs;

    public void ClearCheck(int heroIndex) => _states[heroIndex] = HeroState.Checked;

    public bool IsPowerCheckPending(int heroIndex) =>
        heroIndex >= 0
        && heroIndex < _states.Length
        && _states[heroIndex] == HeroState.PendingCheck;
}
