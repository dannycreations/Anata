using System.Drawing;
using System.Globalization;
using Anata.Gui.Profile;
using Anata.Gui.Theme;
using Anata.Workflow;

namespace Anata.Gui.Stats;

internal sealed class StatsView : TabPage
{
    private const int HintHeight = 20;
    private const int GroupChromeHeight = 26;
    private const int GroupGap = 6;
    private const int TopRowHeight = 118;
    private const int HeaderRowHeight = 24;
    private const int DataRowHeight = 26;
    private const int MetricLabelWidth = 116;
    private const int AttackedColumnWidth = 84;

    private readonly record struct ResourceRow(Label Gold, Label Elixir, Label DarkElixir)
    {
        public void Update(ResourceStats stats)
        {
            Gold.Text = VillageResources.FormatAmount(stats.Gold);
            Elixir.Text = VillageResources.FormatAmount(stats.Elixir);
            DarkElixir.Text = VillageResources.FormatAmount(stats.DarkElixir);
        }
    }

    private readonly ToolTip _tips = new();
    private readonly Label _elapsedValue;
    private readonly Label _attackedValue;
    private readonly Label _skippedValue;
    private readonly Label _winRateValue;
    private readonly Label _avgDestructionValue;
    private readonly Label _zeroStarsValue;
    private readonly Label _oneStarValue;
    private readonly Label _twoStarsValue;
    private readonly Label _threeStarsValue;
    private readonly ResourceRow _startedWith;
    private readonly ResourceRow _totalGain;
    private readonly ResourceRow _bonusGain;
    private readonly ResourceRow _avgGain;
    private readonly ResourceRow _topGain;
    private readonly ResourceRow _gainPerHour;
    private readonly Label _deadBaseAttacked;
    private readonly ResourceRow _deadBaseGain;
    private readonly Label _liveBaseAttacked;
    private readonly ResourceRow _liveBaseGain;
    private StatsSnapshot? _lastSnapshot;

    public StatsView()
        : base("Stats")
    {
        BackColor = ClassicTheme.Face;
        DoubleBuffered = true;

        var lootHeight = GroupChromeHeight + 10 + HeaderRowHeight + 6 * DataRowHeight;
        var baseHeight = GroupChromeHeight + 10 + HeaderRowHeight + 2 * DataRowHeight;

        var root = ClassicTheme.MakeTableLayoutPanel();
        root.Dock = DockStyle.Top;
        root.Height =
            14 + HintHeight + TopRowHeight + GroupGap + lootHeight + GroupGap + baseHeight;
        root.ColumnCount = 1;
        root.RowCount = 4;
        root.BackColor = ClassicTheme.Face;
        root.Padding = new Padding(8, 6, 8, 8);
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, HintHeight));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, TopRowHeight + GroupGap));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, lootHeight + GroupGap));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, baseHeight));

        var hint = ClassicTheme.MakeLabel(
            _tips,
            "Session stats for the selected profile (resets on Start; gains include bonus)."
        );
        hint.AutoSize = false;
        hint.AutoEllipsis = true;
        hint.Dock = DockStyle.Fill;
        hint.TextAlign = ContentAlignment.TopLeft;
        hint.ForeColor = ClassicTheme.MutedText;
        hint.Margin = Padding.Empty;
        root.Controls.Add(hint, 0, 0);

        var topRow = ClassicTheme.MakeTableLayoutPanel();
        topRow.Dock = DockStyle.Fill;
        topRow.ColumnCount = 2;
        topRow.RowCount = 1;
        topRow.BackColor = ClassicTheme.Face;
        topRow.Margin = new Padding(0, 0, 0, GroupGap);
        topRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        topRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        topRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var sessionGroup = BuildSessionGroup(
            new Padding(0, 0, 4, 0),
            out _elapsedValue,
            out _attackedValue,
            out _skippedValue
        );
        var resultsGroup = BuildResultsGroup(
            new Padding(4, 0, 0, 0),
            out _winRateValue,
            out _avgDestructionValue,
            out _zeroStarsValue,
            out _oneStarValue,
            out _twoStarsValue,
            out _threeStarsValue
        );
        topRow.Controls.Add(sessionGroup, 0, 0);
        topRow.Controls.Add(resultsGroup, 1, 0);
        root.Controls.Add(topRow, 0, 1);

        var lootGroup = BuildLootGroup(
            new Padding(0, 0, 0, GroupGap),
            out _startedWith,
            out _totalGain,
            out _bonusGain,
            out _avgGain,
            out _topGain,
            out _gainPerHour
        );
        root.Controls.Add(lootGroup, 0, 2);

        var baseGroup = BuildBaseGroup(
            Padding.Empty,
            out _deadBaseAttacked,
            out _deadBaseGain,
            out _liveBaseAttacked,
            out _liveBaseGain
        );
        root.Controls.Add(baseGroup, 0, 3);

        Controls.Add(root);
    }

    public void UpdateStats(StatsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var prev = _lastSnapshot;
        _lastSnapshot = snapshot;

        _elapsedValue.Text = MainController.FormatElapsed(snapshot.Elapsed);
        if (prev is null || prev.Attacked != snapshot.Attacked)
        {
            _attackedValue.Text = FormatCount(snapshot.Attacked);
        }

        if (prev is null || prev.Skipped != snapshot.Skipped)
        {
            _skippedValue.Text = FormatCount(snapshot.Skipped);
        }

        if (prev is null || prev.Results != snapshot.Results)
        {
            _winRateValue.Text = FormatPercent(snapshot.Results.WinPercent);
            _avgDestructionValue.Text = FormatPercent(snapshot.Results.AvgDamagePercent);
            _zeroStarsValue.Text = FormatCount(snapshot.Results.ZeroStars);
            _oneStarValue.Text = FormatCount(snapshot.Results.OneStar);
            _twoStarsValue.Text = FormatCount(snapshot.Results.TwoStars);
            _threeStarsValue.Text = FormatCount(snapshot.Results.ThreeStars);
        }

        if (prev is null || prev.StartedWith != snapshot.StartedWith)
        {
            _startedWith.Update(snapshot.StartedWith);
        }

        if (prev is null || prev.TotalGain != snapshot.TotalGain)
        {
            _totalGain.Update(snapshot.TotalGain);
        }

        if (prev is null || prev.BonusGain != snapshot.BonusGain)
        {
            _bonusGain.Update(snapshot.BonusGain);
        }

        if (prev is null || prev.AvgGain != snapshot.AvgGain)
        {
            _avgGain.Update(snapshot.AvgGain);
        }

        if (prev is null || prev.TopGain != snapshot.TopGain)
        {
            _topGain.Update(snapshot.TopGain);
        }

        if (prev is null || prev.GainPerHour != snapshot.GainPerHour)
        {
            _gainPerHour.Update(snapshot.GainPerHour);
        }

        if (prev is null || prev.DeadBase != snapshot.DeadBase)
        {
            _deadBaseAttacked.Text = FormatCount(snapshot.DeadBase.Attacked);
            _deadBaseGain.Update(snapshot.DeadBase.Gain);
        }

        if (prev is null || prev.LiveBase != snapshot.LiveBase)
        {
            _liveBaseAttacked.Text = FormatCount(snapshot.LiveBase.Attacked);
            _liveBaseGain.Update(snapshot.LiveBase.Gain);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tips.Dispose();
        }

        base.Dispose(disposing);
    }

    private GroupBox BuildSessionGroup(
        Padding margin,
        out Label elapsedValue,
        out Label attackedValue,
        out Label skippedValue
    )
    {
        var group = ClassicTheme.MakeGroupBox(_tips, "Session");
        group.Dock = DockStyle.Fill;
        group.Margin = margin;

        var table = ClassicTheme.MakeTableLayoutPanel();
        table.Dock = DockStyle.Fill;
        table.ColumnCount = 2;
        table.RowCount = 3;
        table.BackColor = ClassicTheme.Face;
        table.Padding = new Padding(8, 4, 8, 6);
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        for (var row = 0; row < 3; row++)
        {
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / 3f));
        }

        AttachRowDividers(table);

        elapsedValue = AddKeyValueRow(
            table,
            row: 0,
            "Elapsed",
            "Elapsed time of the current or most recent run.",
            isLastRow: false
        );
        attackedValue = AddKeyValueRow(
            table,
            row: 1,
            "Attacked",
            "Home Village attacks recorded in this run.",
            isLastRow: false
        );
        skippedValue = AddKeyValueRow(
            table,
            row: 2,
            "Skipped",
            "Bases skipped during Home Village matchmaking.",
            isLastRow: true
        );

        group.Controls.Add(table);
        return group;
    }

    private GroupBox BuildResultsGroup(
        Padding margin,
        out Label winRateValue,
        out Label avgDestructionValue,
        out Label zeroStarsValue,
        out Label oneStarValue,
        out Label twoStarsValue,
        out Label threeStarsValue
    )
    {
        var group = ClassicTheme.MakeGroupBox(_tips, "Results");
        group.Dock = DockStyle.Fill;
        group.Margin = margin;

        var grid = ClassicTheme.MakeTableLayoutPanel();
        grid.Dock = DockStyle.Fill;
        grid.ColumnCount = 4;
        grid.RowCount = 4;
        grid.BackColor = ClassicTheme.Face;
        grid.Padding = new Padding(8, 4, 8, 6);
        for (var col = 0; col < 4; col++)
        {
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        }

        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 16));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));

        winRateValue = AddResultsMetric(
            grid,
            column: 0,
            captionRow: 0,
            columnSpan: 2,
            "Win rate",
            "Percentage of recorded attacks that earned at least 1 star."
        );
        avgDestructionValue = AddResultsMetric(
            grid,
            column: 2,
            captionRow: 0,
            columnSpan: 2,
            "Avg destruction",
            "Average destruction percentage across recorded attacks with readable damage."
        );
        zeroStarsValue = AddResultsMetric(
            grid,
            column: 0,
            captionRow: 2,
            columnSpan: 1,
            "0*",
            "Attacks ending with 0 stars."
        );
        oneStarValue = AddResultsMetric(
            grid,
            column: 1,
            captionRow: 2,
            columnSpan: 1,
            "1*",
            "Attacks ending with 1 star."
        );
        twoStarsValue = AddResultsMetric(
            grid,
            column: 2,
            captionRow: 2,
            columnSpan: 1,
            "2*",
            "Attacks ending with 2 stars."
        );
        threeStarsValue = AddResultsMetric(
            grid,
            column: 3,
            captionRow: 2,
            columnSpan: 1,
            "3*",
            "Attacks ending with 3 stars."
        );

        group.Controls.Add(grid);
        return group;
    }

    private Label AddKeyValueRow(
        TableLayoutPanel table,
        int row,
        string labelText,
        string tip,
        bool isLastRow
    )
    {
        var margin = RowMargin(isLastRow);
        var padding = new Padding(8, 0, 8, 0);
        var label = MakeCell(
            labelText,
            ContentAlignment.MiddleLeft,
            margin,
            padding,
            foreColor: null,
            ClassicTheme.Face,
            font: null,
            tip
        );
        var value = MakeValueCell(margin, padding, tip);
        table.Controls.Add(label, 0, row);
        table.Controls.Add(value, 1, row);
        return value;
    }

    private Label AddResultsMetric(
        TableLayoutPanel grid,
        int column,
        int captionRow,
        int columnSpan,
        string caption,
        string tip
    )
    {
        var margin =
            column + columnSpan < grid.ColumnCount ? new Padding(0, 0, 6, 0) : Padding.Empty;
        var header = MakeCell(
            caption,
            ContentAlignment.BottomLeft,
            margin,
            Padding.Empty,
            ClassicTheme.MutedText,
            backColor: null,
            font: null,
            tip
        );
        var value = MakeCell(
            "-",
            ContentAlignment.TopLeft,
            margin,
            new Padding(0, 2, 0, 0),
            foreColor: null,
            backColor: null,
            ClassicTheme.MonoFont,
            tip
        );
        grid.Controls.Add(header, column, captionRow);
        grid.Controls.Add(value, column, captionRow + 1);
        if (columnSpan > 1)
        {
            grid.SetColumnSpan(header, columnSpan);
            grid.SetColumnSpan(value, columnSpan);
        }

        return value;
    }

    private GroupBox BuildLootGroup(
        Padding margin,
        out ResourceRow startedWith,
        out ResourceRow totalGain,
        out ResourceRow bonusGain,
        out ResourceRow avgGain,
        out ResourceRow topGain,
        out ResourceRow gainPerHour
    )
    {
        var group = ClassicTheme.MakeGroupBox(_tips, "Loot");
        group.Dock = DockStyle.Fill;
        group.Margin = margin;

        var table = CreateMatrixTable(columnCount: 4, rowCount: 7, extraColumnWidth: 0);
        AddHeaderRow(table, "", "Gold", "Elixir", "Dark Elixir");

        startedWith = AddResourceRow(
            table,
            row: 1,
            "Started with",
            "Village resources read before the first attack of this run.",
            isLastRow: false
        );
        totalGain = AddResourceRow(
            table,
            row: 2,
            "Total gain",
            "Cumulative loot gained (raid loot + bonus) across all attacks in this run.",
            isLastRow: false
        );
        bonusGain = AddResourceRow(
            table,
            row: 3,
            "Bonus gain",
            "Cumulative league bonus loot included in total gain.",
            isLastRow: false
        );
        avgGain = AddResourceRow(
            table,
            row: 4,
            "Avg gain",
            "Average gain per attack (loot + bonus) across recorded attacks.",
            isLastRow: false
        );
        topGain = AddResourceRow(
            table,
            row: 5,
            "Top gain",
            "Highest single-attack gain (loot + bonus) for each resource.",
            isLastRow: false
        );
        gainPerHour = AddResourceRow(
            table,
            row: 6,
            "Gain per hour",
            "Projected hourly rate based on total gain and elapsed time (available after 1 second).",
            isLastRow: true
        );

        group.Controls.Add(table);
        return group;
    }

    private GroupBox BuildBaseGroup(
        Padding margin,
        out Label deadBaseAttacked,
        out ResourceRow deadBaseGain,
        out Label liveBaseAttacked,
        out ResourceRow liveBaseGain
    )
    {
        var group = ClassicTheme.MakeGroupBox(_tips, "Base gain");
        group.Dock = DockStyle.Fill;
        group.Margin = margin;

        var table = CreateMatrixTable(
            columnCount: 5,
            rowCount: 3,
            extraColumnWidth: AttackedColumnWidth
        );
        AddHeaderRow(table, "", "Attacked", "Gold", "Elixir", "Dark Elixir");

        (deadBaseAttacked, deadBaseGain) = AddBaseRow(
            table,
            row: 1,
            "Dead base",
            "Attacks and total gained loot (loot + bonus) on bases matched as Dead Base.",
            isLastRow: false
        );
        (liveBaseAttacked, liveBaseGain) = AddBaseRow(
            table,
            row: 2,
            "Live base",
            "Attacks and total gained loot (loot + bonus) on bases matched as Live Base.",
            isLastRow: true
        );

        group.Controls.Add(table);
        return group;
    }

    private static TableLayoutPanel CreateMatrixTable(
        int columnCount,
        int rowCount,
        int extraColumnWidth
    )
    {
        var table = ClassicTheme.MakeTableLayoutPanel();
        table.Dock = DockStyle.Fill;
        table.ColumnCount = columnCount;
        table.RowCount = rowCount;
        table.BackColor = ClassicTheme.Face;
        table.Padding = new Padding(8, 4, 8, 6);
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, MetricLabelWidth));
        if (extraColumnWidth > 0)
        {
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, extraColumnWidth));
        }

        for (var col = 0; col < 3; col++)
        {
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3f));
        }

        table.RowStyles.Add(new RowStyle(SizeType.Absolute, HeaderRowHeight));
        for (var row = 1; row < rowCount; row++)
        {
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, DataRowHeight));
        }

        AttachRowDividers(table);
        return table;
    }

    private static void AttachRowDividers(TableLayoutPanel table) =>
        table.CellPaint += (_, e) =>
        {
            if (e.Row >= table.RowCount - 1)
            {
                return;
            }

            var y = e.CellBounds.Bottom - 1;
            e.Graphics.DrawLine(
                ClassicTheme.BorderPen,
                e.CellBounds.Left,
                y,
                e.CellBounds.Right,
                y
            );
        };

    private void AddHeaderRow(TableLayoutPanel table, params string[] headers)
    {
        var margin = RowMargin(isLastRow: false);
        var padding = new Padding(8, 0, 8, 0);
        for (var col = 0; col < headers.Length; col++)
        {
            table.Controls.Add(
                MakeCell(
                    headers[col],
                    col == 0 ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleRight,
                    margin,
                    padding,
                    ClassicTheme.MutedText,
                    ClassicTheme.SubtleSurface,
                    font: null,
                    tip: null
                ),
                col,
                0
            );
        }
    }

    private ResourceRow AddResourceRow(
        TableLayoutPanel table,
        int row,
        string labelText,
        string tip,
        bool isLastRow
    )
    {
        var margin = RowMargin(isLastRow);
        var padding = new Padding(8, 0, 8, 0);
        table.Controls.Add(
            MakeCell(
                labelText,
                ContentAlignment.MiddleLeft,
                margin,
                padding,
                foreColor: null,
                ClassicTheme.Face,
                font: null,
                tip
            ),
            0,
            row
        );

        return AddResourceCells(table, row, startColumn: 1, margin, padding, tip);
    }

    private (Label Attacked, ResourceRow Gain) AddBaseRow(
        TableLayoutPanel table,
        int row,
        string labelText,
        string tip,
        bool isLastRow
    )
    {
        var margin = RowMargin(isLastRow);
        var padding = new Padding(8, 0, 8, 0);
        table.Controls.Add(
            MakeCell(
                labelText,
                ContentAlignment.MiddleLeft,
                margin,
                padding,
                foreColor: null,
                ClassicTheme.Face,
                font: null,
                tip
            ),
            0,
            row
        );

        var attacked = MakeValueCell(margin, padding, tip);
        table.Controls.Add(attacked, 1, row);

        var gain = AddResourceCells(table, row, startColumn: 2, margin, padding, tip);
        return (attacked, gain);
    }

    private ResourceRow AddResourceCells(
        TableLayoutPanel table,
        int row,
        int startColumn,
        Padding margin,
        Padding padding,
        string tip
    )
    {
        var gold = MakeValueCell(margin, padding, tip);
        var elixir = MakeValueCell(margin, padding, tip);
        var darkElixir = MakeValueCell(margin, padding, tip);
        table.Controls.Add(gold, startColumn, row);
        table.Controls.Add(elixir, startColumn + 1, row);
        table.Controls.Add(darkElixir, startColumn + 2, row);
        return new ResourceRow(gold, elixir, darkElixir);
    }

    private Label MakeValueCell(Padding margin, Padding padding, string tip) =>
        MakeCell(
            "-",
            ContentAlignment.MiddleRight,
            margin,
            padding,
            foreColor: null,
            ClassicTheme.Face,
            ClassicTheme.MonoFont,
            tip
        );

    private Label MakeCell(
        string text,
        ContentAlignment align,
        Padding margin,
        Padding padding,
        Color? foreColor,
        Color? backColor,
        Font? font,
        string? tip
    )
    {
        var label = ClassicTheme.MakeLabel(_tips, text, tip);
        label.AutoSize = false;
        label.AutoEllipsis = true;
        label.Dock = DockStyle.Fill;
        label.Margin = margin;
        label.Padding = padding;
        label.TextAlign = align;
        if (foreColor is { } fg)
        {
            label.ForeColor = fg;
        }

        if (backColor is { } bg)
        {
            label.BackColor = bg;
        }

        if (font is not null)
        {
            label.Font = font;
        }

        return label;
    }

    // Reserve 1px at the bottom of non-final rows so child backgrounds do not cover CellPaint lines.
    private static Padding RowMargin(bool isLastRow) =>
        isLastRow ? Padding.Empty : new Padding(0, 0, 0, 1);

    private static string FormatCount(int? value) =>
        value?.ToString("N0", CultureInfo.InvariantCulture) ?? "-";

    private static string FormatPercent(double? value) =>
        value is { } percent ? string.Create(CultureInfo.InvariantCulture, $"{percent:0.#}%") : "-";
}
