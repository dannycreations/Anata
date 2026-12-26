using Anata.Android;
using Anata.Catalog;
using Anata.Core;
using Anata.Csv;

namespace Anata.Workflow;

internal sealed partial class BuilderBaseWorkflow
{
    private static async Task<(bool AttackBarEmpty, bool Stopped)> DeployPassAsync(
        WorkflowContext ctx,
        StageState stageState,
        SceneryGeometry scenery,
        ImageFrame frame,
        bool isRemainingPass,
        CancellationToken cancellationToken
    )
    {
        var stageNumber = stageState.IsSecondStage ? 2 : 1;
        var passNumber = isRemainingPass ? 2 : 1;
        var (attackBar, stopped) = ScanAttackBar(
            ctx,
            stageState,
            frame,
            stageState.IsSecondStage,
            isRemainingPass,
            cancellationToken
        );
        if (stopped)
        {
            return (false, true);
        }

        if (attackBar.Count == 0)
        {
            if (isRemainingPass)
            {
                ctx.Logger.Info("All Builder Base troops deployed");
            }
            else
            {
                var scanLabel = stageState.IsSecondStage ? "Second" : "Fresh";
                ctx.Logger.Warn($"No deployable Builder Base slots found scan={scanLabel}");
            }

            return (true, false);
        }

        WorkflowEngine.LogAttackBarSummary(
            ctx.Logger,
            WorkflowEngine.FormatAttackBarSummary(
                attackBar.Select(slot =>
                    string.Equals(
                        slot.TroopKey,
                        ScreenCatalog.BBMachineSlot.TroopKey,
                        StringComparison.OrdinalIgnoreCase
                    ) && stageState.HasMachine
                        ? (stageState.IsMachineCopter ? "BattleCopter" : "BattleMachine", 1, 0)
                        : (slot.TroopKey, slot.Quantity, 0)
                )
            ),
            isInitialScan: !isRemainingPass
        );

        var quarter = SelectQuarter(stageState.FirstPassQuarter);
        if (stageState.FirstPassQuarter is null)
        {
            stageState.FirstPassQuarter = quarter;
            ctx.Logger.Info($"Deploying Builder Base stage {stageNumber} (pass {passNumber}/2)");
            ctx.Logger.Debug(
                $"quarter={quarter} excludedQuarter=none scenery='{scenery.TemplateKey}' slots={attackBar.Count} diamond=[T=({scenery.Diamond.Top.X},{scenery.Diamond.Top.Y}),R=({scenery.Diamond.Right.X},{scenery.Diamond.Right.Y}),B=({scenery.Diamond.Bottom.X},{scenery.Diamond.Bottom.Y}),L=({scenery.Diamond.Left.X},{scenery.Diamond.Left.Y})]"
            );
        }
        else
        {
            ctx.Logger.Info(
                $"Deploying remaining Builder Base stage {stageNumber} (pass {passNumber}/2)"
            );
            ctx.Logger.Debug(
                $"quarter={quarter} excludedQuarter={stageState.FirstPassQuarter} scenery='{scenery.TemplateKey}' slots={attackBar.Count}"
            );
        }

        SortSlotsByPriority(attackBar);
        var deployed = await DeployPassSlotsAsync(
                ctx,
                stageState,
                scenery,
                attackBar,
                quarter,
                cancellationToken
            )
            .ConfigureAwait(false);
        return (false, !deployed);
    }

    private static async Task<bool> DeployPassSlotsAsync(
        WorkflowContext ctx,
        StageState stageState,
        SceneryGeometry scenery,
        IReadOnlyList<BBSlotSpec> attackBar,
        string quarter,
        CancellationToken cancellationToken
    )
    {
        foreach (var slot in attackBar)
        {
            if (ctx.IsAborted(stageState.Phase, cancellationToken))
            {
                return false;
            }

            var isMachine = string.Equals(
                slot.TroopKey,
                ScreenCatalog.BBMachineSlot.TroopKey,
                StringComparison.OrdinalIgnoreCase
            );
            ctx.Logger.Info(
                isMachine
                    ? $"Deploying {(stageState.IsMachineCopter ? "Battle Copter" : "Battle Machine")}"
                    : $"Deploying {slot.Quantity}x {slot.TroopKey}"
            );
            ctx.Logger.Debug(
                $"slotIndex={slot.SlotIndex} select=({slot.SelectPoint.X},{slot.SelectPoint.Y}) quarter={quarter}"
            );

            await ctx
                .Device.TapAsync(
                    slot.SelectPoint.X,
                    slot.SelectPoint.Y,
                    AndroidConstants.DefaultTapDelayMs,
                    cancellationToken
                )
                .ConfigureAwait(false);

            for (var index = 0; index < slot.Quantity; index++)
            {
                if (ctx.IsAborted(stageState.Phase, cancellationToken))
                {
                    return false;
                }

                var drop = scenery.Edges.PickDropPointWithDetails(quarter, Random.Shared);
                ctx.Logger.Debug(
                    $"drop troop={slot.TroopKey} n={index + 1}/{slot.Quantity} quarter={quarter} {DropGeometry.FormatTapCoordinates(in drop)}"
                );
                stageState.Phase.EnsureBattleTimerStarted();
                await ctx
                    .Device.TapAsync(
                        drop.Clamp.X,
                        drop.Clamp.Y,
                        DropGeometry.NextRandomDelayMs(Random.Shared),
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
        }

        return true;
    }

    private static string SelectQuarter(string? excludedQuarter)
    {
        var quadrants = MapDiamond.Quadrants;
        if (excludedQuarter is null)
        {
            return quadrants[Random.Shared.Next(quadrants.Count)];
        }

        var pick = Random.Shared.Next(quadrants.Count - 1);
        for (var quadrantIndex = 0; quadrantIndex < quadrants.Count; quadrantIndex++)
        {
            var candidate = quadrants[quadrantIndex];
            if (string.Equals(candidate, excludedQuarter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (pick == 0)
            {
                return candidate;
            }

            pick--;
        }

        return quadrants[0];
    }

    private static void SortSlotsByPriority(List<BBSlotSpec> attackBar) =>
        attackBar.Sort(
            static (left, right) =>
            {
                var leftPriority = DropPriority.GetValueOrDefault(left.TroopKey, int.MaxValue);
                var rightPriority = DropPriority.GetValueOrDefault(right.TroopKey, int.MaxValue);
                var byPriority = leftPriority.CompareTo(rightPriority);
                return byPriority != 0 ? byPriority : left.SlotIndex.CompareTo(right.SlotIndex);
            }
        );
}
