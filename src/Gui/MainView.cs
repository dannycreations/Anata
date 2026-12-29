using Anata.Gui.Config;
using Anata.Gui.Debug;
using Anata.Gui.Log;
using Anata.Gui.Profile;
using Anata.Gui.Stats;
using Anata.Gui.Theme;
using Anata.Workflow;

namespace Anata.Gui;

internal sealed class MainView : UserControl
{
    private const int SidebarWidth = 220;
    private const int StatusRowHeight = 136;
    private const int ControlsRowHeight = 84;

    private readonly ToolTip _tips = new();
    private readonly TableLayoutPanel _statusGrid;
    private readonly Panel _darkElixirCell;
    private readonly Panel _elapsedCell;
    private readonly Label _goldText;
    private readonly Label _elixirText;
    private readonly Label _darkElixirText;
    private readonly Label _gemsText;
    private readonly Label _buildersText;
    private readonly Label _elapsedText;
    private readonly Button _startStopButton;
    private readonly Button _pauseButton;
    private readonly Button _startStopAllButton;
    private readonly Button _pauseResumeAllButton;
    private readonly TabControl _tabs;
    private readonly LogView _logView;
    private readonly TabPage _statsView;
    private bool _showingDarkElixir = true;
    private bool _statusInitialized;
    private VillageResources? _lastResources;

    public event EventHandler? StartStopRequested;

    public event EventHandler? PauseResumeRequested;

    public event EventHandler? StartStopAllRequested;

    public event EventHandler? PauseResumeAllRequested;

    public event EventHandler? TabChanged;

    public bool IsStatsSelected => ReferenceEquals(_tabs.SelectedTab, _statsView);

    public MainView(
        ProfileView profileView,
        LogView logView,
        ConfigView configView,
        StatsView statsView,
        DebugView debugView
    )
    {
        ArgumentNullException.ThrowIfNull(profileView);
        ArgumentNullException.ThrowIfNull(logView);
        ArgumentNullException.ThrowIfNull(configView);
        ArgumentNullException.ThrowIfNull(statsView);
        ArgumentNullException.ThrowIfNull(debugView);

        _logView = logView;
        _statsView = statsView;
        BackColor = ClassicTheme.Face;
        Font = ClassicTheme.UiFont;
        DoubleBuffered = true;

        profileView.Dock = DockStyle.Fill;
        profileView.Margin = Padding.Empty;

        _tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Font = ClassicTheme.UiFont,
            Margin = new Padding(8, 0, 0, 0),
        };
        _tips.SetToolTip(_tabs, "Log, Config, Stats, and Debug act on the selected profile only.");
        _tabs.TabPages.Add(logView);
        _tabs.TabPages.Add(configView);
        _tabs.TabPages.Add(statsView);
        _tabs.TabPages.Add(debugView);
        _tabs.SelectedIndexChanged += (_, _) => TabChanged?.Invoke(this, EventArgs.Empty);

        var statusGroup = ClassicTheme.MakeGroupBox(
            _tips,
            "Status",
            "Village resources and elapsed running time of the selected profile."
        );
        statusGroup.Dock = DockStyle.Fill;
        statusGroup.Margin = new Padding(0, 6, 0, 0);

        _statusGrid = ClassicTheme.MakeTableLayoutPanel();
        _statusGrid.Dock = DockStyle.Fill;
        _statusGrid.ColumnCount = 2;
        _statusGrid.RowCount = 3;
        _statusGrid.Padding = new Padding(8, 2, 8, 4);
        _statusGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _statusGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _statusGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / 3f));
        _statusGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / 3f));
        _statusGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / 3f));

        (_, _goldText) = AddStatusCell(_statusGrid, 0, 0, "Gold", "Gold on the main screen.");
        (_, _elixirText) = AddStatusCell(_statusGrid, 0, 1, "Elixir", "Elixir on the main screen.");
        (_darkElixirCell, _darkElixirText) = AddStatusCell(
            _statusGrid,
            0,
            2,
            "Dark Elixir",
            "Dark Elixir on the main screen ('-' when unreadable)."
        );
        (_, _gemsText) = AddStatusCell(_statusGrid, 1, 0, "Gems", "Gems on the main screen.");
        (_, _buildersText) = AddStatusCell(
            _statusGrid,
            1,
            1,
            "Builders",
            "Free / total builders on the main screen."
        );
        (_elapsedCell, _elapsedText) = AddStatusCell(
            _statusGrid,
            1,
            2,
            "Elapsed",
            "Elapsed running time of the selected profile."
        );
        statusGroup.Controls.Add(_statusGrid);

        var controlsGroup = ClassicTheme.MakeGroupBox(_tips, "Controls");
        controlsGroup.Dock = DockStyle.Fill;
        controlsGroup.Margin = new Padding(0, 6, 0, 0);

        var controlsGrid = ClassicTheme.MakeTableLayoutPanel();
        controlsGrid.Dock = DockStyle.Fill;
        controlsGrid.ColumnCount = 2;
        controlsGrid.RowCount = 2;
        controlsGrid.Padding = new Padding(8, 2, 8, 6);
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
            "Stop every running or paused profile, or start every profile that is not running when none are active. Profiles sharing an emulator instance or ADB serial with a running one are refused and noted in their log.",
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

        var sidebar = ClassicTheme.MakeTableLayoutPanel();
        sidebar.Dock = DockStyle.Fill;
        sidebar.ColumnCount = 1;
        sidebar.RowCount = 3;
        sidebar.Margin = Padding.Empty;
        sidebar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        sidebar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, StatusRowHeight));
        sidebar.RowStyles.Add(new RowStyle(SizeType.Absolute, ControlsRowHeight));
        sidebar.Controls.Add(profileView, 0, 0);
        sidebar.Controls.Add(statusGroup, 0, 1);
        sidebar.Controls.Add(controlsGroup, 0, 2);

        var mainLayout = ClassicTheme.MakeTableLayoutPanel();
        mainLayout.Dock = DockStyle.Fill;
        mainLayout.ColumnCount = 2;
        mainLayout.RowCount = 1;
        mainLayout.Margin = Padding.Empty;
        mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SidebarWidth));
        mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        mainLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        mainLayout.Controls.Add(sidebar, 0, 0);
        mainLayout.Controls.Add(_tabs, 1, 0);

        var rootPanel = ClassicTheme.MakePanel();
        rootPanel.Dock = DockStyle.Fill;
        rootPanel.BackColor = ClassicTheme.Face;
        rootPanel.Padding = new Padding(8);
        rootPanel.Controls.Add(mainLayout);
        Controls.Add(rootPanel);
    }

    public void FocusLogTab() => _tabs.SelectedTab = _logView;

    public void UpdateStatus(VillageResources? resources, string elapsedText)
    {
        if (!_statusInitialized || !Equals(_lastResources, resources))
        {
            _statusInitialized = true;
            _lastResources = resources;
            _goldText.Text = VillageResources.FormatAmount(resources?.Gold);
            _elixirText.Text = VillageResources.FormatAmount(resources?.Elixir);
            _darkElixirText.Text = VillageResources.FormatAmount(resources?.DarkElixir);
            _gemsText.Text = VillageResources.FormatAmount(resources?.Gems);
            _buildersText.Text = VillageResources.FormatBuilders(resources?.Builders);
            ApplyStatusLayout(resources?.HasDarkElixir != false);
        }

        _elapsedText.Text = elapsedText;
    }

    public void UpdateElapsed(string elapsedText) => _elapsedText.Text = elapsedText;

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
            _tips.Dispose();
        }

        base.Dispose(disposing);
    }

    private void ApplyStatusLayout(bool showDarkElixir)
    {
        if (_showingDarkElixir == showDarkElixir)
        {
            return;
        }

        _showingDarkElixir = showDarkElixir;
        _statusGrid.SuspendLayout();
        try
        {
            if (showDarkElixir)
            {
                _statusGrid.SetCellPosition(
                    _darkElixirCell,
                    new TableLayoutPanelCellPosition(0, 2)
                );
                _statusGrid.SetCellPosition(_elapsedCell, new TableLayoutPanelCellPosition(1, 2));
                _elapsedCell.Margin = new Padding(4, 0, 0, 0);
                _darkElixirCell.Visible = true;
            }
            else
            {
                _darkElixirCell.Visible = false;
                _statusGrid.SetCellPosition(_elapsedCell, new TableLayoutPanelCellPosition(0, 2));
                _elapsedCell.Margin = new Padding(0, 0, 4, 0);
                _statusGrid.SetCellPosition(
                    _darkElixirCell,
                    new TableLayoutPanelCellPosition(1, 2)
                );
            }
        }
        finally
        {
            _statusGrid.ResumeLayout();
        }
    }

    private (Panel Cell, Label Value) AddStatusCell(
        TableLayoutPanel grid,
        int column,
        int row,
        string caption,
        string tip
    )
    {
        var cell = ClassicTheme.MakePanel();
        cell.Dock = DockStyle.Fill;
        cell.Margin = column == 0 ? new Padding(0, 0, 4, 0) : new Padding(4, 0, 0, 0);

        var value = ClassicTheme.MakeLabel(_tips, "-", tip);
        value.AutoSize = false;
        value.AutoEllipsis = true;
        value.Dock = DockStyle.Fill;
        value.TextAlign = ContentAlignment.TopLeft;
        value.Margin = Padding.Empty;

        var header = ClassicTheme.MakeLabel(_tips, caption, tip);
        header.AutoSize = false;
        header.AutoEllipsis = true;
        header.Dock = DockStyle.Top;
        header.Height = 14;
        header.TextAlign = ContentAlignment.BottomLeft;
        header.ForeColor = ClassicTheme.MutedText;
        header.Margin = Padding.Empty;

        // Add Fill before Top so WinForms docks the caption above the value.
        cell.Controls.Add(value);
        cell.Controls.Add(header);
        grid.Controls.Add(cell, column, row);
        return (cell, value);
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
