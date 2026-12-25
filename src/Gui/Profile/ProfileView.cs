using System.Drawing;
using Anata.Gui.Theme;

namespace Anata.Gui.Profile;

internal sealed record ProfileRow(string Name, string Instance, ProfileStatus Status)
{
    public static ProfileRow Create(string name, string configuredInstance, ProfileSession? session)
    {
        var status = session?.Status ?? ProfileStatus.Stopped;
        var instance =
            session is { IsRunning: true, EmulatorInstance.Length: > 0 } ? session.EmulatorInstance
            : configuredInstance.Length > 0 ? configuredInstance
            : session?.EmulatorInstance ?? "";
        return new ProfileRow(name, instance, status);
    }

    public string Text => Instance.Length > 0 ? $"{Name} ({Instance})" : Name;

    public Color Background =>
        Status switch
        {
            ProfileStatus.Running => ClassicTheme.RunningColor,
            ProfileStatus.Failed => ClassicTheme.FailedColor,
            ProfileStatus.Paused => ClassicTheme.PausedColor,
            ProfileStatus.Stopping => ClassicTheme.StoppingColor,
            _ => SystemColors.Window,
        };

    public Color Foreground =>
        Status switch
        {
            ProfileStatus.Running or ProfileStatus.Failed => Color.White,
            _ => SystemColors.WindowText,
        };

    public override string ToString() => Text;
}

internal sealed class ProfileView : UserControl
{
    private readonly ListBox _list;
    private readonly ProfileController _controller;
    private readonly ToolTip _tips = new();
    private readonly Dictionary<string, string> _configuredInstances = new(
        StringComparer.OrdinalIgnoreCase
    );
    private List<string> _names = [];
    private bool _syncing;

    public event EventHandler? SelectionChanged;

    public event EventHandler? DoubleClicked;

    public event EventHandler? NewRequested;

    public event EventHandler? RefreshRequested;

    public event EventHandler? OpenFolderRequested;

    public ProfileView(ProfileController controller)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        BackColor = ClassicTheme.Face;

        GroupBox group = ClassicTheme.MakeGroupBox(_tips, "Profiles");
        group.Dock = DockStyle.Fill;

        var listHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 6) };
        _list = new ListBox
        {
            Dock = DockStyle.Fill,
            Font = ClassicTheme.UiFont,
            BorderStyle = BorderStyle.Fixed3D,
            IntegralHeight = false,
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = 20,
        };
        _tips.SetToolTip(
            _list,
            "Row background is the live run state: green running, yellow paused, "
                + "amber stopping, red failed, white stopped. Text shows the emulator instance. "
                + "Double-click starts a stopped profile."
        );
        _list.DrawItem += (_, e) => DrawRow(e);
        _list.SelectedIndexChanged += (_, _) =>
        {
            if (!_syncing)
            {
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
        };
        _list.MouseDoubleClick += (_, _) => DoubleClicked?.Invoke(this, EventArgs.Empty);
        listHost.Controls.Add(_list);

        var buttonBar = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 30,
            ColumnCount = 3,
            RowCount = 1,
            Padding = new Padding(8, 0, 8, 7),
        };
        buttonBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48));
        buttonBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 62));
        buttonBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        buttonBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        Button newButton = ClassicTheme.MakeButton(_tips, "New", "Create a new profile.");
        newButton.Dock = DockStyle.Fill;
        newButton.Margin = new Padding(0, 0, 2, 0);
        newButton.Click += (_, _) => NewRequested?.Invoke(this, EventArgs.Empty);
        buttonBar.Controls.Add(newButton, 0, 0);

        Button refreshButton = ClassicTheme.MakeButton(
            _tips,
            "Refresh",
            "Reload the profile list from disk."
        );
        refreshButton.Dock = DockStyle.Fill;
        refreshButton.Margin = new Padding(2, 0, 2, 0);
        refreshButton.Click += (_, _) => RefreshRequested?.Invoke(this, EventArgs.Empty);
        buttonBar.Controls.Add(refreshButton, 1, 0);

        Button openFolderButton = ClassicTheme.MakeButton(
            _tips,
            "Open Folder",
            "Open the selected profile's folder."
        );
        openFolderButton.Dock = DockStyle.Fill;
        openFolderButton.Margin = new Padding(2, 0, 0, 0);
        openFolderButton.Click += (_, _) => OpenFolderRequested?.Invoke(this, EventArgs.Empty);
        buttonBar.Controls.Add(openFolderButton, 2, 0);

        // Add Fill before Bottom so WinForms docks the button bar first.
        group.Controls.Add(listHost);
        group.Controls.Add(buttonBar);
        Controls.Add(group);
    }

    public string? SelectedName => _list.SelectedItem is ProfileRow row ? row.Name : null;

    public IReadOnlyList<string> ProfileNames => _names;

    public void Refresh(string? preferredName)
    {
        var previous = preferredName ?? SelectedName;
        _names = [.. ProfileController.ProfileNames];
        _configuredInstances.Clear();
        foreach (var name in _names)
        {
            _configuredInstances[name] = ProfileController.ReadConfiguredInstance(name);
        }

        var index = previous is not null ? FindIndex(previous) : -1;
        if (index < 0 && _names.Count > 0)
        {
            index = 0;
        }

        PopulateListItems(index);
    }

    public void SetInstance(string name, string instance)
    {
        _configuredInstances[name] = instance;
        var index = FindIndex(name);
        if (index < 0)
        {
            return;
        }

        var item = ProfileRow.Create(name, instance, GetSession(name));
        if (Equals(_list.Items[index], item))
        {
            return;
        }

        _syncing = true;
        try
        {
            _list.Items[index] = item;
        }
        finally
        {
            _syncing = false;
        }
    }

    public void SyncStatus()
    {
        var updating = false;
        _syncing = true;
        try
        {
            for (var i = 0; i < _names.Count; i++)
            {
                var name = _names[i];
                var item = ProfileRow.Create(
                    name,
                    _configuredInstances.GetValueOrDefault(name, ""),
                    GetSession(name)
                );
                if (!Equals(_list.Items[i], item))
                {
                    if (!updating)
                    {
                        _list.BeginUpdate();
                        updating = true;
                    }

                    _list.Items[i] = item;
                }
            }
        }
        finally
        {
            if (updating)
            {
                _list.EndUpdate();
            }
            _syncing = false;
        }
    }

    public void Select(string? name)
    {
        var index = name is not null ? FindIndex(name) : -1;

        _syncing = true;
        try
        {
            _list.SelectedIndex = index;
        }
        finally
        {
            _syncing = false;
        }
    }

    private int FindIndex(string name) =>
        _names.FindIndex(candidate =>
            string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase)
        );

    private void PopulateListItems(int selectedIndex)
    {
        _syncing = true;
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            foreach (var name in _names)
            {
                _list.Items.Add(
                    ProfileRow.Create(
                        name,
                        _configuredInstances.GetValueOrDefault(name, ""),
                        GetSession(name)
                    )
                );
            }

            if (selectedIndex >= 0 && selectedIndex < _names.Count)
            {
                _list.SelectedIndex = selectedIndex;
            }
        }
        finally
        {
            _list.EndUpdate();
            _syncing = false;
        }
    }

    private ProfileSession? GetSession(string name) =>
        _controller.TryGetSession(name, out var session) ? session : null;

    private void DrawRow(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _list.Items.Count)
        {
            return;
        }

        if (_list.Items[e.Index] is not ProfileRow row)
        {
            return;
        }

        var disabled = (e.State & DrawItemState.Disabled) != 0;
        var selected = (e.State & DrawItemState.Selected) != 0;
        var background = row.Background;

        if (disabled)
        {
            background = ControlPaint.Light(background, 0.5f);
        }

        using var backgroundBrush = new SolidBrush(background);
        e.Graphics.FillRectangle(backgroundBrush, e.Bounds);

        if (selected)
        {
            using var borderPen = new Pen(SystemColors.WindowText);
            e.Graphics.DrawRectangle(borderPen, Rectangle.Inflate(e.Bounds, -1, -1));
        }

        var textBounds = e.Bounds;
        textBounds.Inflate(-4, 0);
        TextRenderer.DrawText(
            e.Graphics,
            row.Text,
            _list.Font,
            textBounds,
            disabled ? SystemColors.GrayText : row.Foreground,
            TextFormatFlags.VerticalCenter
                | TextFormatFlags.SingleLine
                | TextFormatFlags.EndEllipsis
                | TextFormatFlags.NoPrefix
        );
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tips.Dispose();
        }

        base.Dispose(disposing);
    }
}

internal sealed class CreateProfileDialog : Form
{
    private readonly System.ComponentModel.Container _components = new();
    private readonly TextBox _nameBox;

    public CreateProfileDialog()
    {
        Text = "New Profile";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(340, 132);
        MaximizeBox = false;
        MinimizeBox = false;
        BackColor = ClassicTheme.Face;
        Font = ClassicTheme.UiFont;
        AutoScaleMode = AutoScaleMode.Font;

        var tips = new ToolTip(_components);

        var prompt = ClassicTheme.MakeLabel(
            tips,
            "Profile name (folder under Profiles\\):",
            "Name of the new folder under Profiles. Invalid folder characters are replaced with '_'."
        );
        prompt.Location = new Point(12, 12);
        Controls.Add(prompt);

        _nameBox = ClassicTheme.MakeTextBox(
            tips,
            "Profile name. Spaces are trimmed; characters such as \\ / : * ? \" < > | become '_'."
        );
        _nameBox.Location = new Point(12, 34);
        _nameBox.Size = new Size(316, 21);
        Controls.Add(_nameBox);

        var hint = ClassicTheme.MakeLabel(tips, "Creates the folder with a default config.ini.");
        hint.Location = new Point(12, 62);
        Controls.Add(hint);

        var cancel = ClassicTheme.MakeButton(tips, "Cancel", width: 84);
        cancel.Location = new Point(244, 96);
        cancel.DialogResult = DialogResult.Cancel;
        Controls.Add(cancel);

        var ok = ClassicTheme.MakeButton(tips, "Create", width: 84);
        ok.Location = new Point(152, 96);
        ok.DialogResult = DialogResult.OK;
        Controls.Add(ok);

        AcceptButton = ok;
        CancelButton = cancel;
        ActiveControl = _nameBox;
    }

    public string ProfileName => _nameBox.Text.Trim();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _components.Dispose();
        }

        base.Dispose(disposing);
    }
}
