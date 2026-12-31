using Anata.Gui.Profile;
using Anata.Gui.Theme;

namespace Anata.Gui.Debug;

internal sealed class DebugView : TabPage
{
    private readonly ToolTip _tips = new();
    private readonly List<Button> _debugButtons = [];
    private readonly DebugController _controller;

    private readonly TextBox _debugOutput;
    private readonly TextBox _templateKeyBox;
    private readonly TextBox _tapXBox;
    private readonly TextBox _tapYBox;
    private readonly Button _recordButton;
    private readonly Button _zoomButton;
    private readonly Button _stopDebugButton;

    public bool IsBusy => _controller.IsBusy;

    public DebugView(
        Func<string?> getSelectedProfile,
        Func<string, ProfileSession> getOrCreateSession
    )
        : base("Debug")
    {
        _controller = new DebugController(
            getSelectedProfile,
            getOrCreateSession,
            AppendDebugOutput
        );
        _controller.StateChanged += (_, _) => RefreshButtons();
        BackColor = ClassicTheme.Face;
        DoubleBuffered = true;

        var root = ClassicTheme.MakeTableLayoutPanel();
        root.Dock = DockStyle.Fill;
        root.ColumnCount = 1;
        root.RowCount = 4;
        root.Padding = new Padding(8, 6, 8, 8);
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 242));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        Label hint = ClassicTheme.MakeLabel(
            _tips,
            "Runs on the selected profile's emulator using its saved config.ini (available while running)."
        );
        hint.AutoSize = false;
        hint.AutoEllipsis = true;
        hint.Dock = DockStyle.Fill;
        hint.TextAlign = ContentAlignment.TopLeft;
        hint.ForeColor = ClassicTheme.MutedText;
        hint.Margin = Padding.Empty;
        root.Controls.Add(hint, 0, 0);

        var grid = ClassicTheme.MakeTableLayoutPanel();
        grid.Dock = DockStyle.Fill;
        grid.ColumnCount = 2;
        grid.RowCount = 3;
        grid.Margin = Padding.Empty;
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 108));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 82));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));

        // Row 0: Device | Input
        var (deviceGroup, deviceLayout) = MakeGroupGrid(
            "Device",
            new Padding(0, 0, 4, 4),
            26,
            26,
            23
        );
        AddActionRow(
            deviceLayout,
            0,
            "Check Connection",
            null,
            DebugAction.Connection,
            bottomGap: 3
        );
        AddActionRow(
            deviceLayout,
            1,
            "Screenshot",
            "Capture the emulator screen and save a PNG into this profile's Captures folder.",
            DebugAction.Screenshot,
            bottomGap: 3
        );
        _recordButton = ClassicTheme.MakeButton(
            _tips,
            "Record",
            "Capture lossless PNG frames (pixel-exact to screencap) into a timestamped folder under this profile's Captures directory, skipping duplicate frames. Click again or Stop Action to stop."
        );
        _recordButton.Dock = DockStyle.Fill;
        _recordButton.Margin = Padding.Empty;
        _recordButton.Click += (_, _) => RunAction(DebugAction.Record);
        deviceLayout.Controls.Add(_recordButton, 0, 2);
        grid.Controls.Add(deviceGroup, 0, 0);

        var (inputGroup, inputLayout) = MakeGroupGrid("Input", new Padding(4, 0, 0, 4), 26, 26, 23);
        AddActionRow(
            inputLayout,
            0,
            "Tap Screen Center",
            null,
            DebugAction.TapCenter,
            bottomGap: 3
        );

        var coordsRow = ClassicTheme.MakeTableLayoutPanel();
        coordsRow.Dock = DockStyle.Fill;
        coordsRow.ColumnCount = 5;
        coordsRow.RowCount = 1;
        coordsRow.Margin = new Padding(0, 0, 0, 3);
        coordsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 18));
        coordsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        coordsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 22));
        coordsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        coordsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 82));
        coordsRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        Label xLabel = ClassicTheme.MakeLabel(_tips, "X:");
        xLabel.AutoSize = false;
        xLabel.Dock = DockStyle.Fill;
        xLabel.TextAlign = ContentAlignment.MiddleLeft;
        xLabel.Margin = Padding.Empty;
        coordsRow.Controls.Add(xLabel, 0, 0);

        _tapXBox = ClassicTheme.MakeTextBox(_tips);
        _tapXBox.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _tapXBox.Margin = new Padding(0, 1, 6, 1);
        BindEnterAction(_tapXBox, DebugAction.TapPoint);
        coordsRow.Controls.Add(_tapXBox, 1, 0);

        Label yLabel = ClassicTheme.MakeLabel(_tips, "Y:");
        yLabel.AutoSize = false;
        yLabel.Dock = DockStyle.Fill;
        yLabel.TextAlign = ContentAlignment.MiddleLeft;
        yLabel.Margin = Padding.Empty;
        coordsRow.Controls.Add(yLabel, 2, 0);

        _tapYBox = ClassicTheme.MakeTextBox(_tips);
        _tapYBox.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _tapYBox.Margin = new Padding(0, 1, 6, 1);
        BindEnterAction(_tapYBox, DebugAction.TapPoint);
        coordsRow.Controls.Add(_tapYBox, 3, 0);

        Button tapPointButton = MakeActionButton("Tap Point", null, DebugAction.TapPoint);
        tapPointButton.Dock = DockStyle.Fill;
        tapPointButton.Margin = Padding.Empty;
        coordsRow.Controls.Add(tapPointButton, 4, 0);
        inputLayout.Controls.Add(coordsRow, 0, 1);

        Label inputHint = ClassicTheme.MakeLabel(
            _tips,
            "Coordinates are emulator pixels, origin top-left.",
            "The emulator resolution enforced by the bot config determines the valid range."
        );
        inputHint.AutoSize = false;
        inputHint.AutoEllipsis = true;
        inputHint.Dock = DockStyle.Fill;
        inputHint.TextAlign = ContentAlignment.MiddleLeft;
        inputHint.ForeColor = ClassicTheme.MutedText;
        inputHint.Margin = Padding.Empty;
        inputLayout.Controls.Add(inputHint, 0, 2);
        grid.Controls.Add(inputGroup, 1, 0);

        // Row 1: Vision / OCR | Template Test
        var (visionGroup, visionLayout) = MakeGroupGrid(
            "Vision / OCR",
            new Padding(0, 0, 4, 4),
            26,
            23
        );
        AddActionRow(
            visionLayout,
            0,
            "Read Screen (OCR)",
            "Capture one frame and read the gold, elixir, dark elixir, gems, and builder counts from the village screen.",
            DebugAction.Ocr,
            bottomGap: 3
        );
        AddActionRow(
            visionLayout,
            1,
            "Detect Screens",
            "Test the current frame against the main, home village, builder base, battle, and end-battle detectors and report each result.",
            DebugAction.Detect
        );
        grid.Controls.Add(visionGroup, 0, 1);

        var (templateGroup, templateLayout) = MakeGroupGrid(
            "Template Test",
            new Padding(4, 0, 0, 4),
            26,
            23
        );
        var templateRow = ClassicTheme.MakeTableLayoutPanel();
        templateRow.Dock = DockStyle.Fill;
        templateRow.ColumnCount = 2;
        templateRow.RowCount = 1;
        templateRow.Margin = new Padding(0, 0, 0, 3);
        templateRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        templateRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 102));
        templateRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _templateKeyBox = ClassicTheme.MakeTextBox(_tips);
        _templateKeyBox.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _templateKeyBox.Margin = new Padding(0, 1, 6, 1);
        BindEnterAction(_templateKeyBox, DebugAction.Template);
        templateRow.Controls.Add(_templateKeyBox, 0, 0);

        Button testTemplateButton = MakeActionButton(
            "Test Template",
            "Capture one frame and test whether this template key matches, reporting the center point when found.",
            DebugAction.Template
        );
        testTemplateButton.Dock = DockStyle.Fill;
        testTemplateButton.Margin = Padding.Empty;
        templateRow.Controls.Add(testTemplateButton, 1, 0);
        templateLayout.Controls.Add(templateRow, 0, 0);

        Label templateHint = ClassicTheme.MakeLabel(
            _tips,
            "Key under Assets\\Templates, e.g. Bar_King.",
            "The key is resolved the same way the bot resolves template keys, including variants by base name."
        );
        templateHint.AutoSize = false;
        templateHint.AutoEllipsis = true;
        templateHint.Dock = DockStyle.Fill;
        templateHint.TextAlign = ContentAlignment.MiddleLeft;
        templateHint.ForeColor = ClassicTheme.MutedText;
        templateHint.Margin = Padding.Empty;
        templateLayout.Controls.Add(templateHint, 0, 1);
        grid.Controls.Add(templateGroup, 1, 1);

        // Row 2: Obstacles | Zoom
        var (obstaclesGroup, obstaclesLayout) = MakeGroupGrid(
            "Obstacles",
            new Padding(0, 0, 4, 0),
            23
        );
        AddActionRow(
            obstaclesLayout,
            0,
            "Handle Obstacles",
            "Run the obstacle handler once: dismiss popups, reward windows, and similar interruptions.",
            DebugAction.Obstacles
        );
        grid.Controls.Add(obstaclesGroup, 0, 2);

        var (zoomGroup, zoomLayout) = MakeGroupGrid("Zoom", new Padding(4, 0, 0, 0), 23);
        _zoomButton = AddActionRow(
            zoomLayout,
            0,
            "Zoom Out",
            "Zoom out of the current village. Can be used while recording; the recording keeps capturing the zoom-out.",
            DebugAction.Zoom
        );
        grid.Controls.Add(zoomGroup, 1, 2);

        root.Controls.Add(grid, 0, 1);

        // Initialize output box before wiring the Clear Output handler.
        _debugOutput = ClassicTheme.MakeLogBox();
        _debugOutput.Dock = DockStyle.Fill;
        _debugOutput.Margin = Padding.Empty;

        var outputHeader = ClassicTheme.MakePanel();
        outputHeader.Dock = DockStyle.Fill;
        outputHeader.Margin = new Padding(0, 6, 0, 0);
        outputHeader.BackColor = ClassicTheme.SubtleSurface;
        ClassicTheme.AddHorizontalBorder(outputHeader, top: true);

        var outputHeaderLayout = ClassicTheme.MakeTableLayoutPanel();
        outputHeaderLayout.Dock = DockStyle.Fill;
        outputHeaderLayout.ColumnCount = 3;
        outputHeaderLayout.RowCount = 1;
        outputHeaderLayout.Padding = new Padding(6, 4, 6, 4);
        outputHeaderLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        outputHeaderLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        outputHeaderLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        outputHeaderLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        Label outputLabel = ClassicTheme.MakeLabel(
            _tips,
            "Output",
            "The same lines are appended to the selected profile's log file."
        );
        outputLabel.AutoSize = false;
        outputLabel.Dock = DockStyle.Fill;
        outputLabel.TextAlign = ContentAlignment.MiddleLeft;
        outputLabel.Margin = Padding.Empty;
        outputHeaderLayout.Controls.Add(outputLabel, 0, 0);

        _stopDebugButton = ClassicTheme.MakeButton(
            _tips,
            "Stop Action",
            "Cancel the debug action that is currently running. Only that action is cancelled.",
            90
        );
        _stopDebugButton.Dock = DockStyle.Fill;
        _stopDebugButton.Margin = new Padding(0, 0, 6, 0);
        _stopDebugButton.Enabled = false;
        _stopDebugButton.Click += (_, _) => _controller.CancelAction();
        outputHeaderLayout.Controls.Add(_stopDebugButton, 1, 0);

        Button clearOutputButton = ClassicTheme.MakeButton(
            _tips,
            "Clear Output",
            "Clear this output view only. Logged lines stay in the profile's log file.",
            90
        );
        clearOutputButton.Dock = DockStyle.Fill;
        clearOutputButton.Margin = Padding.Empty;
        clearOutputButton.Click += (_, _) => _debugOutput.Clear();
        outputHeaderLayout.Controls.Add(clearOutputButton, 2, 0);
        outputHeader.Controls.Add(outputHeaderLayout);

        root.Controls.Add(outputHeader, 0, 2);
        root.Controls.Add(_debugOutput, 0, 3);
        Controls.Add(root);
    }

    public void BeginShutdown() => _controller.BeginShutdown();

    private void RefreshButtons()
    {
        var canStartAction = !_controller.IsClosing && !_controller.IsBusy;
        var zoomEnabled =
            !_controller.IsClosing
            && (!_controller.IsBusy || (_controller.IsRecording && !_controller.IsZoomBusy));
        foreach (var button in _debugButtons)
        {
            button.Enabled = ReferenceEquals(button, _zoomButton) ? zoomEnabled : canStartAction;
        }

        _recordButton.Text = _controller.IsRecording ? "Stop Recording" : "Record";
        _recordButton.Enabled =
            !_controller.IsClosing && (!_controller.IsBusy || _controller.IsRecording);
        _stopDebugButton.Enabled = !_controller.IsClosing && _controller.IsBusy;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _controller.BeginShutdown();
            _tips.Dispose();
        }

        base.Dispose(disposing);
    }

    private void RunAction(DebugAction action) =>
        _ = _controller.RequestActionAsync(
            action,
            _templateKeyBox.Text,
            _tapXBox.Text,
            _tapYBox.Text
        );

    private void BindEnterAction(TextBox box, DebugAction action) =>
        box.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                RunAction(action);
            }
        };

    private (GroupBox Group, TableLayoutPanel Layout) MakeGroupGrid(
        string title,
        Padding margin,
        params int[] rowHeights
    )
    {
        GroupBox group = ClassicTheme.MakeGroupBox(_tips, title);
        group.Dock = DockStyle.Fill;
        group.Margin = margin;

        var layout = ClassicTheme.MakeTableLayoutPanel();
        layout.Dock = DockStyle.Fill;
        layout.ColumnCount = 1;
        layout.RowCount = rowHeights.Length;
        layout.Padding = new Padding(8, 2, 8, 4);
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var height in rowHeights)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        }

        group.Controls.Add(layout);
        return (group, layout);
    }

    private Button MakeActionButton(string text, string? tip, DebugAction action)
    {
        Button button = ClassicTheme.MakeButton(_tips, text, tip);
        button.Click += (_, _) => RunAction(action);
        _debugButtons.Add(button);
        return button;
    }

    private Button AddActionRow(
        TableLayoutPanel layout,
        int row,
        string text,
        string? tip,
        DebugAction action,
        int bottomGap = 0
    )
    {
        Button button = MakeActionButton(text, tip, action);
        button.Dock = DockStyle.Fill;
        button.Margin = bottomGap > 0 ? new Padding(0, 0, 0, bottomGap) : Padding.Empty;
        layout.Controls.Add(button, 0, row);
        return button;
    }

    private void AppendDebugOutput(string line) =>
        ClassicTheme.RunOnUiThread(this, () =>
            ClassicTheme.AppendLogLine(
                _debugOutput,
                line,
                maxLength: 300_000,
                trimLength: 60_000,
                scroll: true
            )
        );
}
