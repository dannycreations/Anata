using System.Diagnostics.CodeAnalysis;
using Anata.Config;
using Anata.Core;
using Anata.Workflow;

namespace Anata.Gui.Profile;

internal sealed record AttackLogEntry(
    int Index,
    DateTime Timestamp,
    MatchMode? BaseMode,
    EndBattleResult Report
);

internal enum ProfileStatus
{
    Stopped,
    Running,
    Paused,
    Stopping,
    Failed,
}

internal sealed class ProfileSession(string name, string directory) : IDisposable
{
    private const int MaxBufferedLines = 2000;
    private const int MaxBufferedAttacks = 200;

    private readonly Lock _gate = new();
    private readonly Queue<string> _lines = [];
    private readonly Queue<AttackLogEntry> _attacks = [];
    private int _attackSequence;
    private CancellationTokenSource? _cancellation;
    private AppState? _appState;
    private string _directory = directory;
    private string _emulatorInstance = "";
    private string _adbSerial = "";
    private DateTime? _startedAt;
    private VillageResources? _resources;
    private int _status = (int)ProfileStatus.Stopped;
    private bool _stopRequested;

    public readonly string Name = name;

    public string Directory
    {
        get
        {
            lock (_gate)
            {
                return _directory;
            }
        }
    }

    public string EmulatorInstance
    {
        get
        {
            lock (_gate)
            {
                return _emulatorInstance;
            }
        }
    }

    public string AdbSerial
    {
        get
        {
            lock (_gate)
            {
                return _adbSerial;
            }
        }
    }

    public DateTime? StartedAt
    {
        get
        {
            lock (_gate)
            {
                return _startedAt;
            }
        }
    }

    public VillageResources? Resources
    {
        get
        {
            lock (_gate)
            {
                return _resources;
            }
        }
    }

    public ProfileStatus Status => (ProfileStatus)Volatile.Read(ref _status);

    public bool IsRunning =>
        Status is ProfileStatus.Running or ProfileStatus.Paused or ProfileStatus.Stopping;

    public event Action<ProfileSession, string>? LineReceived;

    public event Action<ProfileSession>? Finished;

    public event Action<ProfileSession>? CycleReturnedHome;

    public event Action<ProfileSession>? ResourcesUpdated;

    public event Action<ProfileSession, AttackLogEntry>? AttackLogged;

    public bool Start(AppConfig config, string profileDirectory, string adbPath, string adbSerial)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);
        ArgumentNullException.ThrowIfNull(adbPath);
        ArgumentNullException.ThrowIfNull(adbSerial);

        if (IsRunning)
        {
            return false;
        }

        var emulatorInstance = config.EmulatorInstance;
        var logger = new Logger(
            Path.Combine(profileDirectory, ProfileManager.LogsDirectoryName),
            config.LogRetentionDays,
            config.LogMaxSizeMb,
            AddLine
        );
        var cts = new CancellationTokenSource();
        var appState = new AppState();
        var started = false;
        lock (_gate)
        {
            if (!IsRunning)
            {
                _directory = profileDirectory;
                _emulatorInstance = emulatorInstance;
                _adbSerial = adbSerial;
                _startedAt = DateTime.UtcNow;
                _stopRequested = false;
                _cancellation = cts;
                _appState = appState;
                SetStatus(ProfileStatus.Running);
                started = true;
            }
        }

        if (!started)
        {
            cts.Dispose();
            logger.Dispose();
            return false;
        }

        AddGuiLine("INFO", $"Starting profile '{Name}'");
        _ = Task.Run(() =>
            RunGuardedAsync(config, logger, appState, adbPath, adbSerial, cts.Token)
        );
        return true;
    }

    public bool Pause()
    {
        lock (_gate)
        {
            if (Status != ProfileStatus.Running)
            {
                return false;
            }

            _appState?.Pause();
            SetStatus(ProfileStatus.Paused);
        }

        AddGuiLine("INFO", "Pause requested (will pause at the next screen check)");
        return true;
    }

    public bool Resume()
    {
        lock (_gate)
        {
            if (Status != ProfileStatus.Paused)
            {
                return false;
            }

            _appState?.Resume();
            SetStatus(ProfileStatus.Running);
        }

        AddGuiLine("INFO", "Resumed profile");
        return true;
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (!IsRunning || Status == ProfileStatus.Stopping)
            {
                return;
            }

            _stopRequested = true;
            SetStatus(ProfileStatus.Stopping);
            // Wake a paused run first so its pause wait can observe cancellation.
            _appState?.Resume();
            cts = _cancellation;
        }

        AddGuiLine("INFO", "Stop requested");
        CancelQuietly(cts);
    }

    public void AddLine(string line)
    {
        lock (_gate)
        {
            _lines.Enqueue(line);
            while (_lines.Count > MaxBufferedLines)
            {
                _lines.Dequeue();
            }
        }

        try
        {
            LineReceived?.Invoke(this, line);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // UI teardown must never fault a bot run.
        }
    }

    public void AddAttack(MatchMode? baseMode, EndBattleResult report)
    {
        ArgumentNullException.ThrowIfNull(report);
        AttackLogEntry entry;
        lock (_gate)
        {
            entry = new AttackLogEntry(++_attackSequence, DateTime.Now, baseMode, report);
            _attacks.Enqueue(entry);
            while (_attacks.Count > MaxBufferedAttacks)
            {
                _attacks.Dequeue();
            }
        }

        try
        {
            AttackLogged?.Invoke(this, entry);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // UI teardown must never fault a bot run.
        }
    }

    public void ClearLines()
    {
        lock (_gate)
        {
            _lines.Clear();
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            _appState?.Resume();
            cts = _cancellation;
        }

        CancelQuietly(cts);
    }

    public IReadOnlyList<string> SnapshotLines()
    {
        lock (_gate)
        {
            return [.. _lines];
        }
    }

    public IReadOnlyList<AttackLogEntry> SnapshotAttacks()
    {
        lock (_gate)
        {
            return [.. _attacks];
        }
    }

    private static void CancelQuietly(CancellationTokenSource? cts)
    {
        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Run already finished and disposed its token.
        }
    }

    private void AddGuiLine(string level, string message) =>
        AddLine(Logger.FormatEntry(level, message));

    private void RaiseCycleReturnedHome()
    {
        ClearLines();
        try
        {
            CycleReturnedHome?.Invoke(this);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // UI teardown must not fault a bot run.
        }
    }

    private void UpdateResources(VillageResources resources)
    {
        lock (_gate)
        {
            _resources = resources;
        }

        try
        {
            ResourcesUpdated?.Invoke(this);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // UI teardown must not fault a bot run.
        }
    }

    private async Task RunGuardedAsync(
        AppConfig config,
        Logger logger,
        AppState appState,
        string adbPath,
        string adbSerial,
        CancellationToken cancellationToken
    )
    {
        var exitCode = 1;
        try
        {
            exitCode = await WorkflowRunner
                .RunProfileAsync(
                    logger,
                    config,
                    runOnce: false,
                    builderBase: config.BuilderBase,
                    cancellationToken,
                    appState,
                    adbPathOverride: adbPath,
                    serialOverride: adbSerial,
                    onCycleReturnedHome: RaiseCycleReturnedHome,
                    onVillageResourcesUpdated: UpdateResources,
                    onAttackLogged: AddAttack
                )
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.Error("Profile run crashed unexpectedly", ex);
        }
        finally
        {
            logger.Dispose();
        }

        CancellationTokenSource? cts;
        bool stopRequested;
        lock (_gate)
        {
            cts = _cancellation;
            _cancellation = null;
            _appState = null;
            stopRequested = _stopRequested;
            SetStatus(
                stopRequested || exitCode == 0 ? ProfileStatus.Stopped : ProfileStatus.Failed
            );
        }

        cts?.Dispose();

        if (stopRequested)
        {
            AddGuiLine("INFO", "Profile stopped");
        }
        else if (exitCode == 0)
        {
            AddGuiLine("INFO", "Profile finished");
        }
        else
        {
            AddGuiLine("ERROR", $"Profile exited with code {exitCode}");
        }

        RaiseFinished();
    }

    private void SetStatus(ProfileStatus status) => Volatile.Write(ref _status, (int)status);

    private void RaiseFinished()
    {
        try
        {
            Finished?.Invoke(this);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // UI teardown must not fault the run.
        }
    }
}

internal enum StartResult
{
    Started,
    AlreadyRunning,
    LoadFailed,
    Conflict,
    NotStarted,
}

internal readonly record struct StartOutcome(
    StartResult Result,
    string Message,
    ProfileSession Session
);

internal enum CreateProfileResult
{
    Created,
    Duplicate,
    Error,
}

internal readonly record struct CreateProfileOutcome(
    CreateProfileResult Result,
    string Name,
    string Message
);

internal readonly record struct ActionState(
    bool CanStartAny,
    bool ShowStopAll,
    bool AnyRunning,
    bool AnyPaused
);

internal sealed class ProfileController : IDisposable
{
    private readonly Dictionary<string, ProfileSession> _sessions = new(
        StringComparer.OrdinalIgnoreCase
    );
    private readonly Action<ProfileSession> _onFinished;
    private readonly Action<ProfileSession>? _onResourcesUpdated;

    public ProfileController(
        Action<ProfileSession> onFinished,
        Action<ProfileSession>? onResourcesUpdated = null
    )
    {
        _onFinished = onFinished;
        _onResourcesUpdated = onResourcesUpdated;
    }

    public IReadOnlyCollection<ProfileSession> Sessions => _sessions.Values;

    public static IReadOnlyList<string> ProfileNames => ProfileManager.ListProfiles();

    public static string ReadConfiguredInstance(string name)
    {
        var path = Path.Combine(ProfileManager.DirectoryFor(name), ProfileManager.ConfigFileName);
        if (!File.Exists(path))
        {
            return "";
        }

        try
        {
            return ConfigManager.Load(path).EmulatorInstance;
        }
        catch (Exception)
        {
            // A malformed profile must not make the list unreadable.
            return "";
        }
    }

    public static bool TryOpenFolder(string? name, out string error) =>
        Utilities.TryOpen(
            name is not null ? ProfileManager.DirectoryFor(name) : null,
            "profile folder",
            out error
        );

    public ProfileSession GetOrCreate(string name)
    {
        if (_sessions.TryGetValue(name, out var existing))
        {
            return existing;
        }

        var session = new ProfileSession(name, ProfileManager.DirectoryFor(name));
        session.Finished += _onFinished;
        if (_onResourcesUpdated is not null)
        {
            session.ResourcesUpdated += _onResourcesUpdated;
        }
        _sessions[name] = session;
        return session;
    }

    public bool TryGetSession(string name, [NotNullWhen(true)] out ProfileSession? session)
    {
        if (_sessions.TryGetValue(name, out var found))
        {
            session = found;
            return true;
        }

        session = null;
        return false;
    }

    public StartOutcome Start(string name)
    {
        var session = GetOrCreate(name);
        if (session.IsRunning)
        {
            return new(
                StartResult.AlreadyRunning,
                $"Profile '{name}' is already running.",
                session
            );
        }

        AppConfig config;
        string profileDirectory;
        string adbPath;
        string adbSerial;
        List<string> warnings = [];
        try
        {
            (config, profileDirectory, adbPath, adbSerial) = WorkflowRunner.LoadResolved(
                name,
                warnings.Add
            );
        }
        catch (Exception ex)
        {
            session.AddLine(
                Logger.FormatEntry("ERROR", $"Couldn't load profile '{name}': {ex.Message}")
            );
            return new(StartResult.LoadFailed, $"'{name}' did not start: {ex.Message}", session);
        }

        foreach (var warning in warnings)
        {
            session.AddLine(Logger.FormatEntry("WARN", warning));
        }

        var conflict = FindConflict(name, config.EmulatorInstance, adbSerial);
        if (conflict is not null)
        {
            var message =
                $"Profile '{conflict.Name}' is already running with emulator instance "
                + $"'{conflict.EmulatorInstance}' / serial '{conflict.AdbSerial}'. "
                + "Two profiles cannot drive the same emulator. Stop it first, or give this profile its own instance.";
            session.AddLine(Logger.FormatEntry("WARN", $"Refused to start: {message}"));
            return new(StartResult.Conflict, message, session);
        }

        if (!session.Start(config, profileDirectory, adbPath, adbSerial))
        {
            return new(
                StartResult.NotStarted,
                $"'{name}' did not start. See its Log tab.",
                session
            );
        }

        return new(
            StartResult.Started,
            $"Started '{name}'. Editing is locked until it stops.",
            session
        );
    }

    public bool Stop(string name)
    {
        if (_sessions.TryGetValue(name, out var session) && session.IsRunning)
        {
            session.Stop();
            return true;
        }

        return false;
    }

    public bool StopAll()
    {
        var stoppedAny = false;
        foreach (var session in _sessions.Values)
        {
            if (session.IsRunning)
            {
                session.Stop();
                stoppedAny = true;
            }
        }

        return stoppedAny;
    }

    public void PauseAll()
    {
        foreach (var session in _sessions.Values)
        {
            session.Pause();
        }
    }

    public void ResumeAll()
    {
        foreach (var session in _sessions.Values)
        {
            session.Resume();
        }
    }

    public ActionState GetActionState(IReadOnlyList<string> profileNames)
    {
        var anyRunning = false;
        var anyPaused = false;
        var anyStopping = false;
        foreach (var session in _sessions.Values)
        {
            switch (session.Status)
            {
                case ProfileStatus.Running:
                    anyRunning = true;
                    break;
                case ProfileStatus.Paused:
                    anyPaused = true;
                    break;
                case ProfileStatus.Stopping:
                    anyStopping = true;
                    break;
            }
        }

        var anyActive = anyRunning || anyPaused || anyStopping;
        var canStartAny = false;
        foreach (var name in profileNames)
        {
            if (!IsRunning(name))
            {
                canStartAny = true;
                break;
            }
        }

        return new ActionState(canStartAny, anyActive, anyRunning, anyPaused);
    }

    public bool IsRunning(string name) =>
        _sessions.TryGetValue(name, out var session) && session.IsRunning;

    public static bool IsNameTaken(string rawName, out string sanitizedName)
    {
        var sanitized = ProfileManager.SanitizeName(rawName);
        sanitizedName = sanitized;
        return ProfileNames.Any(existing =>
            string.Equals(existing, sanitized, StringComparison.OrdinalIgnoreCase)
        );
    }

    public static CreateProfileOutcome Create(string rawName)
    {
        if (IsNameTaken(rawName, out var name))
        {
            return new(
                CreateProfileResult.Duplicate,
                name,
                $"A profile named '{name}' already exists."
            );
        }

        try
        {
            ProfileManager.Load(name, updateDefaultProfile: false);
            return new(
                CreateProfileResult.Created,
                name,
                $"Created profile '{name}' with a default config.ini. Edit it, then Start."
            );
        }
        catch (Exception ex)
        {
            return new(
                CreateProfileResult.Error,
                name,
                $"Could not create profile '{name}': {ex.Message}"
            );
        }
    }

    public void Dispose()
    {
        foreach (var session in _sessions.Values)
        {
            session.Finished -= _onFinished;
            if (_onResourcesUpdated is not null)
            {
                session.ResourcesUpdated -= _onResourcesUpdated;
            }
            session.Dispose();
        }

        _sessions.Clear();
    }

    private ProfileSession? FindConflict(string name, string emulatorInstance, string adbSerial)
    {
        foreach (var other in _sessions.Values)
        {
            if (
                !other.IsRunning
                || string.Equals(other.Name, name, StringComparison.OrdinalIgnoreCase)
            )
            {
                continue;
            }

            var sameInstance =
                emulatorInstance.Length > 0
                && string.Equals(
                    other.EmulatorInstance,
                    emulatorInstance,
                    StringComparison.OrdinalIgnoreCase
                );
            var sameSerial =
                adbSerial.Length > 0
                && string.Equals(other.AdbSerial, adbSerial, StringComparison.OrdinalIgnoreCase);
            if (sameInstance || sameSerial)
            {
                return other;
            }
        }

        return null;
    }
}
