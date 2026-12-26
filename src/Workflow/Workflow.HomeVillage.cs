using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using Anata.Catalog;
using Anata.Config;
using Anata.Core;
using Anata.Csv;

namespace Anata.Workflow;

internal sealed partial class HomeVillageWorkflow(BattleOptionsHandler battleOptions)
{
    private const int PrepareTimeoutMs = 30_000;
    private const int BattleTimeoutMs = 180_000;
    private const int BattleStatusHeartbeatMs = 10_000;
    private const int BattleEndPollMs = 1000;
    private const int BattleEndHeroPollMs = 250;
    private const int InvalidLootOcrTimeoutMs = 120_000;
    private const int ReturnHomeTimeoutMs = 30_000;

    private sealed class MonitorState
    {
        public bool Initialized { get; set; }
        public bool DarkPresent { get; set; }
        public (long Value, bool Valid) Gold { get; set; }
        public (long Value, bool Valid) Elixir { get; set; }
        public (long Value, bool Valid) Dark { get; set; }
        public string DamageText { get; set; } = string.Empty;
        public long Damage { get; set; }
        public long WaitMs { get; set; }
        public string WaitReason { get; set; } = string.Empty;
        public long WaitStartMs { get; set; }
        public long LastStatusLogMs { get; set; }
        public long LastTickMs { get; set; } = -BattleEndPollMs;
        public long? InvalidSinceMs { get; set; }
    }

    private sealed class BattleSession(
        AttackPhase phase,
        BattleOptionsState battleOptions,
        CsvAttackScript script,
        Dictionary<string, IReadOnlyList<Point>> dropVectors,
        CsvDropAction remainAction,
        IReadOnlyDictionary<string, IReadOnlyList<Point>> remainDropVectors
    )
    {
        public CsvAttackScript Script { get; } = script;
        public Dictionary<string, IReadOnlyList<Point>> DropVectors { get; } = dropVectors;
        public CsvDropAction RemainAction { get; } = remainAction;
        public IReadOnlyDictionary<string, IReadOnlyList<Point>> RemainDropVectors { get; } =
            remainDropVectors;
        public AttackBarState AttackBar { get; } = new();
        public HeroAbilityState Heroes { get; } = new();
        public BattleOptionsState BattleOptions { get; } = battleOptions;
        public AttackPhase Phase { get; } = phase;
        public MonitorState Monitor { get; } = new();
        public WaitStepState? ActiveWait { get; set; }
        public ImageFrame? EndBattleFrame { get; set; }
        public bool EarlyEndRequested { get; set; }
        public int RemainHandledCount { get; set; }
        public int StepIndex { get; set; }
        public bool FinishedRemainingCheck { get; set; }
        public Stopwatch? ReturnHomeTimer { get; set; }
        public long ReturnHomePausedBaselineMs { get; set; }
    }

    private readonly BattleOptionsHandler _battleOptions = battleOptions
        ?? throw new ArgumentNullException(nameof(battleOptions));
    private BattleSession? _battle;
    private bool _baseAccepted;

    public bool IsBattleActive => _battle is not null || _baseAccepted;

    public string? SelectedTroopKey => _battle?.AttackBar.SelectedTroopKey;

    public bool IsPhaseTimedOut() =>
        _battle is { } battle && battle.Phase.HasTimedOut(battle.BattleOptions.PausedMs);

    public void Register(WorkflowEngine engine)
    {
        RegisterMatchmaking(engine);
        engine.Register(
            new ScreenRule(
                "HomeVillageBattle",
                WorkflowPriority.Battle,
                ctx =>
                    !ctx.BuilderBase
                    && (
                        Vision.MatchPixels(ctx.Frame, ScreenCatalog.EndBattleButton)
                        || Vision.MatchPixels(ctx.Frame, ScreenCatalog.NextButton)
                    ),
                HandleBattleTickAsync
            )
        );
        engine.RegisterCycleReset(ResetBattle);
    }

    public void ResetBattle()
    {
        _battle = null;
        _baseAccepted = false;
        ResetMatchmakingState();
    }

    private async Task<int> HandleBattleTickAsync(
        WorkflowContext ctx,
        CancellationToken cancellationToken
    )
    {
        ResetFindUnavailable();

        var entryFrameFresh = true;
        if (_battle is null)
        {
            ctx.LastDamage = null;
            if (!_baseAccepted)
            {
                // Started mid-battle without scouting (EndBattleButton visible, NextButton absent):
                // monitor only so a full script is not replayed onto an already-active attack.
                var monitorPhase = new AttackPhase(PrepareTimeoutMs, BattleTimeoutMs);
                monitorPhase.EnsureBattleTimerStarted(_battleOptions.State.PausedMs);
                var emptyDropVectors = new Dictionary<string, IReadOnlyList<Point>>(
                    StringComparer.OrdinalIgnoreCase
                );
                var (remainAction, remainDropVectors) = ResolveRemainPlan(
                    CsvAttackScript.Empty,
                    emptyDropVectors,
                    DropGeometry.DefaultMainSide
                );
                _battle = new BattleSession(
                    monitorPhase,
                    _battleOptions.State,
                    CsvAttackScript.Empty,
                    emptyDropVectors,
                    remainAction,
                    remainDropVectors
                )
                {
                    FinishedRemainingCheck = true,
                };
                ctx.BattleEntered = true;
                ctx.Logger.Info("Detected active Home Village battle; monitoring only");
            }
            else
            {
                await PrepareAndScanAsync(ctx, cancellationToken).ConfigureAwait(false);
                if (_battle is null || IsBattleAborted(ctx, _battle, cancellationToken))
                {
                    return 0;
                }

                entryFrameFresh = false;
            }
        }

        var battle = _battle;
        if (ctx.SurrenderRequested || battle.EarlyEndRequested)
        {
            battle.EarlyEndRequested = true;
            ctx.SurrenderRequested = true;
            return await HandleSurrenderTickAsync(ctx, battle, cancellationToken)
                .ConfigureAwait(false);
        }

        if (battle.BattleOptions.FinalOptionsHandled || battle.EndBattleFrame is not null)
        {
            if (battle.ReturnHomeTimer is null)
            {
                battle.ReturnHomeTimer = Stopwatch.StartNew();
                battle.ReturnHomePausedBaselineMs = battle.BattleOptions.PausedMs;
            }
            else if (
                WorkflowEngine.GetPauseAdjustedElapsedMs(
                    battle.ReturnHomeTimer,
                    battle.ReturnHomePausedBaselineMs,
                    battle.BattleOptions.PausedMs
                ) >= ReturnHomeTimeoutMs
            )
            {
                ctx.Logger.Warn(
                    $"Timed out returning to Home Village limit={ReturnHomeTimeoutMs / 1000}s"
                );
                ResetBattle();
                _battleOptions.State.Reset();
            }

            return WorkflowEngine.PollMs;
        }

        if (
            await ctx.RestartIfTimedOutAsync(
                    battle.Phase,
                    "Home Village",
                    cancellationToken,
                    battle.BattleOptions.PausedMs
                )
                .ConfigureAwait(false)
        )
        {
            return 0;
        }

        var delayMs = 0;
        if (battle.StepIndex < battle.Script.Steps.Count)
        {
            delayMs = await ExecuteScriptStepsAsync(ctx, battle, entryFrameFresh, cancellationToken)
                .ConfigureAwait(false);
        }
        else if (!battle.FinishedRemainingCheck)
        {
            await FinishDeploymentAsync(
                    ctx,
                    battle,
                    providedFrame: entryFrameFresh ? ctx.Frame : null,
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
        else
        {
            delayMs = await MonitorBattleTickAsync(ctx, battle, cancellationToken)
                .ConfigureAwait(false);
        }

        return await ctx.RestartIfTimedOutAsync(
                battle.Phase,
                "Home Village",
                cancellationToken,
                battle.BattleOptions.PausedMs
            )
            .ConfigureAwait(false)
            ? 0
            : delayMs;
    }

    private async Task PrepareAndScanAsync(WorkflowContext ctx, CancellationToken cancellationToken)
    {
        var phase = new AttackPhase(PrepareTimeoutMs, BattleTimeoutMs);
        phase.EnsurePrepareTimerStarted(_battleOptions.State.PausedMs);
        ctx.BattleEntered = true;

        ctx.Logger.Info("Zooming out Home Village battle screen");
        var frame = await ctx.ZoomOutAsync(cancellationToken).ConfigureAwait(false);
        if (ctx.State.ShouldStop(cancellationToken))
        {
            return;
        }

        if (
            await ctx.RestartIfTimedOutAsync(
                    phase,
                    "Home Village",
                    cancellationToken,
                    _battleOptions.State.PausedMs
                )
                .ConfigureAwait(false)
        )
        {
            return;
        }

        var script = LoadAttackScript(ctx);
        frame ??= await ctx.Vision.CaptureAsync(cancellationToken).ConfigureAwait(false);
        var battle = PrepareBattleSession(ctx, phase, script, frame, cancellationToken);
        _battle = battle;

        var (initialSlots, initialScanValid) = await ScanAttackBarWithPopupsAsync(
                ctx,
                battle,
                isInitialScan: true,
                previousBar: [],
                initialPage0Frame: frame,
                cancellationToken
            )
            .ConfigureAwait(false);
        if (initialScanValid)
        {
            battle.AttackBar.Slots.Clear();
            battle.AttackBar.Slots.AddRange(initialSlots);
        }
        else if (!IsBattleAborted(ctx, battle, cancellationToken))
        {
            ctx.Logger.Warn("Initial attack bar scan failed; continuing with empty bar snapshot");
        }
    }

    private static CsvAttackScript LoadAttackScript(WorkflowContext ctx)
    {
        var configuredPath = ctx.Config.AttackScriptPath;
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            ctx.Logger.Warn("AttackScriptPath is blank; running without deployment steps");
            return CsvAttackScript.Empty;
        }

        var scriptPath = AppConfig.Resolve(configuredPath);
        if (!File.Exists(scriptPath))
        {
            ctx.Logger.Warn(
                $"Attack script not found path='{scriptPath}'; running without deployment steps"
            );
            return CsvAttackScript.Empty;
        }

        var script = CsvAttackParser.Parse(
            scriptPath,
            AttackBarCatalog.ResolveCsvTroop,
            ctx.Logger
        );
        if (!ReferenceEquals(script, CsvAttackScript.Empty))
        {
            ctx.Logger.Info($"Loaded attack script '{Path.GetFileName(scriptPath)}'");
            ctx.Logger.Debug(
                $"path='{scriptPath}' makeVectors={script.Points.Count} steps={script.Steps.Count} trainEntries={script.Train.Count} sideRows={script.SidePlan.Count} needsTH={script.NeedsTownHall} needsWall={script.NeedsWall}"
            );
        }

        return script;
    }

    private BattleSession PrepareBattleSession(
        WorkflowContext ctx,
        AttackPhase phase,
        CsvAttackScript script,
        ImageFrame frame,
        CancellationToken cancellationToken
    )
    {
        MatchResult? townHallMatch = null;
        if (script.NeedsTownHall)
        {
            townHallMatch = ctx.Vision.SearchBestByPrefix(
                ScreenCatalog.TownHallTemplatePrefix,
                frame,
                cancellationToken
            );
            ctx.Logger.Debug(
                townHallMatch is not null
                    ? $"townHall=({townHallMatch.Center.X},{townHallMatch.Center.Y}) score={townHallMatch.Score:0.00}"
                    : "townHall=not_found (required by script)"
            );
        }

        var townHallCenter = townHallMatch?.Center ?? Point.Empty;
        var mainSide = DropGeometry.SelectMainSide(
            script.SidePlan,
            townHallCenter,
            Random.Shared,
            ctx.Logger
        );
        ctx.Logger.Info($"Attacking from {mainSide}");
        var townHallPoint = DropGeometry.ResolveTownHallPoint(
            script.Points.Values,
            townHallCenter,
            mainSide,
            Random.Shared,
            out _,
            ctx.Logger
        );
        var wallLocations = script.NeedsWall
            ? CsvWallSearch.Find(ctx.Vision, frame, mainSide, cancellationToken, ctx.Logger)
            : CsvWallLocations.None;
        var dropVectors = DropGeometry.BuildDropVectors(
            script.Points,
            mainSide,
            townHallPoint,
            wallLocations,
            Random.Shared,
            ctx.Logger,
            clamp: false
        );
        var (remainAction, remainDropVectors) = ResolveRemainPlan(script, dropVectors, mainSide);
        ctx.Logger.Debug(
            $"remainPlan vectors=[{string.Join(',', remainAction.Vectors)}] indexes=[{string.Join(',', remainAction.Indexes)}]"
        );

        return new BattleSession(
            phase,
            _battleOptions.State,
            script,
            dropVectors,
            remainAction,
            remainDropVectors
        );
    }

    private async Task<int> MonitorBattleTickAsync(
        WorkflowContext ctx,
        BattleSession battle,
        CancellationToken cancellationToken
    )
    {
        battle.Phase.EnsureBattleTimerStarted(battle.BattleOptions.PausedMs);
        var monitor = battle.Monitor;
        var frame = ctx.Frame;

        if (
            await CheckDueHeroesAsync(
                    ctx,
                    battle,
                    suppressWarden: false,
                    minIntervalMs: 0,
                    providedFrame: frame,
                    cancellationToken
                )
                .ConfigureAwait(false)
        )
        {
            return 0;
        }

        if (battle.BattleOptions.MidBattleHandledCount > battle.RemainHandledCount)
        {
            await DeployRemainingAsync(
                    ctx,
                    battle,
                    battle.RemainAction,
                    battle.RemainDropVectors,
                    barJustRefreshed: battle.BattleOptions.LastHandledAtRefresh
                        == battle.BattleOptions.MidBattleHandledCount,
                    cancellationToken
                )
                .ConfigureAwait(false);
            monitor.LastTickMs = -BattleEndPollMs;
            return 0;
        }

        await WorkflowEngine
            .TryActivateBattleSpeedAsync(
                ctx,
                battle.Phase,
                frame,
                cancellationToken,
                requireBattleTimerStarted: true
            )
            .ConfigureAwait(false);

        var battleElapsedMs = battle.Phase.GetBattleElapsedMs(battle.BattleOptions.PausedMs);
        if (monitor.Initialized && battleElapsedMs - monitor.LastTickMs < BattleEndPollMs)
        {
            return battle.Heroes.Tracker.AnyPending() ? BattleEndHeroPollMs : BattleEndPollMs;
        }
        monitor.LastTickMs = battleElapsedMs;

        var needsLootReads = ctx.Config.StopAtkNoLootEnable || ctx.Config.StopAtkNoResources;
        var needsDamageRead =
            ctx.Config.StopAtkPctHigherEnable || ctx.Config.StopAtkPctNoChangeEnable;

        var starExitReason =
            ctx.Config.StopAtkTwoStars && Vision.MatchPixels(frame, ScreenCatalog.BattleStar2)
                ? "2 stars reached"
            : ctx.Config.StopAtkOneStar && Vision.MatchPixels(frame, ScreenCatalog.BattleStar1)
                ? "1 star reached"
            : null;
        if (starExitReason is not null)
        {
            return RequestEarlyEnd(ctx, battle, $"Ending battle ({starExitReason})");
        }

        var damageText = needsDamageRead
            ? Reader.ReadDamageText(frame, cancellationToken)
            : string.Empty;
        var damage = needsDamageRead ? OcrNumericText.ParseDamage(damageText) : 0;
        if (ctx.Config.StopAtkPctHigherEnable && damage > ctx.Config.StopAtkPctHigherAmt)
        {
            return RequestEarlyEnd(
                ctx,
                battle,
                $"Ending battle (damage>{ctx.Config.StopAtkPctHigherAmt}%)",
                $"damage={damage}% ocr='{damageText}'"
            );
        }

        var gold = needsLootReads
            ? Reader.ReadLoot(frame, ScreenCatalog.VillageGold, cancellationToken)
            : default;
        var elixir =
            needsLootReads && (!monitor.Initialized || gold.Valid)
                ? Reader.ReadLoot(frame, ScreenCatalog.VillageElixir, cancellationToken)
                : default;
        if (!monitor.Initialized)
        {
            var initialDarkRead = needsLootReads
                ? Reader.ReadLoot(frame, ScreenCatalog.VillageDarkElixir, cancellationToken)
                : default;
            monitor.DarkPresent =
                needsLootReads
                && (
                    initialDarkRead.Valid
                    || Vision.MatchPixels(frame, ScreenCatalog.BattleHasDarkElixir)
                );
            monitor.Gold = gold;
            monitor.Elixir = elixir;
            monitor.Dark = monitor.DarkPresent ? initialDarkRead : default;
        }

        var dark =
            monitor.Initialized && monitor.DarkPresent && gold.Valid && elixir.Valid
                ? Reader.ReadLoot(frame, ScreenCatalog.VillageDarkElixir, cancellationToken)
                : monitor.Dark;
        var lootValid =
            !needsLootReads || (gold.Valid && elixir.Valid && (!monitor.DarkPresent || dark.Valid));

        if (
            ctx.Config.StopAtkNoResources
            && lootValid
            && gold.Value == 0
            && elixir.Value == 0
            && dark.Value == 0
        )
        {
            return RequestEarlyEnd(ctx, battle, "Ending battle (no resources left)");
        }

        if (!monitor.Initialized)
        {
            monitor.DamageText = damageText;
            monitor.Damage = damage;
            (monitor.WaitMs, monitor.WaitReason) = SelectMonitorWaitWindow(
                ctx,
                monitor.DamageText,
                battleElapsedMs
            );
            monitor.WaitStartMs = battleElapsedMs;
            monitor.LastStatusLogMs = battleElapsedMs;
            monitor.Initialized = true;
            ctx.Logger.Info("Monitoring battle");
            ctx.Logger.Debug(
                $"baseline {FormatMonitorStatus(monitor.WaitMs, 0, monitor.Gold, monitor.Elixir, monitor.Dark, monitor.DamageText)} reason='{monitor.WaitReason}' darkPresent={monitor.DarkPresent} lootValid={lootValid}"
            );
            return battle.Heroes.Tracker.AnyPending() ? BattleEndHeroPollMs : BattleEndPollMs;
        }

        if (!lootValid)
        {
            if (monitor.InvalidSinceMs is null)
            {
                monitor.InvalidSinceMs = battleElapsedMs;
                ctx.Logger.Debug(
                    $"Loot OCR turned invalid goldValid={gold.Valid} elixirValid={elixir.Valid} darkPresent={monitor.DarkPresent} darkValid={dark.Valid}; timeout={InvalidLootOcrTimeoutMs / 1000}s"
                );
            }
            else if (battleElapsedMs - monitor.InvalidSinceMs.Value >= InvalidLootOcrTimeoutMs)
            {
                ctx.Logger.Warn(
                    $"Resource OCR remained unreadable for {InvalidLootOcrTimeoutMs / 1000}s; ending battle"
                );
                battle.EarlyEndRequested = true;
                ctx.SurrenderRequested = true;
                return 0;
            }
        }
        else if (monitor.InvalidSinceMs is not null)
        {
            ctx.Logger.Debug(
                $"Loot OCR recovered after {(battleElapsedMs - monitor.InvalidSinceMs.Value) / 1000.0:0.0}s"
            );
            monitor.InvalidSinceMs = null;
        }

        var lootChanged =
            lootValid
            && (
                monitor.Gold != gold
                || monitor.Elixir != elixir
                || (monitor.DarkPresent && monitor.Dark != dark)
            );
        if (lootChanged)
        {
            monitor.Gold = gold;
            monitor.Elixir = elixir;
            monitor.Dark = dark;
        }

        var damageChanged =
            damageText.Length > 0 && (monitor.DamageText.Length == 0 || monitor.Damage != damage);
        if (damageChanged)
        {
            monitor.DamageText = damageText;
            monitor.Damage = damage;
            ctx.LastDamage = damage;
        }

        var lootReset = lootChanged && ctx.Config.StopAtkNoLootEnable;
        var damageReset = damageChanged && ctx.Config.StopAtkPctNoChangeEnable;
        if (damageReset || lootReset)
        {
            ctx.Logger.Debug(
                $"{(damageReset ? "damage_changed" : "loot_changed")} {FormatMonitorStatus(monitor.WaitMs, battleElapsedMs - monitor.WaitStartMs, monitor.Gold, monitor.Elixir, monitor.Dark, monitor.DamageText)}"
            );
            (monitor.WaitMs, monitor.WaitReason) = SelectMonitorWaitWindow(
                ctx,
                monitor.DamageText,
                battleElapsedMs
            );
            monitor.WaitStartMs = battleElapsedMs;
            monitor.LastStatusLogMs = battleElapsedMs;
        }
        else if (battleElapsedMs - monitor.LastStatusLogMs >= BattleStatusHeartbeatMs)
        {
            ctx.Logger.Debug(
                $"progress {FormatMonitorStatus(monitor.WaitMs, battleElapsedMs - monitor.WaitStartMs, monitor.Gold, monitor.Elixir, monitor.Dark, monitor.DamageText)}"
            );
            monitor.LastStatusLogMs = battleElapsedMs;
        }

        if (
            monitor.WaitMs > 0
            && monitor.WaitReason.Length > 0
            && battleElapsedMs - monitor.WaitStartMs >= monitor.WaitMs
        )
        {
            return RequestEarlyEnd(ctx, battle, $"Ending battle ({monitor.WaitReason})");
        }

        return battle.Heroes.Tracker.AnyPending() ? BattleEndHeroPollMs : BattleEndPollMs;
    }

    private static int RequestEarlyEnd(
        WorkflowContext ctx,
        BattleSession battle,
        string message,
        string? debugMessage = null
    )
    {
        ctx.Logger.Info(message);
        if (debugMessage is not null)
        {
            ctx.Logger.Debug(debugMessage);
        }

        battle.ActiveWait = null;
        battle.EarlyEndRequested = true;
        ctx.SurrenderRequested = true;
        return 0;
    }

    private static async Task<int> HandleSurrenderTickAsync(
        WorkflowContext ctx,
        BattleSession battle,
        CancellationToken cancellationToken
    )
    {
        if (
            await ctx.RestartIfTimedOutAsync(
                    battle.Phase,
                    "Home Village",
                    cancellationToken,
                    battle.BattleOptions.PausedMs
                )
                .ConfigureAwait(false)
        )
        {
            return 0;
        }

        if (
            await ctx
                .Vision.TryClickAsync(ScreenCatalog.EndBattleButton, ctx.Frame, cancellationToken)
                .ConfigureAwait(false)
        )
        {
            ctx.Logger.Info("Surrendering battle");
        }

        return WorkflowEngine.PollMs;
    }

    private static (long WaitMs, string Reason) SelectMonitorWaitWindow(
        WorkflowContext ctx,
        string damageText,
        long battleElapsedMs
    )
    {
        if (damageText.Length > 0 && ctx.Config.StopAtkPctNoChangeEnable)
        {
            return (ctx.Config.StopAtkPctNoChangeTime * 1000L, "No damage change");
        }

        if (ctx.Config.StopAtkNoLootEnable)
        {
            return (ctx.Config.StopAtkNoLootTime * 1000L, "No loot change");
        }

        return (Math.Max(0L, BattleTimeoutMs - battleElapsedMs), string.Empty);
    }

    private static bool IsBattleAborted(
        WorkflowContext ctx,
        BattleSession battle,
        CancellationToken cancellationToken
    ) =>
        battle.BattleOptions.FinalOptionsHandled
        || battle.EndBattleFrame is not null
        || battle.EarlyEndRequested
        || ctx.SurrenderRequested
        || ctx.IsAborted(battle.Phase, cancellationToken, battle.BattleOptions.PausedMs);

    private static string FormatMonitorStatus(
        long windowMs,
        long elapsedMs,
        (long Value, bool Valid) gold,
        (long Value, bool Valid) elixir,
        (long Value, bool Valid) dark,
        string damageText
    )
    {
        var remainingMs = windowMs - elapsedMs;
        var seconds =
            remainingMs <= 0
                ? 0
                : (long)Math.Round(remainingMs / 1000.0, MidpointRounding.AwayFromZero);
        var time =
            seconds == 0
                ? "0s"
                : $"{(seconds >= 60 ? $"{seconds / 60}m " : string.Empty)}{seconds % 60}s";
        var goldText = gold.Valid ? gold.Value.ToString(CultureInfo.InvariantCulture) : "?";
        var elixirText = elixir.Valid ? elixir.Value.ToString(CultureInfo.InvariantCulture) : "?";
        var darkText = dark.Valid ? dark.Value.ToString(CultureInfo.InvariantCulture) : "?";
        var dmg = damageText.Length == 0 ? "?" : damageText;
        return $"{time} | G:{goldText} E:{elixirText} DE:{darkText} | {dmg}%";
    }
}
