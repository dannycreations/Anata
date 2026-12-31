using Anata.Gui.Profile;
using Anata.Gui.Theme;

namespace Anata.Gui.Log;

internal sealed class LogView : TabPage
{
    private const int AppendMaxLength = 900_000;
    private const int AppendTrimLength = 200_000;
    private const int AutoScrollBottomMarginLines = 2;

    private readonly ToolTip _tips = new();
    private readonly LogController _controller;
    private readonly ComboBox _filterBox;
    private readonly TextBox _logBox;
    private readonly TextBox _attackLogBox;
    private int _attackLogWidth;
    private bool _attackLogResizePending;
    private string _lastAttackLogText = string.Empty;

    public LogView(Func<string?> getSelectedProfile)
        : base("Log")
    {
        _controller = new LogController(
            getSelectedProfile,
            AppendToView,
            SetLinesView,
            ClearView,
            RefreshAttackLog
        );
        BackColor = ClassicTheme.Face;
        DoubleBuffered = true;

        var toolbar = ClassicTheme.MakePanel();
        toolbar.Dock = DockStyle.Top;
        toolbar.Height = 36;
        toolbar.BackColor = ClassicTheme.SubtleSurface;
        ClassicTheme.AddHorizontalBorder(toolbar, bottom: true);

        var toolbarLayout = ClassicTheme.MakeTableLayoutPanel();
        toolbarLayout.Dock = DockStyle.Fill;
        toolbarLayout.ColumnCount = 5;
        toolbarLayout.RowCount = 1;
        toolbarLayout.Padding = new Padding(8, 6, 8, 6);
        toolbarLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        toolbarLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84));
        toolbarLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbarLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48));
        toolbarLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        toolbarLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        Button openLogsButton = ClassicTheme.MakeButton("Open Folder", width: 84);
        openLogsButton.Dock = DockStyle.Fill;
        openLogsButton.Margin = new Padding(0, 0, 6, 0);
        openLogsButton.Click += (_, _) =>
        {
            if (!_controller.TryOpenLogFolder(out var error) && error.Length > 0)
            {
                MessageBox.Show(
                    FindForm(),
                    error,
                    "Anata",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );
            }
        };
        toolbarLayout.Controls.Add(openLogsButton, 0, 0);

        Button clearButton = ClassicTheme.MakeButton("Clear View", 84);
        _tips.SetToolTip(
            clearButton,
            "Clears the log messages above only; the log file and attack log are unchanged."
        );
        clearButton.Dock = DockStyle.Fill;
        clearButton.Margin = Padding.Empty;
        clearButton.Click += (_, _) => _controller.ClearView();
        toolbarLayout.Controls.Add(clearButton, 1, 0);

        const string filterTip =
            "Filters displayed log lines only; all levels are still written to the log file.";
        Label filterLabel = ClassicTheme.MakeLabel("Filter:");
        _tips.SetToolTip(filterLabel, filterTip);
        filterLabel.AutoSize = false;
        filterLabel.Dock = DockStyle.Fill;
        filterLabel.TextAlign = ContentAlignment.MiddleRight;
        filterLabel.Margin = new Padding(0, 0, 6, 0);
        toolbarLayout.Controls.Add(filterLabel, 3, 0);

        _filterBox = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Font = ClassicTheme.UiFont,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 1, 0, 0),
            TabStop = false,
        };
        _filterBox.Items.AddRange(LogFilter.Options);
        _filterBox.SelectedIndex = 0;
        _tips.SetToolTip(_filterBox, filterTip);
        _filterBox.SelectedIndexChanged += (_, _) =>
            _controller.SetLevel(LogFilter.Parse(_filterBox.SelectedItem as string));
        toolbarLayout.Controls.Add(_filterBox, 4, 0);
        toolbar.Controls.Add(toolbarLayout);

        var logHost = ClassicTheme.MakeTableLayoutPanel();
        logHost.Dock = DockStyle.Fill;
        logHost.ColumnCount = 1;
        logHost.RowCount = 2;
        logHost.BackColor = ClassicTheme.Face;
        logHost.Padding = new Padding(8);
        logHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        logHost.RowStyles.Add(new RowStyle(SizeType.Percent, 70));
        logHost.RowStyles.Add(new RowStyle(SizeType.Percent, 30));

        _logBox = ClassicTheme.MakeLogBox();
        _logBox.Dock = DockStyle.Fill;
        _logBox.Margin = new Padding(0, 0, 0, 6);
        _logBox.HandleCreated += (_, _) =>
        {
            if (_logBox.TextLength > 0)
            {
                BeginInvoke(() =>
                {
                    if (!_logBox.IsDisposed && _logBox.IsHandleCreated && _logBox.TextLength > 0)
                    {
                        ClassicTheme.ScrollLogToBottom(_logBox);
                    }
                });
            }
        };

        _attackLogBox = ClassicTheme.MakeLogBox();
        _attackLogBox.Dock = DockStyle.Fill;
        _attackLogBox.Margin = Padding.Empty;
        _attackLogBox.ClientSizeChanged += (_, _) => ScheduleAttackLogRefresh();
        _attackLogBox.HandleCreated += (_, _) => ScheduleAttackLogRefresh();

        logHost.Controls.Add(_logBox, 0, 0);
        logHost.Controls.Add(_attackLogBox, 0, 1);

        // Add Fill before Top so WinForms docks the toolbar first.
        Controls.Add(logHost);
        Controls.Add(toolbar);
    }

    public void ShowFor(ProfileSession? session) => _controller.ShowFor(session);

    public void AppendWarnings(IEnumerable<string> warnings) =>
        _controller.AppendWarnings(warnings);

    public void Detach() => _controller.Detach();

    private void AppendToView(string line) =>
        ClassicTheme.RunOnUiThread(this, () =>
            ClassicTheme.AppendLogLine(
                _logBox,
                line,
                maxLength: AppendMaxLength,
                trimLength: AppendTrimLength,
                scroll: ClassicTheme.IsScrolledToBottom(_logBox, AutoScrollBottomMarginLines)
            )
        );

    private void SetLinesView(IReadOnlyList<string> lines)
    {
        var text =
            lines.Count > 0
                ? string.Join(Environment.NewLine, lines) + Environment.NewLine
                : string.Empty;
        ClassicTheme.SetLogText(_logBox, text, scrollToBottom: lines.Count > 0);
    }

    private void ScheduleAttackLogRefresh()
    {
        if (_attackLogResizePending || _attackLogBox.IsDisposed || !_attackLogBox.IsHandleCreated)
        {
            return;
        }

        _attackLogResizePending = true;
        // Defer past WM_WINDOWPOSCHANGED so the Win32 EDIT control has processed
        // WM_SIZE and updated its EM_GETRECT formatting rectangle before measuring.
        _attackLogBox.BeginInvoke(() =>
        {
            _attackLogResizePending = false;
            if (
                _attackLogBox.IsDisposed
                || !_attackLogBox.IsHandleCreated
                || _attackLogBox.ClientSize.Width <= 0
            )
            {
                return;
            }

            var width = GetAttackLogWidth(_attackLogBox);
            if (width != _attackLogWidth)
            {
                RenderAttackLog(width);
            }
        });
    }

    private void RefreshAttackLog() => ClassicTheme.RunOnUiThread(this, () =>
        {
            if (_attackLogBox.IsDisposed)
            {
                return;
            }

            RenderAttackLog(GetAttackLogWidth(_attackLogBox));
        });

    private void RenderAttackLog(int width)
    {
        var entries = _controller.SnapshotAttacks();
        _attackLogWidth = width;
        var text = AttackLogFormatter.Format(entries, width);
        if (string.Equals(text, _lastAttackLogText, StringComparison.Ordinal))
        {
            return;
        }

        _lastAttackLogText = text;
        ClassicTheme.SetLogText(_attackLogBox, text, scrollToBottom: entries.Count > 0);
    }

    private static int GetAttackLogWidth(TextBox box)
    {
        var width = ClassicTheme.GetEditCharCapacity(box);
        return width > 0 ? width : AttackLogFormatter.MinWidth;
    }

    private void ClearView() => ClassicTheme.RunOnUiThread(this, () =>
        {
            if (_logBox.TextLength > 0)
            {
                _logBox.Clear();
            }
        });

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _controller.Detach();
            _tips.Dispose();
        }

        base.Dispose(disposing);
    }
}
