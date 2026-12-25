using Anata.Android;
using Anata.Catalog;
using Anata.Core;

namespace Anata.Workflow;

internal sealed partial class BuilderBaseWorkflow
{
    private sealed class AbilitySlot(int slotX, int? healthPercent, string displayName)
    {
        public int SlotX { get; } = slotX;
        public int? HealthPercent { get; } = healthPercent;
        public string DisplayName { get; } = displayName;
        public bool Pending { get; set; } = true;
    }

    private static readonly Dictionary<string, (int Percent, string DisplayName)> TroopAbilities =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Witch"] = (75, "Witch"),
            ["BabyDrag"] = (65, "BBDrag"),
            ["SuperPekka"] = (60, "SuperPekka"),
        };

    private static void RegisterAbilitySlot(StageState stageState, string troopKey, int slotX)
    {
        if (string.Equals(troopKey, "Bomber", StringComparison.OrdinalIgnoreCase))
        {
            stageState.AbilitySlots.Add(new AbilitySlot(slotX, healthPercent: null, "Bomber"));
        }
        else if (TroopAbilities.TryGetValue(troopKey, out var abilityInfo))
        {
            stageState.AbilitySlots.Add(
                new AbilitySlot(slotX, abilityInfo.Percent, abilityInfo.DisplayName)
            );
        }
    }

    private static async Task CheckMachineAbilityAsync(
        WorkflowContext ctx,
        StageState stageState,
        ImageFrame frame,
        CancellationToken cancellationToken
    )
    {
        if (
            ctx.IsAborted(stageState.Phase, cancellationToken)
            || stageState.MachineCenter is not { } machinePosition
            || !stageState.IsMachineAlive
        )
        {
            return;
        }

        var machineAbilitySpecs = stageState.IsMachineCopter
            ? ScreenCatalog.BBCopterAbilitySpecs
            : ScreenCatalog.BBMachineAbilitySpecs;
        var machineAbility = ctx.Vision.SearchBest(
            machineAbilitySpecs,
            frame,
            cancellationToken,
            ScreenCatalog.BBMachineAbilityRoi(machinePosition)
        );
        var machineName = stageState.IsMachineCopter ? "Battle Copter" : "Battle Machine";

        if (
            machineAbility?.Key is { } abilityKey
            && abilityKey.Contains("Ability", StringComparison.OrdinalIgnoreCase)
        )
        {
            ctx.Logger.Info($"Triggering {machineName} ability");
            ctx.Logger.Debug(
                $"matched='{abilityKey}' score={machineAbility.Score:0.00} tap=({machinePosition.X},{machinePosition.Y})"
            );
            await ctx
                .Device.TapAsync(
                    machinePosition.X,
                    machinePosition.Y,
                    AndroidConstants.DefaultTapDelayMs,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
        else if (Vision.MatchPixels(frame, ScreenCatalog.BBMachineDead))
        {
            stageState.IsMachineAlive = false;
            ctx.Logger.Debug($"{machineName} defeated (BBMachineDead matched)");
        }
    }

    private static async Task<bool> CheckTroopAbilitiesAsync(
        WorkflowContext ctx,
        StageState stageState,
        ImageFrame frame,
        CancellationToken cancellationToken
    )
    {
        foreach (var ability in stageState.AbilitySlots)
        {
            if (ctx.IsAborted(stageState.Phase, cancellationToken))
            {
                return true;
            }

            if (!ability.Pending || ScreenCatalog.BBAbilitySlotIsDead(frame, ability.SlotX))
            {
                continue;
            }

            if (ability.HealthPercent is not { } triggerPercent)
            {
                var bomberMatch = ctx.Vision.SearchBest(
                    ScreenCatalog.BBBomberAbilitySpecs,
                    frame,
                    cancellationToken,
                    ScreenCatalog.BBBomberAbilityRoi(ability.SlotX)
                );
                if (bomberMatch is null)
                {
                    continue;
                }

                ctx.Logger.Info("Triggering Bomber ability");
                ctx.Logger.Debug(
                    $"matched='{bomberMatch.Key}' score={bomberMatch.Score:0.00} tap=({bomberMatch.Center.X},{bomberMatch.Center.Y}) slotX={ability.SlotX}"
                );
                await ctx
                    .Device.TapAsync(
                        bomberMatch.Center.X,
                        bomberMatch.Center.Y,
                        AndroidConstants.DefaultTapDelayMs,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                ability.Pending = false;
                continue;
            }

            if (ScreenCatalog.BBAbilityIsUsed(frame, ability.SlotX))
            {
                ctx.Logger.Debug(
                    $"troop={ability.DisplayName} slotX={ability.SlotX} status=already_used"
                );
                ability.Pending = false;
                continue;
            }

            if (!ScreenCatalog.BBAbilityHasHealth(frame, ability.SlotX, triggerPercent))
            {
                continue;
            }

            var clickX = ability.SlotX + ScreenCatalog.BBAbilityClickOffsetX;
            ctx.Logger.Info($"Triggering {ability.DisplayName} ability");
            ctx.Logger.Debug(
                $"slotX={ability.SlotX} triggerHealth={triggerPercent}% tap=({clickX},{ScreenCatalog.BBAbilityClickY})"
            );
            await ctx
                .Device.TapAsync(
                    clickX,
                    ScreenCatalog.BBAbilityClickY,
                    AndroidConstants.DefaultTapDelayMs,
                    cancellationToken
                )
                .ConfigureAwait(false);
            ability.Pending = false;
        }

        return false;
    }
}
