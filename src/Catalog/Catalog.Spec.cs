using System.Drawing;
using Anata.Core;

namespace Anata.Catalog;

internal sealed record BattleOptionSpec(
    PixelPoint[] ThumbPoints,
    PixelPoint[] GoldPoints,
    PixelPoint[] WhitePoints,
    Rectangle[] TileRegions,
    int FullRowY
);

internal sealed record BBScenerySpec(
    TemplateSpec Template,
    Point Top,
    Point Right,
    Point Bottom,
    Point Left
);

internal sealed record BBSlotSpec(string TroopKey, int Quantity, Point SelectPoint, int SlotIndex);

internal static partial class ScreenCatalog
{
    private const string AttackBarTemplatePrefix = "Bar_";

    public const string AttackBarAmountMarkerTemplateKey = "Bar_AmountX";

    public static string AttackBarTemplateKey(string troopKey) =>
        $"{AttackBarTemplatePrefix}{troopKey}";

    public static readonly TemplateSpec[] AttackBarAmountMarkerSpecs =
    [
        new(AttackBarAmountMarkerTemplateKey),
    ];

    public const string TownHallTemplatePrefix = "TownHall";

    public const string WallTemplatePrefix = "Wall";

    public const string ElixirCollectorFillTemplatePrefix = "ElixirCollectorFill";

    public const string ElixirCollectorLevelTemplatePrefix = "ElixirCollectorLvl";

    private const string BBTroopTemplatePrefix = "BbTroop_";

    public static string BBTroopTemplateKey(string troopKey) =>
        $"{BBTroopTemplatePrefix}{troopKey}";

    public static readonly BBScenerySpec BBCaveS1 = new(
        Template: new("BBCaveS1"),
        Top: new(457, 144),
        Right: new(825, 416),
        Bottom: new(444, 691),
        Left: new(93, 417)
    );

    public static readonly BBScenerySpec BBCaveS2 = new(
        Template: new("BBCaveS2"),
        Top: new(477, 80),
        Right: new(848, 351),
        Bottom: new(474, 634),
        Left: new(116, 351)
    );

    public static readonly BBScenerySpec BBForestS1 = new(
        Template: new("BBForestS1"),
        Top: new(427, 136),
        Right: new(791, 402),
        Bottom: new(427, 669),
        Left: new(76, 403)
    );

    public static readonly BBScenerySpec BBForestS2 = new(
        Template: new("BBForestS2"),
        Top: new(466, 132),
        Right: new(825, 396),
        Bottom: new(464, 661),
        Left: new(114, 397)
    );

    public static readonly BBScenerySpec[] BBSceneries =
    [
        BBCaveS1,
        BBCaveS2,
        BBForestS1,
        BBForestS2,
    ];

    private static readonly TemplateSpec[] BBStage1ScenerySpecs =
    [
        BBCaveS1.Template,
        BBForestS1.Template,
    ];

    private static readonly TemplateSpec[] BBStage2ScenerySpecs =
    [
        BBCaveS2.Template,
        BBForestS2.Template,
    ];

    public static readonly TemplateSpec[] BBScenerySpecs =
    [
        .. BBSceneries.Select(scenery => scenery.Template),
    ];

    public static TemplateSpec[] BBScenerySpecsForStage(bool isSecondStage) =>
        isSecondStage ? BBStage2ScenerySpecs : BBStage1ScenerySpecs;

    public static readonly TemplateSpec[] BBMachineSpecs =
    [
        new("BbMachine_BattleMachine"),
        new("BbMachine_BattleCopter"),
        new("BbMachine_BMDead"),
        new("BbMachine_BCDead"),
    ];

    public static readonly TemplateSpec[] BBMachineAbilitySpecs =
    [
        new("BbMachineAbility_BattleMachine"),
        new("BbMachineWait_BattleMachine"),
    ];

    public static readonly TemplateSpec[] BBCopterAbilitySpecs =
    [
        new("BbMachineAbility_BattleCopter"),
        new("BbMachineWait_BattleCopter"),
    ];

    public static readonly TemplateSpec[] BBBomberAbilitySpecs = [new("BbBomberAbility")];

    public static readonly TemplateSpec[] BBElixirCartSpecs =
    [
        new("BBElixirCartBattle"),
        new("BBElixirCartElixir"),
    ];

    public static readonly VisionSpec BBElixirCartWindow = new(
        Pixels:
        [
            new([
                new PixelPoint(545, 150, 0x8F8583, 10),
                new PixelPoint(102, 545, 0x9A9FA2, 10),
                new PixelPoint(575, 526, 0x8E5301, 10),
            ]),
        ],
        Click: new(new Rectangle(738, 137, 27, 27))
    );

    public static readonly VisionSpec BBElixirCartCollectButton = new(
        Pixels:
        [
            new([
                new PixelPoint(651, 520, 0x8C5101, 8),
                new PixelPoint(662, 537, 0xBEEA8C, 8),
                new PixelPoint(656, 563, 0x8BD33A, 8),
            ]),
        ],
        Click: new(new Rectangle(599, 530, 111, 39))
    );

    public static readonly VisionSpec BBElixirCartCollectButtonUnavailable = new(
        Pixels:
        [
            new([
                new PixelPoint(657, 516, 0x844800, 18),
                new PixelPoint(661, 534, 0xD3D3D3, 13),
                new PixelPoint(669, 563, 0xACACAC, 8),
            ]),
        ]
    );

    public static readonly VisionSpec VillageHasDarkElixir = new(
        Pixels: [new([new PixelPoint(828, 96, 0x4F3C57, 15)])]
    );

    public static readonly VisionSpec BattleButton = new(
        Pixels:
        [
            new([
                new PixelPoint(17, 629, 0xFCDB42, 15),
                new PixelPoint(107, 629, 0xFBCD0D, 15),
                new PixelPoint(17, 717, 0xFFA30D, 15),
                new PixelPoint(108, 717, 0xFBAD11, 15),
            ]),
        ],
        Click: new(new Rectangle(16, 628, 94, 91))
    );

    public static readonly VisionSpec FindMatchButton = new(
        Pixels:
        [
            new([
                new PixelPoint(40, 464, 0xFFE977, 15),
                new PixelPoint(253, 464, 0xFFFA9A, 15),
                new PixelPoint(41, 525, 0xFFC336, 15),
                new PixelPoint(252, 525, 0xFFC837, 15),
            ]),
        ],
        Click: new(new Rectangle(40, 464, 214, 63))
    );
    public static readonly VisionSpec FindMatchButtonUnavailable = new(
        Pixels:
        [
            new([
                new PixelPoint(41, 465, 0xB9B9B9, 15),
                new PixelPoint(252, 464, 0xB5B5B5, 15),
                new PixelPoint(41, 524, 0xA9A9A9, 15),
                new PixelPoint(252, 524, 0xABABAB, 15),
            ]),
        ]
    );

    public static readonly VisionSpec BBFindNowButton = new(
        Pixels:
        [
            new([
                new PixelPoint(566, 419, 0x8AD539, 15),
                new PixelPoint(734, 419, 0x8AD53A, 15),
                new PixelPoint(566, 472, 0x8BD43A, 15),
                new PixelPoint(734, 472, 0x8BD43A, 15),
            ]),
        ],
        Click: new(new Rectangle(566, 419, 169, 54))
    );
    public static readonly VisionSpec BBFindNowButtonUnavailable = new(
        Pixels:
        [
            new([
                new PixelPoint(566, 419, 0xA3A3A3, 15),
                new PixelPoint(566, 472, 0xA3A3A3, 15),
                new PixelPoint(734, 472, 0xA0A0A0, 15),
            ]),
        ]
    );

    public static readonly VisionSpec ArmyAttackButton = new(
        Pixels:
        [
            new([
                new PixelPoint(660, 523, 0xBFEC8C, 15),
                new PixelPoint(795, 523, 0xAAE56A, 15),
                new PixelPoint(659, 548, 0x6A9D32, 15),
                new PixelPoint(796, 548, 0x70A634, 15),
            ]),
        ],
        Click: new(new Rectangle(659, 524, 138, 26))
    );

    public static readonly VisionSpec NextButton = new(
        Pixels:
        [
            new([
                new PixelPoint(700, 580, 0xF57626, 15),
                new PixelPoint(760, 580, 0xF57626, 15),
                new PixelPoint(820, 580, 0xF57626, 15),
                new PixelPoint(700, 595, 0xF57626, 15),
                new PixelPoint(720, 596, 0xF57626, 15),
                new PixelPoint(760, 600, 0xF57626, 15),
                new PixelPoint(820, 600, 0xF57626, 15),
            ]),
        ],
        Click: new(new Rectangle(702, 546, 146, 62))
    );

    public static readonly VisionSpec SearchingForOpponents = new(
        Pixels:
        [
            new([
                new PixelRectangle(266, 388, 65, 9, 0xFFF5AE, 12),
                new PixelRectangle(495, 388, 66, 9, 0xFFF5AE, 12),
            ]),
        ]
    );

    public static readonly VisionSpec UnableToAttackVillage = new(
        Pixels:
        [
            new([
                new PixelPoint(239, 386, 0xFEC2C1, 10),
                new PixelPoint(248, 396, 0xBF9E9C, 10),
                new PixelPoint(607, 387, 0xE3B8B6, 32),
                new PixelPoint(615, 397, 0x383030, 10),
                new PixelPoint(618, 394, 0x3E3736, 12),
                new PixelPoint(620, 397, 0x6E5E5D, 26),
            ]),
        ]
    );

    public static readonly VisionSpec EndBattleButton = new(
        Pixels:
        [
            new([
                new PixelPoint(18, 582, 0xF80F17, 15),
                new PixelPoint(116, 581, 0xF80D18, 15),
                new PixelPoint(18, 609, 0xB20D0D, 15),
                new PixelPoint(119, 611, 0x650D0D, 15),
            ]),
        ],
        Click: new(new Rectangle(18, 583, 100, 27))
    );

    public static readonly VisionSpec BBEndBattleButton = new(
        Pixels:
        [
            new([
                new PixelPoint(18, 556, 0xF60D15, 15),
                new PixelPoint(117, 556, 0xF60D15, 15),
                new PixelPoint(18, 582, 0xC30D0E, 15),
                new PixelPoint(117, 582, 0xD20D0E, 15),
            ]),
        ],
        Click: new(new Rectangle(18, 556, 100, 27))
    );

    public static readonly VisionSpec EndBattleOkayButton = new(
        Pixels:
        [
            new([
                new PixelPoint(452, 412, 0xCCF16E, 15),
                new PixelPoint(615, 410, 0xE8FDB3, 15),
                new PixelPoint(451, 475, 0x71B51F, 15),
                new PixelPoint(616, 475, 0x67A81D, 15),
            ]),
        ],
        Click: new(new Rectangle(452, 412, 163, 63))
    );

    public static readonly VisionSpec EndBattlePopup = new(
        Pixels:
        [
            new([
                new PixelPoint(430, 210, 0xFEF18F, 20),
                new PixelPoint(430, 252, 0xE4B326, 10),
                new PixelPoint(430, 268, 0xD8B11E, 10),
                new PixelPoint(430, 271, 0x883200, 12),
            ]),
        ],
        Click: new(new Rectangle(364, 567, 133, 51))
    );

    public static readonly VisionSpec BBEndBattlePopup = new(
        Pixels:
        [
            new([
                new PixelPoint(235, 392, 0xB8BCC8, 31),
                new PixelPoint(238, 400, 0x9DA4B2, 10),
                new PixelPoint(548, 392, 0x919EB6, 10),
                new PixelPoint(553, 400, 0x9DAAC0, 32),
                new PixelPoint(432, 548, 0xBFEA8E, 32),
            ]),
        ],
        Click: new(new Rectangle(365, 547, 130, 48))
    );

    public static readonly VisionSpec BattleOptionsPopup = new(
        Pixels:
        [
            new([
                new PixelPoint(280, 155, 0x9A2C2B, 20),
                new PixelPoint(585, 155, 0x922929, 20),
                new PixelPoint(425, 152, 0xFFFFCC, 10),
            ]),
        ]
    );

    public static readonly VisionSpec BattleOptionsFinalPopup = new(
        Pixels:
        [
            new([
                new PixelPoint(312, 228, 0x952929, 20),
                new PixelPoint(552, 228, 0x952929, 20),
                new PixelPoint(424, 228, 0xFFFFCC, 10),
            ]),
        ]
    );

    public const int BattleOptionTileCount = 3;

    public const int BattleOptionFullRgb = 0xC53E3E;

    public const int BattleOptionColorTolerance = 20;

    private static readonly int[] BattleOptionThumbMarkerX = [264, 494, 724];
    public static readonly int[] BattleOptionTileMarkerX = [161, 394, 625];
    internal static readonly BattleOptionSpec BattleOptionsMidBattle = new(
        ThumbPoints: BattleOptionPointsAt(BattleOptionThumbMarkerX, 275, 0xEAAB78, 30),
        GoldPoints: BattleOptionPointsAt(BattleOptionTileMarkerX, 238, 0xFDF6A2, 20),
        WhitePoints: BattleOptionPointsAt(BattleOptionTileMarkerX, 238, 0xD5E6F2, 40),
        TileRegions:
        [
            new Rectangle(180, 335, 31, 31),
            new Rectangle(415, 335, 31, 31),
            new Rectangle(650, 335, 26, 31),
        ],
        FullRowY: 260
    );
    internal static readonly BattleOptionSpec BattleOptionsFinal = new(
        ThumbPoints: BattleOptionPointsAt(BattleOptionThumbMarkerX, 290, 0xE19D69, 30),
        GoldPoints: BattleOptionPointsAt(BattleOptionTileMarkerX, 260, 0xFDF6A2, 20),
        WhitePoints: BattleOptionPointsAt(BattleOptionTileMarkerX, 260, 0xD5E6F2, 40),
        TileRegions:
        [
            new Rectangle(180, 340, 36, 61),
            new Rectangle(415, 340, 31, 61),
            new Rectangle(650, 340, 26, 61),
        ],
        FullRowY: 282
    );

    private static PixelPoint[] BattleOptionPointsAt(int[] xs, int y, int rgb, int tolerance) =>
        [.. xs.Select(x => new PixelPoint(x, y, rgb, tolerance))];

    public static readonly VisionSpec BattleSpeedButton = new(
        Pixels:
        [
            // Home Village
            new([
                new PixelPoint(810, 490, 0xD7DEC3, 15),
                new PixelPoint(816, 506, 0x778664, 15),
                new PixelPoint(819, 493, 0xEDF3DE, 15),
                new PixelPoint(833, 493, 0xCDD5B7, 15),
                new PixelPoint(819, 506, 0xF8FBF2, 15),
                new PixelPoint(833, 506, 0x606D4F, 15),
            ]),
            // Builder Base
            new([
                new PixelPoint(810, 490, 0xDBE1C7, 15),
                new PixelPoint(816, 506, 0x7C8B69, 15),
                new PixelPoint(819, 493, 0xF0F5E2, 15),
                new PixelPoint(833, 493, 0xCBD3B6, 15),
                new PixelPoint(819, 506, 0xFAFDF7, 15),
                new PixelPoint(833, 506, 0x5A664A, 15),
            ]),
        ],
        Click: new(new Rectangle(798, 476, 47, 49), AppConstants.DelayMs)
    );

    public static readonly VisionSpec BattleStar1 = new(
        Pixels: [new([new PixelPoint(714, 598, 0xCED8E4, 20)])]
    );
    public static readonly VisionSpec BattleStar2 = new(
        Pixels: [new([new PixelPoint(739, 598, 0xC3CEDF, 20)])]
    );
    public static readonly VisionSpec BattleHasDarkElixir = new(
        Pixels: [new([new PixelPoint(33, 143, 0x2D2228, 10)])]
    );

    public static readonly VisionSpec EndBattleStar1 = new(
        Pixels: [new([new PixelPoint(325, 180, 0xD9E0EA, 25)])]
    );
    public static readonly VisionSpec EndBattleStar2 = new(
        Pixels: [new([new PixelPoint(398, 180, 0xD3DCE9, 25)])]
    );
    public static readonly VisionSpec EndBattleStar3 = new(
        Pixels: [new([new PixelPoint(534, 180, 0xD9E0EA, 25)])]
    );
    public static readonly VisionSpec EndBattleHasDarkElixir = new(
        Pixels: [new([new PixelPoint(478, 426, 0x312133, 20)])]
    );
    public static readonly VisionSpec EndBattleBonusHasDarkElixir = new(
        Pixels: [new([new PixelPoint(762, 433, 0x5C4866, 20)])]
    );

    private static readonly (int Y, int Offset, int Green, int Tolerance)[] HeroHealthChecks =
    [
        (629, 10, 0xD5, 15),
        (629, 5, 0xD5, 15),
        (628, 8, 0xD5, 15),
        (627, 10, 0xD5, 15),
        (626, 2, 0xD5, 15),
        (627, 10, 0xFF, 15),
    ];

    public static readonly BBSlotSpec BBMachineSlot = new("BattleMachine", 1, new(53, 680), 0);

    public static readonly VisionSpec BBMachineDead = new(
        Pixels: [new([new PixelRectangle(24, 639, 5, 1, 0xACACAC, 16, 4)])]
    );

    public static readonly VisionSpec BBMachineDeployed = new(
        Pixels:
        [
            new([new PixelPoint(25, 612, 0x67E6FF, 10)]),
            new([new PixelPoint(25, 612, 0xFF7FFF, 10)]),
            BBMachineDead.Pixels![0],
        ]
    );

    private const int BBAbilityTroopGreyRgb = 0x707070;

    private const int BBAbilityUsedRgb = 0x212121;

    private const int BBAbilityHealthRgb = 0x4E5A3D;

    private const int BBAbilityColorTolerance = 10;

    public static (int Rgb, int Tolerance) BBBannerRemainingGreyColor => (0x7B7B7B, 10);

    public static (int Rgb, int Tolerance) BBBannerDeployedVioletColor => (0xCA49FF, 30);

    public static (int Rgb, int Tolerance) BBBannerDeployedDarkColor => (0x232323, 10);

    public static (int Rgb, int Tolerance) BBBannerVioletColor => (0xCA4AFF, 30);

    public static (int Rgb, int Tolerance) BBBannerVioletDarkColor => (0x12244B, 30);

    public static (int Rgb, int Tolerance) BBBannerVioletLightColor => (0xD77AFF, 30);

    public static (int Rgb, int Tolerance) BBBannerVioletDarkAltColor => (0x15274A, 30);

    public static (int Rgb, int Tolerance) BBBannerBlueRemainingColor => (0x4482FE, 30);

    public static (int Rgb, int Tolerance) BBBannerBlueColor => (0x3E7BFF, 30);

    public static readonly VisionSpec HomeVillageScreen = new(
        Pixels:
        [
            new([new PixelPoint(831, 63, 0xED27FF, 15), new PixelPoint(837, 75, 0x832293, 15)]),
            new([new PixelPoint(768, 585, 0xFFB755, 15), new PixelPoint(780, 596, 0xD58B75, 15)]),
        ]
    );
    public static readonly VisionSpec BuilderBaseScreen = new(
        Pixels:
        [
            new([new PixelPoint(833, 60, 0xB33AFF, 15), new PixelPoint(833, 74, 0x6B26DF, 15)]),
            new([new PixelPoint(768, 580, 0x6E98C0, 15), new PixelPoint(781, 598, 0xDA7A4B, 15)]),
        ]
    );
    public static readonly VisionSpec MainScreen = new(
        Pixels: [.. HomeVillageScreen.Pixels!, .. BuilderBaseScreen.Pixels!]
    );

    public static readonly VisionSpec BBBattleScreen = new(
        Pixels:
        [
            new([new PixelPoint(381, 14, 0xE8C5C2, 26), new PixelPoint(468, 14, 0xF3CDCB, 10)]),
            new([new PixelPoint(389, 14, 0xEAC4C6, 24), new PixelPoint(462, 14, 0xF3CCCD, 10)]),
        ]
    );

    public static readonly VisionSpec BBSecondStage = new(
        Pixels:
        [
            new([
                new PixelPoint(712, 595, 0xFFE76F, 8),
                new PixelPoint(739, 595, 0xFFD55B, 10),
                new PixelPoint(766, 595, 0xF6AE3C, 8),
            ]),
            new([
                new PixelPoint(783, 591, 0xE7E8E7, 28),
                new PixelPoint(788, 605, 0x898E8D, 10),
                new PixelPoint(825, 590, 0x5D6361, 10),
                new PixelPoint(839, 605, 0xC0C1C2, 10),
            ]),
        ]
    );

    private static readonly Rectangle HomeVillageBoatRoi = new(60, 430, 330, 200);
    public static readonly VisionSpec HomeVillageBoat = new(
        Templates:
        [
            new("BoatDS", HomeVillageBoatRoi),
            new("BoatEG", HomeVillageBoatRoi),
            new("BoatJU", HomeVillageBoatRoi),
            new("BoatPG", HomeVillageBoatRoi),
            new("BoatPX", HomeVillageBoatRoi),
            new("BoatRS", HomeVillageBoatRoi),
            new("BoatSD", HomeVillageBoatRoi),
        ]
    );

    public static readonly VisionSpec BuilderBaseBoat = new(
        Templates: [new("BoatBB", new(480, 40, 230, 210))]
    );

    public static readonly VisionSpec ErrorDialog = new(
        Pixels:
        [
            new([
                new PixelRectangle(230, 292, 391, 16, 0x424242, 10, 4500),
                new PixelRectangle(170, 408, 171, 18, 0x80CBC4, 40, 40),
            ]),
        ]
    );

    public static readonly VisionSpec NetworkConnection = new(
        Pixels:
        [
            new([new PixelPoint(423, 346, 0x9A4E00, 10), new PixelPoint(433, 352, 0x150B00, 19)]),
            new([new PixelPoint(420, 329, 0xFF8800, 10), new PixelPoint(438, 335, 0x2F1800, 31)]),
            new([new PixelPoint(417, 311, 0xF27900, 18), new PixelPoint(441, 317, 0x2C1600, 28)]),
        ]
    );

    public static readonly VisionSpec GemWindow = new(
        Pixels:
        [
            new([
                new PixelPoint(608, 241, 0xFF7880, 15),
                new PixelPoint(640, 241, 0xFF8188, 15),
                new PixelPoint(605, 278, 0xD7363D, 15),
                new PixelPoint(643, 278, 0xD6343A, 15),
            ]),
            new([
                new PixelPoint(462, 428, 0xA6DA4D, 15),
                new PixelPoint(466, 434, 0xE3FB87, 15),
                new PixelPoint(472, 445, 0xD6FB76, 15),
            ]),
        ],
        Click: new(new Rectangle(605, 241, 39, 39))
    );

    public static readonly VisionSpec ChatWindow = new(
        Pixels:
        [
            new([
                new PixelPoint(355, 100, 0x413B38, 10),
                new PixelPoint(355, 300, 0x413B38, 10),
                new PixelPoint(355, 600, 0x413B38, 10),
            ]),
            new([
                new PixelPoint(528, 300, 0x413B38, 10),
                new PixelPoint(528, 600, 0x413B38, 10),
                new PixelPoint(531, 300, 0x504B4B, 10),
            ]),
        ],
        Click: new(new Rectangle(620, 16, 2, 64))
    );

    public static readonly VisionSpec LiveReplayScreen = new(
        Pixels:
        [
            new([
                new PixelPoint(710, 610, 0xFA5250, 10),
                new PixelPoint(720, 623, 0xFF5151, 10),
                new PixelPoint(833, 613, 0xF6514D, 13),
                new PixelPoint(840, 624, 0xFA504F, 10),
            ]),
        ]
    );

    public static readonly VisionSpec LiveReplayEndScreen = new(
        Pixels:
        [
            new([
                new PixelPoint(48, 645, 0xFFD5A6, 15),
                new PixelPoint(56, 658, 0x7CD9F0, 10),
                new PixelPoint(69, 667, 0xC35C5B, 32),
                new PixelPoint(69, 690, 0xFEFEFD, 10),
            ]),
        ],
        Click: new(new Rectangle(18, 627, 90, 90))
    );

    public static readonly VisionSpec WelcomeBackWindow = new(
        Pixels:
        [
            new([
                new PixelPoint(200, 170, 0xAF3322, 20),
                new PixelPoint(650, 170, 0xAF3322, 20),
                new PixelPoint(405, 525, 0xDCF583, 15),
                new PixelPoint(405, 545, 0x84CD2C, 15),
            ]),
        ],
        Click: new(new Rectangle(390, 520, 101, 40))
    );

    public static readonly VisionSpec ItemsDeliveredWindow = new(
        Pixels:
        [
            new([
                new PixelPoint(430, 220, 0xFFFFFF, 8),
                new PixelPoint(400, 480, 0x4B88F2, 12),
                new PixelPoint(430, 480, 0x4B88F2, 12),
                new PixelPoint(460, 480, 0x4B88F2, 12),
            ]),
        ],
        Click: new(new Rectangle(385, 461, 91, 36))
    );

    public static readonly VisionSpec OffersWindow = new(
        Pixels:
        [
            new([
                new PixelRectangle(108, 153, 25, 5, 0x5C524F, 15, 100),
                new PixelRectangle(725, 570, 25, 5, 0x5E5451, 15, 100),
            ]),
        ],
        Click: new(new Rectangle(363, 517, 134, 36))
    );

    public static readonly VisionSpec GoldPassWindow = new(
        Pixels:
        [
            new([
                new PixelPoint(56, 217, 0x48C962, 10),
                new PixelPoint(71, 229, 0xFFFFFF, 10),
                new PixelPoint(102, 238, 0x3EC559, 20),
                new PixelPoint(764, 519, 0xFFFFFF, 10),
                new PixelPoint(770, 530, 0xF7F7F7, 10),
            ]),
        ],
        Click: new(new Rectangle(776, 145, 25, 24))
    );

    public static readonly VisionSpec RaidWeekendWindow = new(
        Pixels:
        [
            new([
                new PixelPoint(68, 79, 0x1E2530, 15),
                new PixelPoint(62, 255, 0x4D4633, 15),
                new PixelPoint(711, 217, 0x573A2C, 15),
            ]),
        ],
        Click: new(new Rectangle(792, 84, 32, 29))
    );

    public static readonly VisionSpec LeagueOverviewWindow = new(
        Pixels:
        [
            new([
                new PixelPoint(48, 211, 0x0D0B0A, 17),
                new PixelPoint(51, 320, 0x65554F, 10),
                new PixelPoint(430, 214, 0xD6CFC3, 10),
                new PixelPoint(791, 200, 0xD51217, 22),
            ]),
        ],
        Click: new(new Rectangle(782, 180, 21, 23))
    );

    public static readonly VisionSpec StarBonusWindow = new(
        Pixels:
        [
            new([
                new PixelPoint(100, 200, 0x6B4A39, 18),
                new PixelPoint(430, 340, 0x6B4537, 18),
                new PixelPoint(430, 550, 0x8BD43A, 12),
            ]),
        ],
        Click: new(new Rectangle(353, 514, 155, 51))
    );

    public static readonly VisionSpec BBStarBonusWindow = new(
        Pixels:
        [
            new([
                new PixelPoint(211, 366, 0x2D50C2, 15),
                new PixelPoint(674, 274, 0x233498, 15),
                new PixelPoint(328, 508, 0x5BBAFF, 15),
            ]),
        ],
        Click: new(new Rectangle(366, 486, 129, 46))
    );

    public static readonly VisionSpec HoggyBankScreen = new(
        Pixels:
        [
            new([
                new PixelPoint(438, 155, 0xE16456, 16),
                new PixelPoint(285, 508, 0x564C49, 29),
                new PixelPoint(436, 456, 0x6F6265, 10),
                new PixelPoint(436, 476, 0x594B4F, 10),
                new PixelPoint(562, 562, 0x35242B, 10),
            ]),
        ],
        Click: new(new Rectangle(385, 338, 84, 80), 0)
    );

    public static readonly VisionSpec HoggyBankRewardScreen = new(
        Pixels:
        [
            new([
                new PixelPoint(438, 155, 0x572520, 15),
                new PixelPoint(285, 508, 0x292523, 16),
                new PixelPoint(436, 456, 0x2C2727, 10),
                new PixelPoint(436, 476, 0x241E20, 10),
                new PixelPoint(562, 562, 0x150E12, 10),
            ]),
        ],
        Click: new(new Rectangle(380, 567, 100, 37))
    );

    public static readonly VisionSpec SnackPackScreen = new(
        Pixels:
        [
            new([
                new PixelPoint(430, 300, 0xA82E08, 20),
                new PixelPoint(430, 360, 0x98260B, 25),
                new PixelPoint(485, 528, 0xA07A19, 20),
            ]),
        ],
        Click: new(new Rectangle(340, 288, 175, 140), 0)
    );

    public static readonly VisionSpec SnackPackRewardScreen = new(
        Pixels:
        [
            new([
                new PixelPoint(360, 520, 0xBFEA8E, 15),
                new PixelPoint(430, 525, 0xBDEA8C, 15),
                new PixelPoint(430, 550, 0x8BD43A, 12),
            ]),
        ],
        Click: new(new Rectangle(355, 518, 134, 39))
    );

    public static readonly VisionSpec TreasureChestScreen = new(
        Pixels:
        [
            new([
                new PixelPoint(280, 200, 0xC8712F, 18),
                new PixelPoint(350, 535, 0x281B0E, 12),
                new PixelPoint(470, 528, 0x2A1C10, 12),
                new PixelPoint(200, 650, 0x7A4D39, 18),
            ]),
        ],
        Click: new(new Rectangle(364, 337, 126, 96), 0)
    );

    public static readonly VisionSpec TreasureChestRewardScreen = new(
        Pixels:
        [
            new([
                new PixelPoint(430, 525, 0xE6A670, 15),
                new PixelPoint(430, 530, 0x8BD43B, 12),
                new PixelPoint(430, 545, 0xFFFFFF, 8),
                new PixelPoint(430, 560, 0x88D039, 12),
            ]),
        ],
        Click: new(new Rectangle(380, 532, 115, 32))
    );

    public static readonly VisionSpec ClashOfCardScreen = new(
        Pixels:
        [
            new([
                new PixelPoint(49, 249, 0x4F2A2D, 16),
                new PixelPoint(430, 34, 0x774526, 36),
                new PixelPoint(411, 74, 0x512915, 36),
                new PixelPoint(522, 709, 0xA77238, 36),
                new PixelPoint(513, 722, 0x130806, 13),
            ]),
        ],
        Click: new(new Rectangle(367, 268, 153, 177), 0)
    );

    public static readonly VisionSpec ClashOfCardRewardScreen = new(
        Pixels:
        [
            new([
                new PixelPoint(49, 249, 0x2B1718, 10),
                new PixelPoint(430, 34, 0x392C1E, 10),
                new PixelPoint(760, 37, 0x1D0A02, 10),
                new PixelPoint(522, 709, 0x54391C, 22),
                new PixelPoint(318, 721, 0x50351D, 10),
            ]),
        ],
        Click: new(new Rectangle(389, 528, 116, 33))
    );
}
