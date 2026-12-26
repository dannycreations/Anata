using System.Diagnostics;
using System.Drawing;
using Anata.Catalog;
using Anata.Core;
using Anata.Csv;

namespace Anata.Workflow;

internal sealed partial class BuilderBaseWorkflow
{
    private const int PrepareTimeoutMs = 60_000;
    private const int BattleTimeoutMs = 120_000;
    private const int SceneryPollMs = 1000;
    private const int SceneryTimeoutMs = 60_000;
    private const int Stage2TransitionDelayMs = 3000;

    internal sealed record SceneryGeometry(string TemplateKey, ExternalEdges Edges)
    {
        public MapDiamond Diamond => Edges.Diamond;
    }

    private sealed class StageState(bool isSecondStage)
    {
        public bool IsSecondStage { get; set; } = isSecondStage;
        public bool ZoomedOut { get; set; }
        public SceneryGeometry? Scenery { get; set; }
        public Stopwatch? SceneryTimer { get; set; }
        public int SceneryPolls { get; set; }
        public int DeployPass { get; set; }
        public string? FirstPassQuarter { get; set; }
        public bool MonitorLogged { get; set; }
        public bool SecondStageBannerSeen { get; set; }
        public bool HasMachine { get; set; }
        public Point? MachineCenter { get; set; }
        public bool IsMachineCopter { get; set; }
        public bool IsMachineAlive { get; set; }
        public AttackPhase Phase { get; } = new(PrepareTimeoutMs, BattleTimeoutMs);
        public List<AbilitySlot> AbilitySlots { get; } = [];
    }

    private static readonly Dictionary<string, SceneryGeometry> GeometryByTemplateKey =
        ScreenCatalog.BBSceneries.ToDictionary(
            spec => spec.Template.Key,
            spec => new SceneryGeometry(
                spec.Template.Key,
                new ExternalEdges(new MapDiamond(spec.Top, spec.Right, spec.Bottom, spec.Left))
            ),
            StringComparer.OrdinalIgnoreCase
        );

    private static readonly HashSet<string> Stage2TemplateKeys = ScreenCatalog
        .BBScenerySpecsForStage(isSecondStage: true)
        .Select(spec => spec.Key)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private StageState? _stage;
    private bool _advanceToStage2Pending;
    private bool _enteredViaMatchmaking;
    private Stopwatch? _findUnavailableTimer;

    internal static SceneryGeometry? GeometryForTemplate(string templateKey) =>
        GeometryByTemplateKey.GetValueOrDefault(templateKey);

    public void Register(WorkflowEngine engine)
    {
        engine.Register(
            new ScreenRule(
                "BBSecondStage",
                WorkflowPriority.Battle,
                ctx =>
                    ctx.BuilderBase
                    && !ctx.SurrenderRequested
                    && _stage is { IsSecondStage: false, DeployPass: >= 2 }
                    && Vision.MatchPixels(ctx.Frame, ScreenCatalog.BBSecondStage),
                HandleSecondStageBannerAsync
            )
        );
        engine.Register(
            new ScreenRule(
                "BBBattleScreen",
                WorkflowPriority.Battle,
                ctx =>
                    ctx.BuilderBase
                    && (
                        Vision.MatchPixels(ctx.Frame, ScreenCatalog.BBBattleScreen)
                        || (
                            ctx.SurrenderRequested
                            && Vision.MatchPixels(ctx.Frame, ScreenCatalog.BBEndBattleButton)
                        )
                    ),
                HandleBattleTickAsync
            )
        );
        engine.Register(
            new ScreenRule(
                "BBFindNowButton",
                WorkflowPriority.Navigation,
                ctx =>
                    ctx.BuilderBase
                    && !ctx.ReturningHomeAfterRun
                    && Vision.MatchPixels(ctx.Frame, ScreenCatalog.BBFindNowButton),
                HandleFindNowAsync
            )
        );
        engine.Register(
            new ScreenRule(
                "BBFindNowButtonUnavailable",
                WorkflowPriority.Navigation,
                ctx =>
                    ctx.BuilderBase
                    && !ctx.ReturningHomeAfterRun
                    && Vision.MatchPixels(ctx.Frame, ScreenCatalog.BBFindNowButtonUnavailable),
                HandleFindUnavailableAsync
            )
        );
        engine.RegisterCycleReset(ResetStage);
    }

    public void ResetStage()
    {
        _stage = null;
        _advanceToStage2Pending = false;
        _enteredViaMatchmaking = false;
        ResetFindUnavailable();
    }

    private void ResetFindUnavailable() => _findUnavailableTimer = null;

    private async Task<int> HandleFindNowAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        await ctx
            .Vision.ClickAsync(ScreenCatalog.BBFindNowButton, cancellationToken)
            .ConfigureAwait(false);
        ctx.Logger.Info("Started Builder Base matchmaking");
        if (_findUnavailableTimer is { } timer)
        {
            ctx.Logger.Debug($"Find button became available elapsedMs={timer.ElapsedMilliseconds}");
        }
        ResetFindUnavailable();
        _enteredViaMatchmaking = true;

        return WorkflowEngine.PollMs;
    }

    private async Task<int> HandleFindUnavailableAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        (_findUnavailableTimer, var delayMs) = await WorkflowEngine
            .HandleFindUnavailableAsync(
                ctx,
                _findUnavailableTimer,
                BattleTimeoutMs,
                cancellationToken
            )
            .ConfigureAwait(false);
        return delayMs;
    }

    private Task<int> HandleSecondStageBannerAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        if (_stage is { } stage && !stage.SecondStageBannerSeen)
        {
            ctx.Logger.Debug("Saw stage 2 transition banner");
            stage.SecondStageBannerSeen = true;
        }

        return Task.FromResult(WorkflowEngine.PollMs);
    }

    private async Task<int> HandleBattleTickAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        ResetFindUnavailable();

        if (ctx.SurrenderRequested)
        {
            if (
                await ctx
                    .Vision.TryClickAsync(
                        ScreenCatalog.BBEndBattleButton,
                        ctx.Frame,
                        cancellationToken
                    )
                    .ConfigureAwait(false)
            )
            {
                var stageNumber = _stage?.IsSecondStage == true ? 2 : 1;
                ctx.Logger.Info($"Surrendering Builder Base stage {stageNumber}");
            }
            return WorkflowEngine.PollMs;
        }

        if (_stage is null)
        {
            var isSecondStage = _advanceToStage2Pending;
            _advanceToStage2Pending = false;
            _stage = new StageState(isSecondStage);
            _stage.Phase.EnsurePrepareTimerStarted();
            ctx.BattleEntered = true;
            ctx.Logger.Info($"Starting Builder Base stage {(isSecondStage ? 2 : 1)}");
            ctx.Logger.Debug(
                $"prepareTimeoutMs={PrepareTimeoutMs} battleTimeoutMs={BattleTimeoutMs}"
            );
        }

        var stage = _stage;
        var currentStageNumber = stage.IsSecondStage ? 2 : 1;

        if (!stage.ZoomedOut)
        {
            await ctx.ZoomOutAsync(cancellationToken).ConfigureAwait(false);
            stage.ZoomedOut = true;
            await ctx.RestartIfTimedOutAsync(
                    stage.Phase,
                    $"Builder Base stage {currentStageNumber}",
                    cancellationToken
                )
                .ConfigureAwait(false);
            return 0;
        }

        if (stage.Scenery is null)
        {
            var scenerySpecs =
                !stage.IsSecondStage && !_enteredViaMatchmaking
                    ? ScreenCatalog.BBScenerySpecs
                    : ScreenCatalog.BBScenerySpecsForStage(stage.IsSecondStage);
            var sceneryMatch = ctx.Vision.SearchBest(scenerySpecs, ctx.Frame, cancellationToken);
            if (
                sceneryMatch is not null
                && GeometryByTemplateKey.TryGetValue(sceneryMatch.Key, out var matchedScenery)
            )
            {
                if (!stage.IsSecondStage && Stage2TemplateKeys.Contains(sceneryMatch.Key))
                {
                    stage.IsSecondStage = true;
                    currentStageNumber = 2;
                }

                stage.Scenery = matchedScenery;
                ctx.Logger.Info(
                    $"Detected stage {currentStageNumber} scenery: {matchedScenery.TemplateKey}"
                );
                ctx.Logger.Debug(
                    $"center=({sceneryMatch.Center.X},{sceneryMatch.Center.Y}) score={sceneryMatch.Score:0.00} bounds={sceneryMatch.Bounds.X},{sceneryMatch.Bounds.Y},{sceneryMatch.Bounds.Width}x{sceneryMatch.Bounds.Height}"
                );
                return 0;
            }

            stage.SceneryTimer ??= Stopwatch.StartNew();
            if (stage.SceneryTimer.ElapsedMilliseconds >= SceneryTimeoutMs)
            {
                var expected = string.Join('/', scenerySpecs.Select(spec => spec.Key));
                ctx.Logger.Warn(
                    $"Stage {currentStageNumber} scenery not detected timeout={SceneryTimeoutMs / 1000}s expected=[{expected}]; surrendering battle"
                );
                ctx.SurrenderRequested = true;
                if (
                    await ctx
                        .Vision.TryClickAsync(
                            ScreenCatalog.BBEndBattleButton,
                            ctx.Frame,
                            cancellationToken
                        )
                        .ConfigureAwait(false)
                )
                {
                    ctx.Logger.Info($"Surrendering Builder Base stage {currentStageNumber}");
                }
                else
                {
                    ctx.Logger.Warn("BBEndBattleButton not found; waiting for next frame");
                }
                return WorkflowEngine.PollMs;
            }

            if (++stage.SceneryPolls % 10 == 0)
            {
                ctx.Logger.Debug(
                    $"Still waiting for stage {currentStageNumber} scenery elapsed={stage.SceneryTimer.Elapsed.TotalSeconds:0.0}s expected=[{string.Join(',', scenerySpecs.Select(spec => spec.Key))}]"
                );
            }

            return SceneryPollMs;
        }

        if (stage.DeployPass < 2)
        {
            if (ctx.IsAborted(stage.Phase, cancellationToken))
            {
                await ctx.RestartIfTimedOutAsync(
                        stage.Phase,
                        $"Builder Base stage {currentStageNumber}",
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                return 0;
            }

            var (attackBarEmpty, stopped) = await DeployPassAsync(
                    ctx,
                    stage,
                    stage.Scenery,
                    ctx.Frame,
                    isRemainingPass: stage.DeployPass > 0,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (
                await ctx.RestartIfTimedOutAsync(
                        stage.Phase,
                        $"Builder Base stage {currentStageNumber}",
                        cancellationToken
                    )
                    .ConfigureAwait(false)
            )
            {
                return 0;
            }

            if (stopped)
            {
                return WorkflowEngine.PollMs;
            }

            stage.DeployPass = attackBarEmpty ? 2 : stage.DeployPass + 1;
            return 0;
        }

        if (stage.SecondStageBannerSeen)
        {
            ctx.Logger.Info("Advancing to Builder Base stage 2");
            ctx.Logger.Debug($"settleDelayMs={Stage2TransitionDelayMs}");
            await Vision
                .DelayAsync(Stage2TransitionDelayMs, cancellationToken)
                .ConfigureAwait(false);
            _stage = null;
            _advanceToStage2Pending = true;
            return 0;
        }

        stage.Phase.EnsureBattleTimerStarted();
        if (!stage.MonitorLogged)
        {
            stage.MonitorLogged = true;
            ctx.Logger.Info($"Monitoring Builder Base stage {currentStageNumber}");
        }

        if (ctx.IsAborted(stage.Phase, cancellationToken))
        {
            await ctx.RestartIfTimedOutAsync(
                    stage.Phase,
                    $"Builder Base stage {currentStageNumber}",
                    cancellationToken
                )
                .ConfigureAwait(false);
            return 0;
        }

        if (
            await WorkflowEngine
                .TryActivateBattleSpeedAsync(ctx, stage.Phase, ctx.Frame, cancellationToken)
                .ConfigureAwait(false)
        )
        {
            return 0;
        }

        await CheckMachineAbilityAsync(ctx, stage, ctx.Frame, cancellationToken)
            .ConfigureAwait(false);
        await CheckTroopAbilitiesAsync(ctx, stage, ctx.Frame, cancellationToken)
            .ConfigureAwait(false);
        await ctx.RestartIfTimedOutAsync(
                stage.Phase,
                $"Builder Base stage {currentStageNumber}",
                cancellationToken
            )
            .ConfigureAwait(false);
        return WorkflowEngine.PollMs;
    }
}
