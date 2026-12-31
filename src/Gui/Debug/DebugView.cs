using Anata.Core;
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
        AddActionRow(deviceLayout, 0, "Check Connection", DebugAction.Connection, bottomGap: 3);
        AddActionRow(
            deviceLayout,
            1,
            "Screenshot",
            DebugAction.Screenshot,
            bottomGap: 3,
            tip: "Saves a PNG screenshot to this profile's Captures folder."
        );
        _recordButton = ClassicTheme.MakeButton("Record");
        _tips.SetToolTip(
            _recordButton,
            "Saves unique lossless PNG frames to a timestamped folder in Captures. Click again or press 'Stop Action' to stop."
        );
        _recordButton.Dock = DockStyle.Fill;
        _recordButton.Margin = Padding.Empty;
        _recordButton.Click += (_, _) => RunAction(DebugAction.Record);
        deviceLayout.Controls.Add(_recordButton, 0, 2);
        grid.Controls.Add(deviceGroup, 0, 0);

        var (inputGroup, inputLayout) = MakeGroupGrid("Input", new Padding(4, 0, 0, 4), 26, 26, 23);
        AddActionRow(inputLayout, 0, "Tap Screen Center", DebugAction.TapCenter, bottomGap: 3);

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

        Label xLabel = ClassicTheme.MakeLabel("X:");
        xLabel.AutoSize = false;
        xLabel.Dock = DockStyle.Fill;
        xLabel.TextAlign = ContentAlignment.MiddleLeft;
        xLabel.Margin = Padding.Empty;
        coordsRow.Controls.Add(xLabel, 0, 0);

        _tapXBox = ClassicTheme.MakeTextBox();
        _tapXBox.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _tapXBox.Margin = new Padding(0, 1, 6, 1);
        BindEnterAction(_tapXBox, DebugAction.TapPoint);
        coordsRow.Controls.Add(_tapXBox, 1, 0);

        Label yLabel = ClassicTheme.MakeLabel("Y:");
        yLabel.AutoSize = false;
        yLabel.Dock = DockStyle.Fill;
        yLabel.TextAlign = ContentAlignment.MiddleLeft;
        yLabel.Margin = Padding.Empty;
        coordsRow.Controls.Add(yLabel, 2, 0);

        _tapYBox = ClassicTheme.MakeTextBox();
        _tapYBox.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _tapYBox.Margin = new Padding(0, 1, 6, 1);
        BindEnterAction(_tapYBox, DebugAction.TapPoint);
        coordsRow.Controls.Add(_tapYBox, 3, 0);

        Button tapPointButton = MakeActionButton("Tap Point", DebugAction.TapPoint);
        tapPointButton.Dock = DockStyle.Fill;
        tapPointButton.Margin = Padding.Empty;
        coordsRow.Controls.Add(tapPointButton, 4, 0);
        inputLayout.Controls.Add(coordsRow, 0, 1);

        Label inputHint = ClassicTheme.MakeLabel(
            "Coordinates are emulator pixels, origin top-left."
        );
        _tips.SetToolTip(
            inputHint,
            $"Expected emulator resolution is {AppConstants.ScreenWidth}x{AppConstants.ScreenHeight}."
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
            DebugAction.Ocr,
            bottomGap: 3,
            tip: "Reads gold, elixir, dark elixir, gems, and builders from the village screen."
        );
        AddActionRow(
            visionLayout,
            1,
            "Detect Screens",
            DebugAction.Detect,
            tip: "Checks the current frame for Main, Home Village, Builder Base, Battle button, and End Battle button."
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

        _templateKeyBox = ClassicTheme.MakeTextBox();
        _templateKeyBox.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _templateKeyBox.Margin = new Padding(0, 1, 6, 1);
        BindEnterAction(_templateKeyBox, DebugAction.Template);
        templateRow.Controls.Add(_templateKeyBox, 0, 0);

        Button testTemplateButton = MakeActionButton(
            "Test Template",
            DebugAction.Template,
            "Checks whether the template matches the current frame and reports its center coordinates."
        );
        testTemplateButton.Dock = DockStyle.Fill;
        testTemplateButton.Margin = Padding.Empty;
        templateRow.Controls.Add(testTemplateButton, 1, 0);
        templateLayout.Controls.Add(templateRow, 0, 0);

        Label templateHint = ClassicTheme.MakeLabel("Key under Assets\\Templates, e.g. Bar_King.");
        _tips.SetToolTip(
            templateHint,
            "Matches exact names or numbered variants (e.g. Name matches Name_1)."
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
            DebugAction.Obstacles,
            tip: "Runs popup, reward, chest, and dialog checks until clear (or stops on network, end-battle, or restart)."
        );
        grid.Controls.Add(obstaclesGroup, 0, 2);

        var (zoomGroup, zoomLayout) = MakeGroupGrid("Zoom", new Padding(4, 0, 0, 0), 23);
        _zoomButton = AddActionRow(
            zoomLayout,
            0,
            "Zoom Out",
            DebugAction.Zoom,
            tip: "Zooms out the current view. Can also run while recording without stopping it."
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

        Label outputLabel = ClassicTheme.MakeLabel("Output");
        _tips.SetToolTip(outputLabel, "Output is also written to the selected profile's log file.");
        outputLabel.AutoSize = false;
        outputLabel.Dock = DockStyle.Fill;
        outputLabel.TextAlign = ContentAlignment.MiddleLeft;
        outputLabel.Margin = Padding.Empty;
        outputHeaderLayout.Controls.Add(outputLabel, 0, 0);

        _stopDebugButton = ClassicTheme.MakeButton("Stop Action", 90);
        _tips.SetToolTip(
            _stopDebugButton,
            "Cancels only the active debug action; running profiles keep going."
        );
        _stopDebugButton.Dock = DockStyle.Fill;
        _stopDebugButton.Margin = new Padding(0, 0, 6, 0);
        _stopDebugButton.Enabled = false;
        _stopDebugButton.Click += (_, _) => _controller.CancelAction();
        outputHeaderLayout.Controls.Add(_stopDebugButton, 1, 0);

        Button clearOutputButton = ClassicTheme.MakeButton("Clear Output", 90);
        _tips.SetToolTip(clearOutputButton, "Clears this view only; the log file is unchanged.");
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

    private static (GroupBox Group, TableLayoutPanel Layout) MakeGroupGrid(
        string title,
        Padding margin,
        params int[] rowHeights
    )
    {
        GroupBox group = ClassicTheme.MakeGroupBox(title);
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

    private Button MakeActionButton(string text, DebugAction action, string? tip = null)
    {
        Button button = ClassicTheme.MakeButton(text);
        if (tip is not null)
        {
            _tips.SetToolTip(button, tip);
        }
        button.Click += (_, _) => RunAction(action);
        _debugButtons.Add(button);
        return button;
    }

    private Button AddActionRow(
        TableLayoutPanel layout,
        int row,
        string text,
        DebugAction action,
        int bottomGap = 0,
        string? tip = null
    )
    {
        Button button = MakeActionButton(text, action, tip);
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
