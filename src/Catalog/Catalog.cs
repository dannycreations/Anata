using System.Drawing;
using Anata.Core;

namespace Anata.Catalog;

internal static partial class ScreenCatalog
{
    public static bool BBAbilitySlotIsDead(ImageFrame frame, int slotX) =>
        Vision.MatchesPixel(
            frame,
            slotX + BBAbilityBannerCheckOffsetX,
            BBAbilityBannerY,
            BBAbilityTroopGreyRgb,
            BBAbilityColorTolerance
        );

    public static bool BBAbilityIsUsed(ImageFrame frame, int slotX) =>
        Vision.MatchesPixel(
            frame,
            slotX + BBAbilityBannerCheckOffsetX,
            BBAbilityUsedY,
            BBAbilityUsedRgb,
            BBAbilityColorTolerance
        );

    public static Rectangle QuantityMarkerRegion(int centerX) =>
        Rectangle.Intersect(
            new Rectangle(
                centerX - QuantityMarkerHalfWidth,
                AttackBarRegion.Y,
                QuantityMarkerHalfWidth * 2,
                AttackBarRegion.Height
            ),
            AttackBarRegion
        );

    public static bool IsCentralStarPopupVisible(ImageFrame frame)
    {
        var centerX = frame.Width / 2;
        var centerY = frame.Height / 2;
        var (rgb, tolerance) = CentralStarPopupColor;
        return Vision.MatchesPixel(
                frame,
                centerX - CentralStarPopupOffset,
                centerY - CentralStarPopupOffset,
                rgb,
                tolerance
            )
            && Vision.MatchesPixel(
                frame,
                centerX - CentralStarPopupOffset,
                centerY + CentralStarPopupOffset,
                rgb,
                tolerance
            )
            && Vision.MatchesPixel(
                frame,
                centerX + CentralStarPopupOffset,
                centerY + CentralStarPopupOffset,
                rgb,
                tolerance
            )
            && Vision.MatchesPixel(
                frame,
                centerX + CentralStarPopupOffset,
                centerY - CentralStarPopupOffset,
                rgb,
                tolerance
            );
    }

    public static bool HeroHealthIsGreen(ImageFrame frame, int heroIndex, int heroCenterX)
    {
        if (heroIndex < 0 || heroIndex >= HeroHealthChecks.Length)
        {
            return true;
        }

        (var y, var offset, var green, var tolerance) = HeroHealthChecks[heroIndex];
        var x = heroCenterX - offset;
        if (!Vision.TryReadPixel(frame, x, y, out _, out var actualGreen, out _))
        {
            return true;
        }
        return Math.Abs(actualGreen - green) <= tolerance;
    }

    public static bool SiegeIsDestroyed(ImageFrame frame, Point slotCenter) =>
        Vision.MatchesPixel(frame, slotCenter.X + 5, slotCenter.Y + 13, 0x474747, 10);

    public static bool BBAbilityHasHealth(ImageFrame frame, int slotX, int percent)
    {
        var healthX =
            slotX + BBAbilityHealthBarStartOffsetX + (BBAbilityHealthBarWidth * percent + 50) / 100;
        return Vision.MatchesPixel(
            frame,
            healthX + BBAbilityHealthCheckOffsetX,
            BBAbilityBannerY,
            BBAbilityHealthRgb,
            BBAbilityColorTolerance
        );
    }

    public static Rectangle QuantityRegion(int anchorX, int anchorY, bool small)
    {
        var x = Math.Max(0, anchorX - 15);
        var y = Math.Max(0, anchorY - 7);
        return small ? new Rectangle(x, y, 57, 16) : new Rectangle(x, Math.Max(0, y - 2), 55, 17);
    }
}
