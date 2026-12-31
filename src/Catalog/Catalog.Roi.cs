using System.Drawing;

namespace Anata.Catalog;

internal static partial class ScreenCatalog
{
    public static Point HVTop => new(430, 21);
    public static Point HVRight => new(851, 337);
    public static Point HVBottom => new(430, 653);
    public static Point HVLeft => new(9, 337);

    public static Point MapCenterFallback => new(430, 366);

    public const int AttackBarProtectY = 615;
    public static Rectangle AttackBarRegion => new(0, 631, 860, 101);

    public const int AttackBarDragY = 669;

    public const int AttackBarDragSlot0X = 25;

    public const int AttackBarDragLastSlotX = 828;

    public const int AttackBarDuplicateRadius = 40;

    public const int QuantityMarkerHalfWidth = 40;

    public static Rectangle VillageGold => new(690, 20, 125, 18);
    public static Rectangle VillageElixir => new(690, 57, 125, 18);
    public static Rectangle VillageDarkElixir => new(690, 94, 125, 18);
    public static Rectangle VillageBuilder => new(753, 600, 40, 18);
    public static Rectangle VillageGemsWithDarkElixir => new(730, 132, 85, 18);
    public static Rectangle VillageGemsWithoutDarkElixir => new(730, 94, 85, 18);

    public static Rectangle BattleGold => new(48, 68, 100, 20);
    public static Rectangle BattleElixir => new(48, 98, 100, 20);
    public static Rectangle BattleDarkElixir => new(48, 128, 90, 20);
    public static Rectangle BattlePercent => new(780, 587, 66, 22);

    public static Rectangle EndBattleGold => new(320, 330, 138, 22);
    public static Rectangle EndBattleElixir => new(320, 371, 138, 22);
    public static Rectangle EndBattleDarkElixir => new(350, 412, 108, 22);
    public static Rectangle EndBattlePercent => new(399, 143, 64, 24);
    public static Rectangle EndBattleBonusGold => new(660, 363, 88, 20);
    public static Rectangle EndBattleBonusElixir => new(660, 394, 88, 20);
    public static Rectangle EndBattleBonusDarkElixir => new(695, 426, 73, 20);
    public static Rectangle EndBattleBonusPercent => new(653, 330, 48, 20);

    public static Rectangle CollectorSearchRegion => new(0, 60, 860, 505);

    public const int CollectorExclusionRadius = 20;

    public const int CollectorDuplicateRadius = 20;

    public const int CollectorLevelRadius = 30;

    public const int WallBandCount = 3;

    public const int WallBandStepX = 63;

    public const int WallBandStepY = 47;

    public const int WallBandWidth = 80;

    public const int WallBandHeight = 60;

    public const int BBTroopBannerY = 645;

    public const int BBTroopSelectY = 670;

    public const int BBDeployedBannerY = BBTroopBannerY - 15;

    public const int BBBannerPickOffsetX = 34;

    public const int BBQuantityFallbackOffsetY = -14;

    public const int BBSlotCount = 9;

    public const int BBDefaultStartSlotX = 21;

    public const int BBMachineStartSlotX = 100;

    public const int BBSlotStepX2 = 151;

    public static Point BBTroopSlotPick(int slotX) => new(slotX + 35, BBTroopSelectY);

    public static Rectangle BBTroopSlotRoi(int slotX) => new(slotX, BBTroopBannerY, 70, 85);

    public static Rectangle BBQuantityRegion(int bannerX, int bannerY) =>
        new(bannerX, Math.Max(0, bannerY - 8), 31, 16);

    public static Rectangle BBMachineRoi => new(18, 600, 67, 125);

    public static Rectangle BBMachineAbilityRoi(Point center) =>
        new(Math.Max(0, center.X - 35), Math.Max(0, center.Y - 55), 70, 95);

    private const int BBAbilityBannerY = 643;

    public const int BBAbilityUsedY = 625;

    public const int BBAbilityClickY = 680;

    private const int BBAbilityBannerCheckOffsetX = 37;

    public const int BBAbilityClickOffsetX = 32;

    private const int BBAbilityHealthBarStartOffsetX = 2;

    private const int BBAbilityHealthBarWidth = 66;

    private const int BBAbilityHealthCheckOffsetX = 2;

    public static Rectangle BBBomberAbilityRoi(int slotX) =>
        new(slotX, BBTroopSelectY - 30, 70, 60);

    public static Rectangle BBTunnelOOTapOffset => new(-70, 0, 46, 31);

    public static Rectangle BBTunnelBBTapOffset => new(-50, 10, 21, 31);
}
