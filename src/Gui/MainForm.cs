using System.ComponentModel;
using Anata.Core;
using Anata.Gui.Config;
using Anata.Gui.Debug;
using Anata.Gui.Log;
using Anata.Gui.Profile;
using Anata.Gui.Stats;
using Anata.Gui.Theme;

namespace Anata.Gui;

internal sealed class MainForm : Form
{
    private const int FormWidth = 920;
    private const int FormHeight = 600;
    private const int WsExComposited = 0x02000000;

    private readonly Container _components = new();
    private readonly System.Windows.Forms.Timer _timer;
    private readonly MainController _controller;
    private readonly ProfileView _profileView;
    private readonly LogView _logView;
    private readonly ConfigView _configView;
    private readonly StatsView _statsView;
    private readonly DebugView _debugView;
    private readonly MainView _view;
    private bool _suppressDirtyRefresh;
    private bool _wasMinimized;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WsExComposited;
            return cp;
        }
    }

    internal static async Task<int> RunGui(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return 0;
        }

        var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var formReady = new ManualResetEventSlim(false);
        MainForm? form = null;

        var thread = new Thread(() =>
        {
            try
            {
                Application.SetHighDpiMode(HighDpiMode.DpiUnaware);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var createdForm = new MainForm();
                Volatile.Write(ref form, createdForm);
                createdForm.HandleCreated += (_, _) => formReady.Set();

                Application.Run(createdForm);
                tcs.TrySetResult(0);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
            finally
            {
                formReady.Set();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = false;
        thread.Start();

        await using var registration = cancellationToken.Register(() =>
        {
            try
            {
                if (formReady.Wait(AppConstants.TimeoutMs, CancellationToken.None))
                {
                    var target = Volatile.Read(ref form);
                    if (target is { IsDisposed: false, IsHandleCreated: true })
                    {
                        target.BeginInvoke(() =>
                        {
                            if (!target.IsDisposed)
                            {
                                target.Close();
                            }
                        });
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                // Window is already gone.
            }
        });

        return await tcs.Task.ConfigureAwait(false);
    }

    public MainForm()
    {
        Text = "Anata";
        Font = ClassicTheme.UiFont;
        BackColor = ClassicTheme.Face;
        DoubleBuffered = true;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        ClientSize = new Size(FormWidth, FormHeight);
        MinimumSize = Size;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Font;

        // Construct and register controllers and views.
        _controller = new MainController(OnSessionFinished, OnResourcesUpdated);
        _profileView = new ProfileView(_controller.Profiles);
        _logView = new LogView(() => _profileView.SelectedName);
        _configView = new ConfigView(_controller.Config);
        _statsView = new StatsView();
        _debugView = new DebugView(
            () => _profileView.SelectedName,
            _controller.Profiles.GetOrCreate
        );
        _view = new MainView(_profileView, _logView, _configView, _statsView, _debugView)
        {
            Dock = DockStyle.Fill,
        };
        Controls.Add(_view);

        _timer = new System.Windows.Forms.Timer(_components) { Interval = AppConstants.Delay3Ms };

        // Wire component events.
        _profileView.SelectionChanged += (_, _) => OnProfileSelected();
        _profileView.DoubleClicked += (_, _) => StartSelected();
        _profileView.NewRequested += (_, _) => NewProfile();
        _profileView.RefreshRequested += (_, _) => RefreshProfiles();
        _profileView.OpenFolderRequested += (_, _) => OpenProfileFolder();

        _configView.SaveRequested += (_, _) =>
        {
            if (SelectedName is { } name)
            {
                SaveConfig(name);
            }
        };
        _configView.ReloadRequested += (_, _) => ReloadConfig();

        _view.StartStopRequested += (_, _) => ToggleStartStop();
        _view.PauseResumeRequested += (_, _) => TogglePauseResume();
        _view.StartStopAllRequested += (_, _) => ToggleStartStopAll();
        _view.PauseResumeAllRequested += (_, _) => TogglePauseResumeAll();
        _view.TabChanged += (_, _) =>
        {
            if (_view.IsStatsSelected && WindowState != FormWindowState.Minimized)
            {
                _statsView.UpdateStats(
                    GetSelectedSession()?.SnapshotStats() ?? StatsSnapshot.Empty
                );
            }
        };

        _controller.Config.DirtyChanged += OnConfigDirtyChanged;
        _timer.Tick += (_, _) => OnTimerTick();
        FormClosing += OnFormClosing;

        RefreshProfileList(preferredName: null);
        _timer.Start();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        var minimized = WindowState == FormWindowState.Minimized;
        if (_wasMinimized && !minimized)
        {
            _wasMinimized = false;
            UpdateStatusPane(GetSelectedSession());
        }
        else
        {
            _wasMinimized = minimized;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _controller.Config.DirtyChanged -= OnConfigDirtyChanged;
            _logView.Detach();
            _controller.Dispose();
            _components.Dispose();
        }

        base.Dispose(disposing);
    }

    private string? SelectedName => _profileView.SelectedName;

    private ProfileSession? GetSelectedSession() =>
        SelectedName is { } name && _controller.Profiles.TryGetSession(name, out var session)
            ? session
            : null;

    private void OnConfigDirtyChanged(object? sender, EventArgs e)
    {
        if (!_suppressDirtyRefresh)
        {
            UpdateActionButtons();
        }
    }

    private void RefreshProfileList(string? preferredName)
    {
        _profileView.Refresh(preferredName);
        LoadSelectedProfile();
    }

    private void RefreshProfiles()
    {
        if (
            !_controller.IsCloseRequested
            && ConfirmUnsavedChanges(
                _controller.SelectedProfileName,
                "refresh",
                "discard them and refresh",
                "do not refresh"
            )
        )
        {
            RefreshProfileList(SelectedName);
        }
    }

    private void LoadSelectedProfile()
    {
        LoadedProfile loaded;
        _suppressDirtyRefresh = true;
        try
        {
            loaded = _controller.LoadProfile(SelectedName);
        }
        finally
        {
            _suppressDirtyRefresh = false;
        }

        _logView.ShowFor(loaded.Session);
        if (loaded.Warnings.Count > 0)
        {
            _logView.AppendWarnings(loaded.Warnings);
        }

        if (loaded.ErrorMessage is not null)
        {
            _view.ShowMessage(loaded.ErrorMessage, MessageBoxIcon.Error);
        }

        _configView.SyncFromController();
        if (SelectedName is { } name)
        {
            _profileView.SetInstance(name, loaded.Config.EmulatorInstance);
        }

        RefreshChrome();
    }

    private void OnSessionFinished(ProfileSession _) =>
        ClassicTheme.RunOnUiThread(this, AfterSessionFinished);

    private void OnResourcesUpdated(ProfileSession session) =>
        ClassicTheme.RunOnUiThread(this, () =>
        {
            if (string.Equals(session.Name, SelectedName, StringComparison.OrdinalIgnoreCase))
            {
                UpdateStatusPane(session);
            }
        });

    private void AfterSessionFinished()
    {
        if (_controller.HandleSessionFinished(_debugView.IsBusy))
        {
            Close();
            return;
        }

        RefreshChrome();
    }

    private void OnTimerTick()
    {
        if (_controller.ShouldCloseOnTick(_debugView.IsBusy))
        {
            _controller.MarkForceClose();
            Close();
            return;
        }

        if (WindowState == FormWindowState.Minimized)
        {
            return;
        }

        if (GetSelectedSession() is { IsRunning: true } session)
        {
            if (_view.IsStatsSelected)
            {
                var stats = session.SnapshotStats();
                _view.UpdateElapsed(MainController.FormatElapsed(stats.Elapsed));
                _statsView.UpdateStats(stats);
            }
            else
            {
                _view.UpdateElapsed(MainController.FormatElapsed(session.SnapshotElapsed()));
            }
        }
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs eventArgs)
    {
        if (_controller.ForceClose)
        {
            return;
        }

        _debugView.BeginShutdown();
        if (_controller.TryBeginClose(_debugView.IsBusy, out var startedClosing))
        {
            return;
        }

        eventArgs.Cancel = true;
        if (startedClosing)
        {
            RefreshChrome();
        }
    }

    private void RefreshChrome()
    {
        _profileView.SyncStatus();
        UpdateActionButtons();
        UpdateStatusPane(GetSelectedSession());
    }

    private void UpdateStatusPane(ProfileSession? session)
    {
        if (WindowState == FormWindowState.Minimized)
        {
            return;
        }

        if (_view.IsStatsSelected)
        {
            var stats = session?.SnapshotStats() ?? StatsSnapshot.Empty;
            _view.UpdateStatus(
                session?.Resources,
                MainController.FormatElapsed(session?.IsRunning == true ? stats.Elapsed : null)
            );
            _statsView.UpdateStats(stats);
        }
        else
        {
            var elapsed = session?.IsRunning == true ? session.SnapshotElapsed() : null;
            _view.UpdateStatus(session?.Resources, MainController.FormatElapsed(elapsed));
        }
    }

    private void UpdateActionButtons()
    {
        var snapshot = _controller.GetActionButtonsSnapshot(
            SelectedName,
            _profileView.ProfileNames
        );
        _profileView.Enabled = snapshot.ControlsEnabled;
        _view.UpdateButtons(snapshot);
        var configTabText = snapshot.ConfigDirty ? "Config *" : "Config";
        if (!string.Equals(_configView.Text, configTabText, StringComparison.Ordinal))
        {
            _configView.Text = configTabText;
        }
        _configView.UpdateState(
            snapshot.ConfigReadOnly,
            snapshot.SaveEnabled,
            snapshot.ReloadEnabled,
            snapshot.ConfigHint
        );
        _debugView.RefreshButtons();
    }

    private void FocusStartedSession(ProfileSession session)
    {
        _view.FocusLogTab();
        _logView.ShowFor(session);
    }

    private void StartSelected()
    {
        var name = SelectedName;
        if (name is null || _controller.IsCloseRequested)
        {
            return;
        }

        if (
            !ConfirmUnsavedChanges(
                name,
                "start",
                "start with the config.ini already on disk",
                "do not start"
            )
        )
        {
            return;
        }

        var outcome = _controller.Profiles.Start(name);
        if (outcome.Result == StartResult.Started)
        {
            if (string.Equals(SelectedName, name, StringComparison.OrdinalIgnoreCase))
            {
                FocusStartedSession(outcome.Session);
            }
        }
        else if (outcome.Result == StartResult.Conflict)
        {
            _view.ShowMessage(outcome.Message, MessageBoxIcon.Warning);
        }

        RefreshChrome();
    }

    private void StartAll()
    {
        if (
            _controller.IsCloseRequested
            || !ConfirmUnsavedChanges(
                SelectedName,
                "start",
                "start with the config.ini already on disk",
                "do not start"
            )
        )
        {
            return;
        }

        if (_controller.StartAll(SelectedName, _profileView.ProfileNames) is { } startedSelected)
        {
            FocusStartedSession(startedSelected);
        }

        RefreshChrome();
    }

    private void ToggleStartStop()
    {
        var name = SelectedName;
        if (_controller.IsCloseRequested || name is null)
        {
            return;
        }

        if (_controller.Profiles.Stop(name))
        {
            RefreshChrome();
            return;
        }

        StartSelected();
    }

    private void TogglePauseResume()
    {
        if (SelectedName is { } name && _controller.TogglePauseResume(name))
        {
            RefreshChrome();
        }
    }

    private void ToggleStartStopAll()
    {
        if (_controller.IsCloseRequested)
        {
            return;
        }

        if (_controller.Profiles.StopAll())
        {
            RefreshChrome();
            return;
        }

        StartAll();
    }

    private void TogglePauseResumeAll()
    {
        if (_controller.TogglePauseResumeAll())
        {
            RefreshChrome();
        }
    }

    private void OnProfileSelected()
    {
        if (_controller.IsCloseRequested)
        {
            return;
        }

        if (
            _controller.ShouldConfirmSwitch(SelectedName, out var previousName)
            && !ConfirmUnsavedChanges(
                previousName,
                "switch",
                "discard them and switch",
                "stay on this profile"
            )
        )
        {
            _profileView.Select(previousName);
            return;
        }

        LoadSelectedProfile();
    }

    private bool ConfirmUnsavedChanges(
        string? name,
        string actionVerb,
        string noOption,
        string cancelOption
    )
    {
        if (name is null || _controller.SelectedConfig is null || !_controller.Config.IsDirty)
        {
            return true;
        }

        return _view.ConfirmUnsavedChanges(name, actionVerb, noOption, cancelOption) switch
        {
            DialogResult.Yes => SaveConfig(name),
            DialogResult.No => true,
            _ => false,
        };
    }

    private void NewProfile()
    {
        if (_controller.IsCloseRequested)
        {
            return;
        }

        using var dialog = new CreateProfileDialog();
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var rawName = dialog.ProfileName;
        if (ProfileController.IsNameTaken(rawName, out var sanitizedName))
        {
            _view.ShowMessage(
                $"A profile named '{sanitizedName}' already exists.",
                MessageBoxIcon.Warning
            );
            return;
        }

        if (
            !ConfirmUnsavedChanges(
                _controller.SelectedProfileName,
                "create and switch to the new profile",
                "discard them and switch",
                "cancel"
            )
        )
        {
            return;
        }

        var result = ProfileController.Create(rawName);
        if (result.Result == CreateProfileResult.Duplicate)
        {
            _view.ShowMessage(result.Message, MessageBoxIcon.Warning);
            return;
        }

        if (result.Result == CreateProfileResult.Error)
        {
            _view.ShowMessage(result.Message, MessageBoxIcon.Error);
            return;
        }

        RefreshProfileList(result.Name);
    }

    private bool SaveConfig(string name)
    {
        SaveConfigResult result;
        _suppressDirtyRefresh = true;
        try
        {
            result = _controller.SaveConfig(name);
        }
        finally
        {
            _suppressDirtyRefresh = false;
        }

        if (!result.Saved)
        {
            if (result.ErrorMessage is not null)
            {
                _view.ShowMessage(
                    result.ErrorMessage,
                    result.IsValidationError ? MessageBoxIcon.Warning : MessageBoxIcon.Error
                );
            }

            return false;
        }

        if (_controller.SelectedConfig is { } config)
        {
            _profileView.SetInstance(name, config.EmulatorInstance);
        }

        RefreshChrome();
        return true;
    }

    private void ReloadConfig()
    {
        var name = SelectedName;
        if (name is null || !_controller.CanReloadConfig(name))
        {
            return;
        }

        if (
            _controller.Config.IsDirty
            && !_view.ConfirmYesNo("Discard unsaved config changes for this profile?")
        )
        {
            return;
        }

        ReloadConfigResult result;
        _suppressDirtyRefresh = true;
        try
        {
            result = _controller.ReloadConfig(name);
        }
        finally
        {
            _suppressDirtyRefresh = false;
        }

        if (result.Config is null)
        {
            _view.ShowMessage(
                result.ErrorMessage ?? "Could not reload config.ini.",
                MessageBoxIcon.Error
            );
            return;
        }

        _logView.AppendWarnings(result.Warnings);
        _configView.SyncFromController();
        _profileView.SetInstance(name, result.Config.EmulatorInstance);
        RefreshChrome();
    }

    private void OpenProfileFolder()
    {
        if (!ProfileController.TryOpenFolder(SelectedName, out var error) && error.Length > 0)
        {
            _view.ShowMessage(error, MessageBoxIcon.Error);
        }
    }
}
