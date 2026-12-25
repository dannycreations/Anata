using Anata.Config;
using Anata.Gui.Config;
using Anata.Gui.Profile;

namespace Anata.Gui;

internal sealed record LoadedProfile(
    AppConfig Config,
    ProfileSession? Session,
    IReadOnlyList<string> Warnings,
    string? ErrorMessage
);

internal readonly record struct SaveConfigResult(
    bool Saved,
    string? ErrorMessage,
    bool IsValidationError = false
);

internal sealed record ReloadConfigResult(
    AppConfig? Config,
    IReadOnlyList<string> Warnings,
    string? ErrorMessage
);

internal readonly record struct ActionButtonsSnapshot(
    bool ControlsEnabled,
    string StartStopText,
    bool StartStopEnabled,
    string PauseText,
    bool PauseEnabled,
    string StartStopAllText,
    bool StartStopAllEnabled,
    string PauseResumeAllText,
    bool PauseResumeAllEnabled,
    bool ConfigReadOnly,
    bool SaveEnabled,
    bool ReloadEnabled,
    string ConfigHint
);

internal sealed class MainController : IDisposable
{
    private const long CloseTimeoutMs = 10_000;

    private readonly ProfileController _profiles;
    private readonly ConfigController _config = new();

    private string? _selectedProfileName;
    private AppConfig? _selectedConfig;
    private bool _closeRequested;
    private bool _forceClose;
    private long _closeDeadlineTick;

    public MainController(Action<ProfileSession> onSessionFinished)
    {
        _profiles = new ProfileController(onSessionFinished);
    }

    public ProfileController Profiles => _profiles;

    public ConfigController Config => _config;

    public string? SelectedProfileName => _selectedProfileName;

    public AppConfig? SelectedConfig => _selectedConfig;

    public bool IsCloseRequested => _closeRequested;

    public bool ForceClose => _forceClose;

    public ProfileSession GetOrCreateSession(string name) => _profiles.GetOrCreate(name);

    public LoadedProfile LoadProfile(string? name)
    {
        _selectedProfileName = name;
        if (name is null)
        {
            _selectedConfig = null;
            var emptyConfig = new AppConfig();
            _config.Load(emptyConfig);
            return new LoadedProfile(emptyConfig, null, [], null);
        }

        var session = _profiles.GetOrCreate(name);
        List<string> warnings = [];
        string? errorMessage = null;
        try
        {
            _selectedConfig = ProfileManager
                .Load(name, updateDefaultProfile: false, warnings.Add)
                .Config;
        }
        catch (Exception ex)
        {
            _selectedConfig = new AppConfig();
            errorMessage = $"Could not load '{name}': {ex.Message}";
        }

        _config.Load(_selectedConfig);
        return new LoadedProfile(_selectedConfig, session, warnings, errorMessage);
    }

    public bool ShouldConfirmSwitch(string? nextName, out string previousName)
    {
        if (
            _selectedProfileName is { } current
            && _selectedConfig is not null
            && !string.Equals(current, nextName, StringComparison.OrdinalIgnoreCase)
        )
        {
            previousName = current;
            return true;
        }

        previousName = "";
        return false;
    }

    public bool CanSaveConfig(string name) => !_closeRequested && !_profiles.IsRunning(name);

    public SaveConfigResult SaveConfig(string name)
    {
        if (_selectedConfig is not { } config || !CanSaveConfig(name))
        {
            return new SaveConfigResult(Saved: false, ErrorMessage: null);
        }

        if (!_config.TryApplyTo(config, out var errors))
        {
            return new SaveConfigResult(
                Saved: false,
                "These values need fixing:\n\n" + string.Join("\n", errors),
                IsValidationError: true
            );
        }

        try
        {
            var path = Path.Combine(
                ProfileManager.DirectoryFor(name),
                ProfileManager.ConfigFileName
            );
            ConfigManager.SaveIfChanged(path, config);
            _config.MarkSaved();
            return new SaveConfigResult(Saved: true, ErrorMessage: null);
        }
        catch (Exception ex)
        {
            return new SaveConfigResult(
                Saved: false,
                $"Could not save config.ini for '{name}': {ex.Message}"
            );
        }
    }

    public bool CanReloadConfig(string? name) =>
        !_closeRequested && name is not null && !_profiles.IsRunning(name);

    public ReloadConfigResult ReloadConfig(string name)
    {
        List<string> warnings = [];
        try
        {
            var config = ProfileManager
                .Load(name, updateDefaultProfile: false, warnings.Add)
                .Config;
            _selectedConfig = config;
            _config.Load(config);
            return new ReloadConfigResult(config, warnings, ErrorMessage: null);
        }
        catch (Exception ex)
        {
            return new ReloadConfigResult(
                Config: null,
                warnings,
                $"Could not reload config.ini for '{name}': {ex.Message}"
            );
        }
    }

    public StartOutcome Start(string name) => _profiles.Start(name);

    public ProfileSession? StartAll(string? selectedName, IReadOnlyList<string> profileNames)
    {
        ProfileSession? startedSelected = null;
        foreach (var name in profileNames)
        {
            if (_profiles.IsRunning(name))
            {
                continue;
            }

            var outcome = _profiles.Start(name);
            if (
                outcome.Result == StartResult.Started
                && string.Equals(name, selectedName, StringComparison.OrdinalIgnoreCase)
            )
            {
                startedSelected = outcome.Session;
            }
        }

        return startedSelected;
    }

    public bool TryStop(string name)
    {
        if (!_profiles.IsRunning(name))
        {
            return false;
        }

        _profiles.Stop(name);
        return true;
    }

    public bool TryStopAll(IReadOnlyList<string> profileNames)
    {
        if (!_profiles.GetActionState(profileNames).ShowStopAll)
        {
            return false;
        }

        _profiles.StopAll();
        return true;
    }

    public bool TogglePauseResume(string name)
    {
        if (_closeRequested || !_profiles.TryGetSession(name, out var session) || session is null)
        {
            return false;
        }

        if (session.Status == ProfileStatus.Paused)
        {
            session.Resume();
            return true;
        }

        if (session.Status == ProfileStatus.Running)
        {
            session.Pause();
            return true;
        }

        return false;
    }

    public bool TogglePauseResumeAll()
    {
        if (_closeRequested)
        {
            return false;
        }

        var anyPaused = false;
        foreach (var session in _profiles.Sessions)
        {
            var status = session.Status;
            if (status == ProfileStatus.Running)
            {
                _profiles.PauseAll();
                return true;
            }

            if (status == ProfileStatus.Paused)
            {
                anyPaused = true;
            }
        }

        if (anyPaused)
        {
            _profiles.ResumeAll();
            return true;
        }

        return false;
    }

    public bool CanCloseNow(bool isDebugBusy) =>
        !isDebugBusy && _profiles.Sessions.All(session => !session.IsRunning);

    public bool ShouldCloseOnTick(bool isDebugBusy) =>
        _closeRequested
        && (CanCloseNow(isDebugBusy) || Environment.TickCount64 >= _closeDeadlineTick);

    public bool IsSelectedSessionRunning(string? selectedName) =>
        selectedName is not null && _profiles.IsRunning(selectedName);

    public bool HandleSessionFinished(bool isDebugBusy)
    {
        if (_closeRequested && CanCloseNow(isDebugBusy))
        {
            _forceClose = true;
            return true;
        }

        return false;
    }

    public bool TryBeginClose(bool isDebugBusy, out bool startedClosing)
    {
        startedClosing = false;
        if (_forceClose || CanCloseNow(isDebugBusy))
        {
            return true;
        }

        if (!_closeRequested)
        {
            _closeRequested = true;
            _closeDeadlineTick = Environment.TickCount64 + CloseTimeoutMs;
            _profiles.StopAll();
            startedClosing = true;
        }

        return false;
    }

    public void MarkForceClose() => _forceClose = true;

    public string GetStatusText(string? selectedName) =>
        selectedName is not null
        && _profiles.TryGetSession(selectedName, out var session)
        && session is { IsRunning: true, StartedAt: { } started }
            ? FormatElapsed(DateTime.Now - started)
            : "-";

    public ActionButtonsSnapshot GetActionButtonsSnapshot(
        string? selectedName,
        IReadOnlyList<string> profileNames
    )
    {
        var hasSelection = selectedName is not null;
        ProfileSession? session = null;
        if (selectedName is not null)
        {
            _profiles.TryGetSession(selectedName, out session);
        }

        var running = session?.IsRunning == true;
        var status = session?.Status;
        var state = _profiles.GetActionState(profileNames);
        var configReadOnly = _closeRequested || !hasSelection || running;
        var isDirty = _config.IsDirty;
        var configHint =
            _closeRequested ? "Closing; stopping active tasks..."
            : running ? "Profile is running; config is locked until it stops."
            : isDirty ? "Unsaved changes. Save, or Reload to discard."
            : "Changes apply on next Start.";

        return new ActionButtonsSnapshot(
            ControlsEnabled: !_closeRequested,
            StartStopText: running ? "Stop" : "Start",
            StartStopEnabled: !_closeRequested && hasSelection && status != ProfileStatus.Stopping,
            PauseText: status == ProfileStatus.Paused ? "Resume" : "Pause",
            PauseEnabled: !_closeRequested
                && hasSelection
                && status is ProfileStatus.Running or ProfileStatus.Paused,
            StartStopAllText: state.ShowStopAll ? "Stop All" : "Start All",
            StartStopAllEnabled: !_closeRequested
                && (state.ShowStopAll ? (state.AnyRunning || state.AnyPaused) : state.CanStartAny),
            PauseResumeAllText: state.AnyPaused && !state.AnyRunning ? "Resume All" : "Pause All",
            PauseResumeAllEnabled: !_closeRequested && (state.AnyRunning || state.AnyPaused),
            ConfigReadOnly: configReadOnly,
            SaveEnabled: !configReadOnly && isDirty,
            ReloadEnabled: !configReadOnly,
            ConfigHint: configHint
        );
    }

    public void Dispose() => _profiles.Dispose();

    private static string FormatElapsed(TimeSpan elapsed)
    {
        var totalSeconds = (long)elapsed.TotalSeconds;
        var hours = totalSeconds / 3600;
        var minutes = totalSeconds % 3600 / 60;
        var seconds = totalSeconds % 60;
        return hours > 0 ? $"{hours}:{minutes:00}:{seconds:00}" : $"{minutes:00}:{seconds:00}";
    }
}
