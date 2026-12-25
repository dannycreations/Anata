using System.ComponentModel;
using Anata.Gui.Config;
using Anata.Gui.Debug;
using Anata.Gui.Log;
using Anata.Gui.Profile;
using Anata.Gui.Theme;

namespace Anata.Gui;

internal sealed class MainView : UserControl
{
    private const int SidebarWidth = 220;

    private readonly Container _components = new();
    private readonly ToolTip _tips;
    private readonly Label _statusText;
    private readonly Button _startStopButton;
    private readonly Button _pauseButton;
    private readonly Button _startStopAllButton;
    private readonly Button _pauseResumeAllButton;
    private readonly TabControl _tabs;
    private readonly LogView _logView;

    public event EventHandler? StartStopRequested;

    public event EventHandler? PauseResumeRequested;

    public event EventHandler? StartStopAllRequested;

    public event EventHandler? PauseResumeAllRequested;

    public MainView(
        ProfileView profileView,
        LogView logView,
        ConfigView configView,
        DebugView debugView
    )
    {
        ArgumentNullException.ThrowIfNull(profileView);
        ArgumentNullException.ThrowIfNull(logView);
        ArgumentNullException.ThrowIfNull(configView);
        ArgumentNullException.ThrowIfNull(debugView);

        _tips = new ToolTip(_components);
        _logView = logView;
        BackColor = ClassicTheme.Face;
        Font = ClassicTheme.UiFont;

        profileView.Dock = DockStyle.Fill;
        profileView.Margin = Padding.Empty;

        _tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Font = ClassicTheme.UiFont,
            Margin = new Padding(8, 0, 0, 0),
        };
        _tips.SetToolTip(_tabs, "Log, Config, and Debug act on the selected profile only.");
        _tabs.TabPages.Add(logView);
        _tabs.TabPages.Add(configView);
        _tabs.TabPages.Add(debugView);

        var statusGroup = ClassicTheme.MakeGroupBox(
            _tips,
            "Status",
            "Elapsed running time of the selected profile."
        );
        statusGroup.Dock = DockStyle.Fill;
        statusGroup.Margin = new Padding(0, 6, 0, 0);

        _statusText = ClassicTheme.MakeLabel(_tips, "-");
        _statusText.AutoSize = false;
        _statusText.AutoEllipsis = true;
        _statusText.Dock = DockStyle.Fill;
        _statusText.TextAlign = ContentAlignment.MiddleLeft;
        _statusText.Padding = new Padding(8, 2, 8, 5);
        statusGroup.Controls.Add(_statusText);

        var controlsGroup = ClassicTheme.MakeGroupBox(_tips, "Controls");
        controlsGroup.Dock = DockStyle.Fill;
        controlsGroup.Margin = new Padding(0, 6, 0, 0);

        var controlsGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2,
            Padding = new Padding(8, 2, 8, 6),
        };
        controlsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        controlsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        controlsGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        controlsGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));

        _startStopButton = MakeRunButton(
            "Start",
            "Start the selected profile in the background, or stop it while it is running. Other profiles keep running either way.",
            new Padding(0, 0, 3, 2),
            () => StartStopRequested?.Invoke(this, EventArgs.Empty)
        );
        _pauseButton = MakeRunButton(
            "Pause",
            "Pause the selected running profile at its next screen check, or resume it. The profile stays loaded; nothing is closed.",
            new Padding(3, 0, 0, 2),
            () => PauseResumeRequested?.Invoke(this, EventArgs.Empty)
        );
        _startStopAllButton = MakeRunButton(
            "Start All",
            "Start every profile that is not running, or stop every profile once all profiles are running or paused. Profiles sharing an emulator instance or ADB serial with a running one are refused and noted in their log.",
            new Padding(0, 2, 3, 0),
            () => StartStopAllRequested?.Invoke(this, EventArgs.Empty)
        );
        _pauseResumeAllButton = MakeRunButton(
            "Pause All",
            "Pause every running profile at its next screen check, or resume every paused profile. Profiles stay loaded; nothing is closed.",
            new Padding(3, 2, 0, 0),
            () => PauseResumeAllRequested?.Invoke(this, EventArgs.Empty)
        );

        controlsGrid.Controls.Add(_startStopButton, 0, 0);
        controlsGrid.Controls.Add(_pauseButton, 1, 0);
        controlsGrid.Controls.Add(_startStopAllButton, 0, 1);
        controlsGrid.Controls.Add(_pauseResumeAllButton, 1, 1);
        controlsGroup.Controls.Add(controlsGrid);

        var sidebar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Margin = Padding.Empty,
        };
        sidebar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        sidebar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));
        sidebar.Controls.Add(profileView, 0, 0);
        sidebar.Controls.Add(statusGroup, 0, 1);
        sidebar.Controls.Add(controlsGroup, 0, 2);

        var mainLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
        };
        mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SidebarWidth));
        mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        mainLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        mainLayout.Controls.Add(sidebar, 0, 0);
        mainLayout.Controls.Add(_tabs, 1, 0);

        var rootPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = ClassicTheme.Face,
            Padding = new Padding(8),
        };
        rootPanel.Controls.Add(mainLayout);
        Controls.Add(rootPanel);
    }

    public void FocusLogTab() => _tabs.SelectedTab = _logView;

    public void UpdateStatus(string elapsedText) => _statusText.Text = elapsedText;

    public void UpdateButtons(ActionButtonsSnapshot snapshot)
    {
        _startStopButton.Text = snapshot.StartStopText;
        _startStopButton.Enabled = snapshot.StartStopEnabled;
        _pauseButton.Text = snapshot.PauseText;
        _pauseButton.Enabled = snapshot.PauseEnabled;
        _startStopAllButton.Text = snapshot.StartStopAllText;
        _startStopAllButton.Enabled = snapshot.StartStopAllEnabled;
        _pauseResumeAllButton.Text = snapshot.PauseResumeAllText;
        _pauseResumeAllButton.Enabled = snapshot.PauseResumeAllEnabled;
    }

    public void ShowMessage(string message, MessageBoxIcon icon) =>
        MessageBox.Show(FindForm(), message, "Anata", MessageBoxButtons.OK, icon);

    public bool ConfirmYesNo(string message) =>
        MessageBox.Show(
            FindForm(),
            message,
            "Anata",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question
        ) == DialogResult.Yes;

    public DialogResult ConfirmUnsavedChanges(
        string name,
        string actionVerb,
        string noOption,
        string cancelOption
    ) =>
        MessageBox.Show(
            FindForm(),
            $"Profile '{name}' has unsaved config changes.\n\n"
                + $"Yes: save them, then {actionVerb}.\n"
                + $"No: {noOption}.\n"
                + $"Cancel: {cancelOption}.",
            "Anata",
            MessageBoxButtons.YesNoCancel,
            MessageBoxIcon.Question
        );

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _components.Dispose();
        }

        base.Dispose(disposing);
    }

    private Button MakeRunButton(string text, string tip, Padding margin, Action onClick)
    {
        var button = ClassicTheme.MakeButton(_tips, text, tip);
        button.Dock = DockStyle.Fill;
        button.Margin = margin;
        button.Click += (_, _) => onClick();
        return button;
    }
}
