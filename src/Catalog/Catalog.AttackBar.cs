using Anata.Core;
using Anata.Csv;

namespace Anata.Catalog;

internal enum TroopKind
{
    Troop,
    Hero,
    Spell,
    Siege,
    Castle,
}

internal sealed record AttackBarDetector(string TroopKey, string TemplateKey, TroopKind Kind)
{
    public bool FixedQuantity => Kind is TroopKind.Hero or TroopKind.Siege or TroopKind.Castle;

    public readonly TemplateSpec[] TemplateSpecs = [new(TemplateKey)];
}

internal static class AttackBarCatalog
{
    private static readonly string[] TroopKeys =
    [
        "Barb",
        "Arch",
        "Giant",
        "Goblin",
        "WallB",
        "Ball",
        "Wiz",
        "Heal",
        "Drag",
        "PEKKA",
        "BabyD",
        "Miner",
        "EDrag",
        "Yeti",
        "RDrag",
        "ETitan",
        "RootR",
        "Thrower",
        "MeteorG",
        "Mini",
        "Hogs",
        "Valk",
        "Golem",
        "Witch",
        "LavaH",
        "Bowler",
        "IceG",
        "Hunter",
        "AppWarden",
        "Druid",
        "Furnace",
        "RuinW",
        "SBarb",
        "SArch",
        "SGoblin",
        "SWallB",
        "SGiant",
        "RBall",
        "SWiz",
        "SDrag",
        "InfernoD",
        "SMini",
        "SValk",
        "SWitch",
        "IceH",
        "SBowler",
        "SMiner",
        "SYeti",
        "SHogs",
        "Debt",
        "ERider",
        "GGiant",
        "KANE",
        "YEET",
        "Disarmer",
        "YetiU",
        "BKicker",
        "GThrower",
        "MOMMA",
        "BroomW",
        "MECHA",
        "BashB",
        "FYeti",
        "IceMini",
        "IceWiz",
        "PartyWiz",
        "COOKIE",
        "FireC",
        "RamR",
        "RoyalG",
        "PBarb",
        "Barcher",
        "HogWiz",
        "Lavaloon",
        "TThrower",
        "WitchG",
        "GiantS",
        "SkBarrel",
        "ADrag",
        "GDrag",
        "BarchSquad",
        "GiWiSquad",
        "WallBSquad",
        "MiniSquad",
        "BallSquad",
        "GoWiSquad",
        "HogSquad",
        "MinerSquad",
        "HealSquad",
        "PTSquad",
        "DragSquad",
        "BabyDSquad",
    ];

    private static readonly string[] SpellKeys =
    [
        "LSpell",
        "HSpell",
        "RSpell",
        "JSpell",
        "FSpell",
        "CSpell",
        "ISpell",
        "ReSpell",
        "RvSpell",
        "TSpell",
        "HeSpell",
        "PSpell",
        "ESpell",
        "HaSpell",
        "SkSpell",
        "BtSpell",
        "OgSpell",
        "IBSpell",
        "ASpell",
    ];

    private static readonly string[] SiegeKeys =
    [
        "WallW",
        "BattleB",
        "StoneS",
        "SiegeB",
        "LogL",
        "FlameF",
        "BattleD",
        "TroopL",
        "SkyW",
    ];

    private static readonly AttackBarDetector[] Detectors =
    [
        .. TroopKeys.Select(key => new AttackBarDetector(
            key,
            ScreenCatalog.AttackBarTemplateKey(key),
            TroopKind.Troop
        )),
        .. SpellKeys.Select(key => new AttackBarDetector(
            key,
            ScreenCatalog.AttackBarTemplateKey(key),
            TroopKind.Spell
        )),
        new("Castle", ScreenCatalog.AttackBarTemplateKey("Castle"), TroopKind.Castle),
        .. SiegeKeys.Select(key => new AttackBarDetector(
            key,
            ScreenCatalog.AttackBarTemplateKey(key),
            TroopKind.Siege
        )),
        .. CsvHeroDeployment.Names.Select(key => new AttackBarDetector(
            key,
            ScreenCatalog.AttackBarTemplateKey(key),
            TroopKind.Hero
        )),
    ];

    public static readonly TemplateSpec[] Specs =
    [
        .. Detectors.Select(detector => detector.TemplateSpecs[0]),
        ScreenCatalog.AttackBarAmountMarkerSpecs[0],
    ];

    private static readonly Dictionary<string, AttackBarDetector> DetectorByTroopKey =
        Detectors.ToDictionary(detector => detector.TroopKey, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, AttackBarDetector> DetectorByTemplateKey =
        Detectors.ToDictionary(detector => detector.TemplateKey, StringComparer.OrdinalIgnoreCase);

    public static AttackBarDetector? Lookup(string troopKey) =>
        DetectorByTroopKey.GetValueOrDefault(troopKey);

    public static AttackBarDetector? LookupByTemplate(string templateKey) =>
        DetectorByTemplateKey.GetValueOrDefault(templateKey);

    public static (string TroopKey, bool IsTrainable)? ResolveCsvTroop(string name) =>
        Lookup(name) is { } entry
            ? (entry.TroopKey, entry.Kind is TroopKind.Troop or TroopKind.Spell or TroopKind.Siege)
            : null;
}
