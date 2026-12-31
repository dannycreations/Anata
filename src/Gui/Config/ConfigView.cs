using Anata.Config;
using Anata.Gui.Theme;

namespace Anata.Gui.Config;

internal sealed class ConfigView : TabPage
{
    private const int RowHeight = 23;
    private const int SearchHeaderHeight = 16;
    private const int GroupChromeHeight = 26;
    private const int GroupGap = 6;
    private const int LeftLabelWidth = 138;
    private const int SearchLabelWidth = 104;
    private const int BattleMonitorLabelWidth = 188;
    private const int LootIncrement = 1000;

    private static readonly string[] MatchTypeOptions = ["AND", "OR", "PLUS"];

    private static readonly Dictionary<
        string,
        (string ToggleField, bool DisableWhenChecked)
    > ToggleDependencies = new(StringComparer.Ordinal)
    {
        [nameof(AppConfig.AttackScriptPath)] = (
            nameof(AppConfig.BuilderBase),
            DisableWhenChecked: true
        ),
        [nameof(AppConfig.StopAtkNoLootTime)] = (
            nameof(AppConfig.StopAtkNoLootEnable),
            DisableWhenChecked: false
        ),
        [nameof(AppConfig.StopAtkPctHigherAmt)] = (
            nameof(AppConfig.StopAtkPctHigherEnable),
            DisableWhenChecked: false
        ),
        [nameof(AppConfig.StopAtkPctNoChangeTime)] = (
            nameof(AppConfig.StopAtkPctNoChangeEnable),
            DisableWhenChecked: false
        ),
    };

    private sealed class Row(Action sync, Action<bool>? applyEnabled = null)
    {
        public readonly Action Sync = sync;
        public readonly Action<bool>? ApplyEnabled = applyEnabled;

        public Row(Action sync, Control[] controls)
            : this(sync, readOnly =>
            {
                foreach (var control in controls)
                {
                    control.Enabled = !readOnly;
                }
            }) { }
    }

    private readonly List<Row> _rows = [];
    private readonly ToolTip _tips = new();
    private readonly ConfigController _controller;
    private readonly Label _hintLabel;
    private readonly Button _reloadButton;
    private readonly Button _saveButton;
    private bool _loading;
    private bool _readOnly;
    private bool _readOnlyInitialized;

    public event EventHandler? SaveRequested;

    public event EventHandler? ReloadRequested;

    public ConfigView(ConfigController controller)
        : base("Config")
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        BackColor = ClassicTheme.Face;
        DoubleBuffered = true;

        var attackFields = FieldsFor("attack-mode");
        var battleMonitorFields = FieldsFor("battle-monitor");
        var collectorFields = FieldsFor("collectors");
        var emulatorFields = FieldsFor("emulator");
        var otherFields = FieldsFor("other");

        var attackHeight = GroupHeight(attackFields.Length);
        var searchHeight = GroupChromeHeight + SearchHeaderHeight + 5 * RowHeight;
        var collectorHeight = GroupHeight(collectorFields.Length);
        var otherHeight = GroupHeight(otherFields.Length);
        var emulatorHeight = GroupHeight(emulatorFields.Length);
        var middleHeight = searchHeight + GroupGap + collectorHeight + GroupGap + otherHeight;

        var scrollHost = ClassicTheme.MakePanel();
        scrollHost.Dock = DockStyle.Fill;
        scrollHost.AutoScroll = true;
        scrollHost.BackColor = ClassicTheme.Face;
        scrollHost.Padding = new Padding(8, 6, 8, 6);

        var root = ClassicTheme.MakeTableLayoutPanel();
        root.Dock = DockStyle.Top;
        root.Height = attackHeight + GroupGap + middleHeight + GroupGap + emulatorHeight;
        root.ColumnCount = 1;
        root.RowCount = 3;
        root.BackColor = ClassicTheme.Face;
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, attackHeight + GroupGap));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, middleHeight + GroupGap));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, emulatorHeight));

        root.Controls.Add(
            BuildGroup("Attack mode", attackFields, LeftLabelWidth, new Padding(0, 0, 0, GroupGap)),
            0,
            0
        );

        var middle = ClassicTheme.MakeTableLayoutPanel();
        middle.Dock = DockStyle.Fill;
        middle.ColumnCount = 2;
        middle.RowCount = 1;
        middle.Margin = new Padding(0, 0, 0, GroupGap);
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        middle.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var leftColumn = ClassicTheme.MakeTableLayoutPanel();
        leftColumn.Dock = DockStyle.Fill;
        leftColumn.ColumnCount = 1;
        leftColumn.RowCount = 3;
        leftColumn.Margin = new Padding(0, 0, 4, 0);
        leftColumn.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        leftColumn.RowStyles.Add(new RowStyle(SizeType.Absolute, searchHeight + GroupGap));
        leftColumn.RowStyles.Add(new RowStyle(SizeType.Absolute, collectorHeight + GroupGap));
        leftColumn.RowStyles.Add(new RowStyle(SizeType.Absolute, otherHeight));
        leftColumn.Controls.Add(BuildSearchFilterGroup(new Padding(0, 0, 0, GroupGap)), 0, 0);
        leftColumn.Controls.Add(
            BuildGroup(
                "Collectors",
                collectorFields,
                LeftLabelWidth,
                new Padding(0, 0, 0, GroupGap)
            ),
            0,
            1
        );
        leftColumn.Controls.Add(
            BuildGroup("Other", otherFields, LeftLabelWidth, Padding.Empty),
            0,
            2
        );

        middle.Controls.Add(leftColumn, 0, 0);
        middle.Controls.Add(
            BuildGroup(
                "Battle monitor",
                battleMonitorFields,
                BattleMonitorLabelWidth,
                new Padding(4, 0, 0, 0),
                fillRows: true
            ),
            1,
            0
        );
        root.Controls.Add(middle, 0, 1);

        root.Controls.Add(
            BuildGroup("Emulator", emulatorFields, LeftLabelWidth, Padding.Empty),
            0,
            2
        );
        scrollHost.Controls.Add(root);

        var bottomBar = ClassicTheme.MakePanel();
        bottomBar.Dock = DockStyle.Bottom;
        bottomBar.Height = 36;
        bottomBar.BackColor = ClassicTheme.SubtleSurface;
        ClassicTheme.AddHorizontalBorder(bottomBar, top: true);

        var bottomLayout = ClassicTheme.MakeTableLayoutPanel();
        bottomLayout.Dock = DockStyle.Fill;
        bottomLayout.ColumnCount = 3;
        bottomLayout.RowCount = 1;
        bottomLayout.Padding = new Padding(8, 6, 8, 6);
        bottomLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottomLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        bottomLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84));
        bottomLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _hintLabel = ClassicTheme.MakeLabel("Changes apply on next Start.");
        _hintLabel.AutoSize = false;
        _hintLabel.AutoEllipsis = true;
        _hintLabel.Dock = DockStyle.Fill;
        _hintLabel.TextAlign = ContentAlignment.MiddleLeft;
        _hintLabel.ForeColor = ClassicTheme.MutedText;
        _hintLabel.Margin = new Padding(0, 0, 8, 0);
        bottomLayout.Controls.Add(_hintLabel, 0, 0);

        _reloadButton = ClassicTheme.MakeButton("Reload", width: 84);
        _reloadButton.Dock = DockStyle.Fill;
        _reloadButton.Margin = new Padding(0, 0, 6, 0);
        _reloadButton.Click += (_, _) => ReloadRequested?.Invoke(this, EventArgs.Empty);
        bottomLayout.Controls.Add(_reloadButton, 1, 0);

        _saveButton = ClassicTheme.MakeButton("Save", width: 84);
        _saveButton.Dock = DockStyle.Fill;
        _saveButton.Margin = Padding.Empty;
        _saveButton.Click += (_, _) => SaveRequested?.Invoke(this, EventArgs.Empty);
        bottomLayout.Controls.Add(_saveButton, 2, 0);

        bottomBar.Controls.Add(bottomLayout);

        // Add Fill before Bottom so WinForms docks the action bar first.
        Controls.Add(scrollHost);
        Controls.Add(bottomBar);
    }

    public void SyncFromController()
    {
        _loading = true;
        try
        {
            foreach (var row in _rows)
            {
                row.Sync();
            }

            foreach (var row in _rows)
            {
                row.ApplyEnabled?.Invoke(_readOnly);
            }
        }
        finally
        {
            _loading = false;
        }
    }

    public void UpdateState(bool readOnly, bool saveEnabled, bool reloadEnabled, string hint)
    {
        if (!_readOnlyInitialized || _readOnly != readOnly)
        {
            _readOnlyInitialized = true;
            _readOnly = readOnly;
            foreach (var row in _rows)
            {
                row.ApplyEnabled?.Invoke(readOnly);
            }
        }

        _saveButton.Enabled = saveEnabled;
        _reloadButton.Enabled = reloadEnabled;
        _hintLabel.Text = hint;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tips.Dispose();
        }

        base.Dispose(disposing);
    }

    private static int GroupHeight(int rowCount) => GroupChromeHeight + rowCount * RowHeight;

    private static ConfigField Field(string name) =>
        ConfigFields.All.First(field => field.Name == name);

    private static ConfigField[] FieldsFor(string section) =>
        Array.FindAll(ConfigFields.All, field => field.IniSection == section);

    private void SetTip(Control control, string? tip)
    {
        if (!string.IsNullOrWhiteSpace(tip))
        {
            _tips.SetToolTip(control, tip);
        }
    }

    private GroupBox BuildSearchFilterGroup(Padding margin)
    {
        var group = ClassicTheme.MakeGroupBox("Search filter");
        group.Dock = DockStyle.Fill;
        group.Margin = margin;

        var grid = ClassicTheme.MakeTableLayoutPanel();
        grid.Dock = DockStyle.Fill;
        grid.ColumnCount = 3;
        grid.RowCount = 6;
        grid.Padding = new Padding(8, 2, 8, 5);
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SearchLabelWidth));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, SearchHeaderHeight));
        for (var i = 0; i < 5; i++)
        {
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, RowHeight));
        }

        var deadHeader = MakeColumnHeader(
            "Dead Base",
            new Padding(0, 0, 4, 0),
            "Bases with at least the minimum full elixir collectors set in Collectors."
        );
        var liveHeader = MakeColumnHeader(
            "Live Base",
            new Padding(4, 0, 0, 0),
            "Bases with fewer full elixir collectors than the Collectors minimum."
        );
        grid.Controls.Add(deadHeader, 1, 0);
        grid.Controls.Add(liveHeader, 2, 0);

        var deadControls = new List<Control> { deadHeader };
        var liveControls = new List<Control> { liveHeader };
        var rowLabels = new List<Label>();
        var enabledField = Field(nameof(AppConfig.AttackTypeEnable));

        var (enabledLabel, deadEnabled, liveEnabled) = AddBoolPairRow(
            grid,
            1,
            enabledField,
            "Enabled"
        );
        AddMatchTypePairRow(
            grid,
            2,
            Field(nameof(AppConfig.FilterMatchType)),
            "Match type",
            rowLabels,
            deadControls,
            liveControls
        );
        AddLootPairRow(
            grid,
            3,
            Field(nameof(AppConfig.FilterMinGold)),
            "Min gold",
            rowLabels,
            deadControls,
            liveControls
        );
        AddLootPairRow(
            grid,
            4,
            Field(nameof(AppConfig.FilterMinElixir)),
            "Min elixir",
            rowLabels,
            deadControls,
            liveControls
        );
        AddLootPairRow(
            grid,
            5,
            Field(nameof(AppConfig.FilterMinDarkElixir)),
            "Min dark elixir",
            rowLabels,
            deadControls,
            liveControls
        );

        void ApplySearchEnabled(bool readOnly)
        {
            var deadOn = !readOnly && deadEnabled.Checked;
            var liveOn = !readOnly && liveEnabled.Checked;
            var anyOn = deadOn || liveOn;
            foreach (var control in deadControls)
            {
                control.Enabled = deadOn;
            }
            foreach (var control in liveControls)
            {
                control.Enabled = liveOn;
            }
            foreach (var rowLabel in rowLabels)
            {
                rowLabel.Enabled = anyOn;
            }
        }

        deadEnabled.CheckedChanged += (_, _) =>
        {
            if (!_loading)
            {
                ApplySearchEnabled(_readOnly);
            }
        };
        liveEnabled.CheckedChanged += (_, _) =>
        {
            if (!_loading)
            {
                ApplySearchEnabled(_readOnly);
            }
        };

        _rows.Add(
            new Row(
                () =>
                {
                    var (d, l) = _controller.GetBoolPair(enabledField);
                    deadEnabled.Checked = d;
                    liveEnabled.Checked = l;
                },
                readOnly =>
                {
                    enabledLabel.Enabled = !readOnly;
                    deadEnabled.Enabled = !readOnly;
                    liveEnabled.Enabled = !readOnly;
                    ApplySearchEnabled(readOnly);
                }
            )
        );

        group.Controls.Add(grid);
        return group;
    }

    private (Label Label, CheckBox Dead, CheckBox Live) AddBoolPairRow(
        TableLayoutPanel grid,
        int row,
        ConfigField field,
        string labelText
    )
    {
        _controller.Register(field);
        var label = MakeRowLabel(labelText, field.Tip);
        grid.Controls.Add(label, 0, row);

        var (initialDead, initialLive) = _controller.GetBoolPair(field);
        var dead = MakeCheckBox(field.Tip, Padding.Empty, initialDead);
        var live = MakeCheckBox(field.Tip, new Padding(4, 0, 0, 0), initialLive);

        void Push()
        {
            if (!_loading)
            {
                _controller.SetBoolPair(field, dead.Checked, live.Checked);
            }
        }

        dead.CheckedChanged += (_, _) => Push();
        live.CheckedChanged += (_, _) => Push();

        grid.Controls.Add(dead, 1, row);
        grid.Controls.Add(live, 2, row);
        return (label, dead, live);
    }

    private void AddMatchTypePairRow(
        TableLayoutPanel grid,
        int row,
        ConfigField field,
        string labelText,
        List<Label> rowLabels,
        List<Control> deadControls,
        List<Control> liveControls
    )
    {
        _controller.Register(field);
        var label = MakeRowLabel(labelText, field.Tip);
        grid.Controls.Add(label, 0, row);

        var (initialDead, initialLive) = _controller.GetIntPair(field, fallback: 1);
        var dead = MakeMatchTypeCombo(field.Tip, new Padding(0, 1, 4, 1), initialDead);
        var live = MakeMatchTypeCombo(field.Tip, new Padding(4, 1, 0, 1), initialLive);

        void Push()
        {
            if (!_loading)
            {
                _controller.SetIntPair(field, dead.SelectedIndex + 1, live.SelectedIndex + 1);
            }
        }

        dead.SelectedIndexChanged += (_, _) => Push();
        live.SelectedIndexChanged += (_, _) => Push();

        grid.Controls.Add(dead, 1, row);
        grid.Controls.Add(live, 2, row);
        rowLabels.Add(label);
        deadControls.Add(dead);
        liveControls.Add(live);
        _rows.Add(
            new Row(() =>
            {
                var (d, l) = _controller.GetIntPair(field, fallback: 1);
                dead.SelectedIndex = MatchTypeToIndex(d);
                live.SelectedIndex = MatchTypeToIndex(l);
            })
        );
    }

    private void AddLootPairRow(
        TableLayoutPanel grid,
        int row,
        ConfigField field,
        string labelText,
        List<Label> rowLabels,
        List<Control> deadControls,
        List<Control> liveControls
    )
    {
        _controller.Register(field);
        var label = MakeRowLabel(labelText, field.Tip);
        grid.Controls.Add(label, 0, row);

        var (initialDead, initialLive) = _controller.GetIntPair(field);
        var dead = MakeNumeric(
            field.Tip,
            new Padding(0, 1, 4, 1),
            initialDead,
            LootIncrement,
            int.MaxValue
        );
        var live = MakeNumeric(
            field.Tip,
            new Padding(4, 1, 0, 1),
            initialLive,
            LootIncrement,
            int.MaxValue
        );

        void Push(int deadValue, int liveValue) =>
            _controller.SetIntPair(field, deadValue, liveValue, emptyWhenZero: true);

        BindNumericChanged(dead, int.MaxValue, deadValue =>
            Push(deadValue, ParseNumericOrValue(live, int.MaxValue))
        );
        BindNumericChanged(live, int.MaxValue, liveValue =>
            Push(ParseNumericOrValue(dead, int.MaxValue), liveValue)
        );

        grid.Controls.Add(dead, 1, row);
        grid.Controls.Add(live, 2, row);
        rowLabels.Add(label);
        deadControls.Add(dead);
        liveControls.Add(live);
        _rows.Add(
            new Row(() =>
            {
                var (d, l) = _controller.GetIntPair(field);
                dead.Value = Math.Max(0, d);
                live.Value = Math.Max(0, l);
            })
        );
    }

    private GroupBox BuildGroup(
        string title,
        ConfigField[] fields,
        int labelWidth,
        Padding margin,
        bool fillRows = false
    )
    {
        var group = ClassicTheme.MakeGroupBox(title);
        group.Dock = DockStyle.Fill;
        group.Margin = margin;

        var grid = ClassicTheme.MakeTableLayoutPanel();
        grid.Dock = DockStyle.Fill;
        grid.ColumnCount = 2;
        grid.RowCount = fields.Length;
        grid.Padding = new Padding(8, 2, 8, 5);
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, labelWidth));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < fields.Length; i++)
        {
            grid.RowStyles.Add(
                fillRows
                    ? new RowStyle(SizeType.Percent, 100f / fields.Length)
                    : new RowStyle(SizeType.Absolute, RowHeight)
            );
        }

        group.Controls.Add(grid);
        var toggleChecks = new Dictionary<string, CheckBox>(StringComparer.Ordinal);
        List<(string FieldName, Action Sync, Control[] Controls)> pendingRows = [];

        for (var index = 0; index < fields.Length; index++)
        {
            var field = fields[index];
            _controller.Register(field);

            var label = MakeRowLabel(field.Label, field.Tip);
            grid.Controls.Add(label, 0, index);

            if (field.Property.PropertyType == typeof(bool))
            {
                var check = MakeCheckBox(field.Tip, Padding.Empty, _controller.GetBool(field));
                check.CheckedChanged += (_, _) =>
                {
                    if (!_loading)
                    {
                        _controller.SetValue(field, check.Checked ? "true" : "false");
                    }
                };
                toggleChecks[field.Name] = check;
                grid.Controls.Add(check, 1, index);
                pendingRows.Add(
                    (field.Name, () => check.Checked = _controller.GetBool(field), [label, check])
                );
            }
            else if (field.Property.PropertyType == typeof(int))
            {
                var maxValue =
                    field.Name == nameof(AppConfig.StopAtkPctHigherAmt) ? 100 : int.MaxValue;
                var numeric = MakeNumeric(
                    field.Tip,
                    new Padding(0, 1, 0, 1),
                    _controller.GetInt(field),
                    increment: 1,
                    maxValue
                );
                BindNumericChanged(numeric, maxValue, value => _controller.SetInt(field, value));
                grid.Controls.Add(numeric, 1, index);
                pendingRows.Add(
                    (
                        field.Name,
                        () => numeric.Value = Math.Clamp(_controller.GetInt(field), 0, maxValue),
                        [label, numeric]
                    )
                );
            }
            else
            {
                TextBox text = ClassicTheme.MakeTextBox();
                SetTip(text, field.Tip);
                text.Text = _controller.GetValue(field);
                text.TextChanged += (_, _) =>
                {
                    if (!_loading)
                    {
                        _controller.SetValue(field, text.Text.Trim());
                    }
                };
                if (field.Browse)
                {
                    var cellPanel = ClassicTheme.MakePanel();
                    cellPanel.Dock = DockStyle.Fill;
                    cellPanel.Margin = new Padding(0, 1, 0, 1);
                    Button browse = ClassicTheme.MakeButton("...", width: 26);
                    _tips.SetToolTip(browse, "Browse for a CSV file.");
                    browse.Dock = DockStyle.Right;
                    browse.Click += (_, _) => BrowseFor(text, field.Name);
                    text.Dock = DockStyle.Fill;
                    cellPanel.Controls.Add(text);
                    cellPanel.Controls.Add(browse);
                    grid.Controls.Add(cellPanel, 1, index);
                    pendingRows.Add(
                        (
                            field.Name,
                            () => text.Text = _controller.GetValue(field),
                            [label, text, browse]
                        )
                    );
                }
                else
                {
                    text.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                    text.Margin = new Padding(0, 1, 0, 1);
                    grid.Controls.Add(text, 1, index);
                    pendingRows.Add(
                        (field.Name, () => text.Text = _controller.GetValue(field), [label, text])
                    );
                }
            }
        }

        // Resolve toggle dependencies after collecting all checkboxes so row enablement
        // does not depend on field order in ConfigFields.All.
        foreach (var (fieldName, sync, controls) in pendingRows)
        {
            AddRowWithOptionalToggle(toggleChecks, fieldName, sync, controls);
        }

        return group;
    }

    private void BindNumericChanged(NumericUpDown control, int maxValue, Action<int> onChanged)
    {
        control.ValueChanged += (_, _) =>
        {
            if (!_loading)
            {
                onChanged((int)control.Value);
            }
        };
        control.TextChanged += (_, _) =>
        {
            if (!_loading && TryParseNumericText(control, maxValue, out var typed))
            {
                onChanged(typed);
            }
        };
    }

    private void AddRowWithOptionalToggle(
        Dictionary<string, CheckBox> toggleChecks,
        string fieldName,
        Action sync,
        params Control[] controls
    )
    {
        if (
            ToggleDependencies.TryGetValue(fieldName, out var dependency)
            && toggleChecks.TryGetValue(dependency.ToggleField, out var toggle)
        )
        {
            void ApplyEnabled(bool readOnly)
            {
                var enabled = !readOnly && toggle.Checked != dependency.DisableWhenChecked;
                foreach (var control in controls)
                {
                    control.Enabled = enabled;
                }
            }

            toggle.CheckedChanged += (_, _) =>
            {
                if (!_loading)
                {
                    ApplyEnabled(_readOnly);
                }
            };
            _rows.Add(new Row(sync, ApplyEnabled));
            return;
        }

        _rows.Add(new Row(sync, controls));
    }

    private Label MakeColumnHeader(string text, Padding margin, string tip)
    {
        var label = ClassicTheme.MakeLabel(text);
        label.AutoSize = false;
        label.AutoEllipsis = true;
        label.Dock = DockStyle.Fill;
        label.TextAlign = ContentAlignment.BottomLeft;
        label.ForeColor = ClassicTheme.MutedText;
        label.Margin = margin;
        _tips.SetToolTip(label, tip);
        return label;
    }

    private Label MakeRowLabel(string text, string tip)
    {
        Label label = ClassicTheme.MakeLabel(text);
        label.AutoSize = false;
        label.AutoEllipsis = true;
        label.Dock = DockStyle.Fill;
        label.TextAlign = ContentAlignment.MiddleLeft;
        label.Margin = Padding.Empty;
        SetTip(label, tip);
        return label;
    }

    private CheckBox MakeCheckBox(string tip, Padding margin, bool isChecked)
    {
        var check = new CheckBox
        {
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = margin,
            Font = ClassicTheme.UiFont,
            FlatStyle = FlatStyle.System,
            TabStop = false,
            Checked = isChecked,
        };
        SetTip(check, tip);
        return check;
    }

    private ComboBox MakeMatchTypeCombo(string tip, Padding margin, int matchType)
    {
        var combo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Font = ClassicTheme.UiFont,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = margin,
            TabStop = false,
        };
        combo.Items.AddRange(MatchTypeOptions);
        combo.SelectedIndex = MatchTypeToIndex(matchType);
        SetTip(combo, tip);
        return combo;
    }

    private NumericUpDown MakeNumeric(
        string tip,
        Padding margin,
        int value,
        int increment,
        int maxValue
    )
    {
        var numeric = new NumericUpDown
        {
            Minimum = 0,
            Maximum = maxValue,
            Increment = increment,
            Font = ClassicTheme.UiFont,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = margin,
            Value = Math.Clamp(value, 0, maxValue),
        };
        SetTip(numeric, tip);
        return numeric;
    }

    private static int MatchTypeToIndex(int matchType) => matchType is 2 or 3 ? matchType - 1 : 0;

    private static bool TryParseNumericText(NumericUpDown control, int maxValue, out int value)
    {
        if (ConfigFields.TryParseInt(control.Text, out var parsed))
        {
            value = Math.Clamp(parsed, 0, maxValue);
            return true;
        }

        value = 0;
        return false;
    }

    private static int ParseNumericOrValue(NumericUpDown control, int maxValue) =>
        TryParseNumericText(control, maxValue, out var parsed) ? parsed : (int)control.Value;

    private void BrowseFor(TextBox rowText, string propertyName)
    {
        using var dialog = new OpenFileDialog
        {
            Title = $"Select {propertyName}",
            Filter = "CSV attack script (*.csv)|*.csv|All files (*.*)|*.*",
            CheckFileExists = false,
            RestoreDirectory = true,
        };
        var currentDirectory = string.IsNullOrWhiteSpace(rowText.Text)
            ? null
            : Path.GetDirectoryName(AppConfig.Resolve(rowText.Text));
        if (!string.IsNullOrEmpty(currentDirectory) && Directory.Exists(currentDirectory))
        {
            dialog.InitialDirectory = currentDirectory;
        }
        else
        {
            var csvDirectory = Path.Combine(AppConfig.RootDirectory, "CSV");
            if (Directory.Exists(csvDirectory))
            {
                dialog.InitialDirectory = csvDirectory;
            }
            else if (Directory.Exists(AppConfig.RootDirectory))
            {
                dialog.InitialDirectory = AppConfig.RootDirectory;
            }
        }

        var owner = FindForm();
        var result = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
        if (result == DialogResult.OK)
        {
            rowText.Text = dialog.FileName;
        }
    }
}
