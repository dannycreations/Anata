using System.Globalization;
using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal sealed partial class BuilderBaseWorkflow
{
    private static readonly string[] TroopKeys =
    [
        "Barbarian",
        "Archer",
        "BoxerGiant",
        "Minion",
        "Bomber",
        "BabyDrag",
        "CannonCart",
        "Witch",
        "DropShip",
        "SuperPekka",
        "HogGlider",
        "ElectroWizard",
    ];

    private static readonly TemplateSpec[] TroopSpecs =
    [
        .. TroopKeys.Select(troopKey => new TemplateSpec(
            ScreenCatalog.BBTroopTemplateKey(troopKey)
        )),
    ];

    private static readonly Dictionary<string, string> TroopKeyByTemplateKey =
        TroopKeys.ToDictionary(
            ScreenCatalog.BBTroopTemplateKey,
            troopKey => troopKey,
            StringComparer.OrdinalIgnoreCase
        );

    private static readonly Dictionary<string, int> DropPriority = BuildDropPriority();

    private static Dictionary<string, int> BuildDropPriority()
    {
        Dictionary<string, int> priority = new(
            TroopKeys.Length + 1,
            StringComparer.OrdinalIgnoreCase
        )
        {
            [ScreenCatalog.BBMachineSlot.TroopKey] = 0,
        };
        for (var i = 0; i < TroopKeys.Length; i++)
        {
            priority[TroopKeys[i]] = i + 1;
        }

        return priority;
    }

    internal static int SlotX(int startSlotX, int slotIndex) =>
        startSlotX + (ScreenCatalog.BBSlotStepX2 * slotIndex + 1) / 2;

    private static (List<BBSlotSpec> Slots, bool Stopped) ScanAttackBar(
        WorkflowContext ctx,
        StageState stageState,
        ImageFrame frame,
        bool isSecondStage,
        bool isRemainingPass,
        CancellationToken cancellationToken
    )
    {
        var scanLabel = isRemainingPass
            ? (isSecondStage ? "Remaining/Second" : "Remaining")
            : (isSecondStage ? "Second" : "Fresh");

        var currentMachineMatch = ctx.Vision.SearchBest(
            ScreenCatalog.BBMachineSpecs,
            frame,
            cancellationToken,
            ScreenCatalog.BBMachineRoi
        );

        var machineDead =
            currentMachineMatch?.Key.Contains("Dead", StringComparison.OrdinalIgnoreCase) == true;
        if (!isRemainingPass || currentMachineMatch is not null)
        {
            stageState.HasMachine = currentMachineMatch is not null;
            stageState.MachineCenter = currentMachineMatch?.Center;
            stageState.IsMachineCopter =
                currentMachineMatch is not null
                && (
                    currentMachineMatch.Key.Contains("Copter", StringComparison.OrdinalIgnoreCase)
                    || currentMachineMatch.Key.EndsWith(
                        "BCDead",
                        StringComparison.OrdinalIgnoreCase
                    )
                );
        }

        List<BBSlotSpec> attackBar = [];
        var machineSlotOffset = 0;
        var startSlotX = ScreenCatalog.BBMachineStartSlotX;

        if (currentMachineMatch is null)
        {
            if (stageState.HasMachine)
            {
                machineSlotOffset = 1;
            }
            else
            {
                startSlotX = ScreenCatalog.BBDefaultStartSlotX;
            }

            ctx.Logger.Debug(
                $"scan={scanLabel} machine=none hadMachine={stageState.HasMachine} startSlotX={startSlotX}"
            );
        }
        else
        {
            machineSlotOffset = 1;
            ctx.Logger.Debug(
                $"scan={scanLabel} machine='{currentMachineMatch.Key}' center=({currentMachineMatch.Center.X},{currentMachineMatch.Center.Y}) score={currentMachineMatch.Score:0.00} dead={machineDead}"
            );

            var machineDeployed = Vision.MatchPixels(frame, ScreenCatalog.BBMachineDeployed);

            if (!machineDeployed)
            {
                attackBar.Add(ScreenCatalog.BBMachineSlot);
                stageState.IsMachineAlive = !machineDead;
            }
            else if (machineDead || Vision.MatchPixels(frame, ScreenCatalog.BBMachineDead))
            {
                stageState.IsMachineAlive = false;
                if (!isRemainingPass)
                {
                    ctx.Logger.Debug("Machine already defeated at stage start");
                }
            }
            else
            {
                stageState.IsMachineAlive = true;
            }
        }

        for (var slotIndex = 0; slotIndex < ScreenCatalog.BBSlotCount; slotIndex++)
        {
            if (ctx.IsAborted(stageState.Phase, cancellationToken))
            {
                return (attackBar, true);
            }

            var slotX = SlotX(startSlotX, slotIndex);
            var best = ctx.Vision.SearchBest(
                TroopSpecs,
                frame,
                cancellationToken,
                ScreenCatalog.BBTroopSlotRoi(slotX)
            );
            if (best is null || !TroopKeyByTemplateKey.TryGetValue(best.Key, out var troopKey))
            {
                continue;
            }

            var bannerX = slotX + ScreenCatalog.BBBannerPickOffsetX;
            if (
                !Vision.TryReadPixel(
                    frame,
                    bannerX,
                    ScreenCatalog.BBTroopBannerY,
                    out var red,
                    out var green,
                    out var blue
                )
            )
            {
                ctx.Logger.Warn(
                    $"slot={slotIndex} troop={troopKey} banner=({bannerX},{ScreenCatalog.BBTroopBannerY}) out of frame={frame.Width}x{frame.Height}; skipping slot"
                );
                continue;
            }

            var (quantity, bannerKind, ocrDetail) = ResolveSlotQuantity(
                ctx,
                frame,
                bannerX,
                troopKey,
                isSecondStage,
                isRemainingPass,
                red,
                green,
                blue,
                cancellationToken
            );

            if (quantity <= 0)
            {
                if (!isRemainingPass)
                {
                    ctx.Logger.Debug(
                        $"slot={slotIndex} troop={troopKey} bannerKind={bannerKind} rgb=({red},{green},{blue}) at=({bannerX},{ScreenCatalog.BBTroopBannerY}) ocr='{ocrDetail}' qty=0"
                    );
                }
                continue;
            }

            attackBar.Add(
                new BBSlotSpec(
                    troopKey,
                    quantity,
                    ScreenCatalog.BBTroopSlotPick(slotX),
                    slotIndex + machineSlotOffset
                )
            );

            if (!isRemainingPass)
            {
                RegisterAbilitySlot(stageState, troopKey, slotX);
            }
        }

        return (attackBar, false);
    }

    private static (int Quantity, string BannerKind, string OcrDetail) ResolveSlotQuantity(
        WorkflowContext ctx,
        ImageFrame frame,
        int bannerX,
        string troopKey,
        bool isSecondStage,
        bool isRemainingPass,
        int red,
        int green,
        int blue,
        CancellationToken cancellationToken
    )
    {
        static bool MatchesColor(int r, int g, int b, (int Rgb, int Tolerance) color) =>
            Vision.ColorMatches(r, g, b, color.Rgb, color.Tolerance);

        static int ToQty(long? value) =>
            value is { } parsed and > 0 and <= int.MaxValue ? (int)parsed : 0;

        static string FormatRead(long? value) =>
            value?.ToString(CultureInfo.InvariantCulture) ?? "none";

        bool MatchesBanner((int Rgb, int Tolerance) color) => MatchesColor(red, green, blue, color);

        if (isRemainingPass)
        {
            if (MatchesBanner(ScreenCatalog.BBBannerRemainingGreyColor))
            {
                var greyRead = Reader.ReadNumber(
                    frame,
                    ScreenCatalog.BBQuantityRegion(bannerX, ScreenCatalog.BBTroopBannerY),
                    cancellationToken
                );
                return (ToQty(greyRead), "RemainingGrey", FormatRead(greyRead));
            }

            if (
                Vision.TryReadPixel(
                    frame,
                    bannerX,
                    ScreenCatalog.BBDeployedBannerY,
                    out var deployedRed,
                    out var deployedGreen,
                    out var deployedBlue
                )
                && (
                    MatchesColor(
                        deployedRed,
                        deployedGreen,
                        deployedBlue,
                        ScreenCatalog.BBBannerDeployedVioletColor
                    )
                    || MatchesColor(
                        deployedRed,
                        deployedGreen,
                        deployedBlue,
                        ScreenCatalog.BBBannerDeployedDarkColor
                    )
                )
            )
            {
                return (0, "Deployed", string.Empty);
            }
        }

        var blueBanner = isRemainingPass
            ? ScreenCatalog.BBBannerBlueRemainingColor
            : ScreenCatalog.BBBannerBlueColor;

        if (
            MatchesBanner(ScreenCatalog.BBBannerVioletColor)
            || (
                (isRemainingPass || isSecondStage)
                && MatchesBanner(ScreenCatalog.BBBannerVioletDarkColor)
            )
            || (
                isRemainingPass
                && (
                    MatchesBanner(ScreenCatalog.BBBannerVioletLightColor)
                    || MatchesBanner(ScreenCatalog.BBBannerVioletDarkAltColor)
                )
            )
        )
        {
            return (1, "Violet", string.Empty);
        }

        if (MatchesBanner(blueBanner))
        {
            var primaryRead = Reader.ReadNumber(
                frame,
                ScreenCatalog.BBQuantityRegion(bannerX, ScreenCatalog.BBTroopBannerY),
                cancellationToken
            );
            var quantity = ToQty(primaryRead);

            if (quantity <= 0)
            {
                var fallbackY =
                    ScreenCatalog.BBTroopBannerY + ScreenCatalog.BBQuantityFallbackOffsetY;
                var fallbackRead = Reader.ReadNumber(
                    frame,
                    ScreenCatalog.BBQuantityRegion(bannerX, fallbackY),
                    cancellationToken
                );
                var fallbackQty = ToQty(fallbackRead);
                if (fallbackQty > 0)
                {
                    ctx.Logger.Debug(
                        $"troop={troopKey} fallbackBannerY={fallbackY} qty={fallbackQty} primaryOcr={FormatRead(primaryRead)} fallbackOcr={FormatRead(fallbackRead)}"
                    );
                    return (fallbackQty, "BlueFallback", FormatRead(fallbackRead));
                }

                return (
                    0,
                    "Blue",
                    $"primary={FormatRead(primaryRead)},fallback={FormatRead(fallbackRead)}"
                );
            }

            return (quantity, "Blue", FormatRead(primaryRead));
        }

        return (0, "None", string.Empty);
    }
}
