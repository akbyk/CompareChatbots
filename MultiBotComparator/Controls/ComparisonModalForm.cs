using System.Globalization;
using MultiBotComparator.Models;
using MultiBotComparator.Services;

namespace MultiBotComparator.Controls;

/// <summary>Modal dialog: 3×3 similarity matrices, per-pane metrics, and code-block line diffs.</summary>
public sealed class ComparisonModalForm : Form
{
    private static Palette P => Theme.Current;

    private readonly IReadOnlyList<ComparisonRound> _rounds;
    private readonly ComboBox _turnCombo;
    private readonly DataGridView _jaccardGrid;
    private readonly DataGridView _cosineGrid;
    private readonly DataGridView _metricsGrid;
    private readonly ComboBox _pairCombo;
    private readonly DataGridView _diffGrid;
    private readonly Label _diffInfo;

    private ComparisonRound _round;

    public ComparisonModalForm(IReadOnlyList<ComparisonRound> rounds)
    {
        if (rounds.Count == 0) throw new ArgumentException("No rounds to compare.", nameof(rounds));
        _rounds = rounds;
        _round = rounds[^1];

        Text = "Comparison Matrix & Code Diff";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1100, 720);
        MinimumSize = new Size(800, 500);
        BackColor = P.WindowBg;
        ForeColor = P.Text;
        Font = new Font("Segoe UI", 9.5f);
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };

        // ---------- top: turn selector ----------
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(8, 6, 8, 0), Tag = "bar" };
        top.Controls.Add(new Label { Text = "Turn:", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
        _turnCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 520 };
        foreach (var r in rounds)
            _turnCombo.Items.Add($"#{r.TurnId}  {Truncate(r.Prompt.ReplaceLineEndings(" "), 70)}");
        _turnCombo.SelectedIndex = rounds.Count - 1;
        _turnCombo.SelectedIndexChanged += (_, _) => { _round = _rounds[_turnCombo.SelectedIndex]; RefreshAll(); };
        top.Controls.Add(_turnCombo);

        var tabs = new TabControl { Dock = DockStyle.Fill };

        // ---------- tab 1: similarity ----------
        var simTab = new TabPage("Similarity Matrix") { BackColor = P.Surface };
        var simLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Padding = new Padding(8), Tag = "surface" };
        simLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        simLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        simLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        simLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        simLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        simLayout.Controls.Add(Caption("Jaccard — 2/3-gram word shingles"), 0, 0);
        simLayout.Controls.Add(Caption("Cosine — TF-IDF unigram vectors"), 1, 0);
        _jaccardGrid = CreateGrid();
        _cosineGrid = CreateGrid();
        simLayout.Controls.Add(_jaccardGrid, 0, 1);
        simLayout.Controls.Add(_cosineGrid, 1, 1);
        var legend = new Label
        {
            AutoSize = true,
            Tag = "muted",
            Text = $"Green ≥ {ComparisonAnalyzer.ConsensusThreshold:P0} = consensus · Red = outlier/divergent · N/A = pane errored, timed out or was stopped (excluded).",
            Margin = new Padding(0, 6, 0, 0),
        };
        simLayout.Controls.Add(legend, 0, 2);
        simLayout.SetColumnSpan(legend, 2);
        simTab.Controls.Add(simLayout);

        // ---------- tab 2: metrics ----------
        var metricsTab = new TabPage("Metrics") { BackColor = P.Surface };
        _metricsGrid = CreateGrid();
        _metricsGrid.Dock = DockStyle.Fill;
        metricsTab.Controls.Add(_metricsGrid);

        // ---------- tab 3: code diff ----------
        var diffTab = new TabPage("Code Block Diff") { BackColor = P.Surface };
        var diffTop = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 36, Padding = new Padding(6, 6, 6, 0), Tag = "surface" };
        diffTop.Controls.Add(new Label { Text = "Compare:", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
        _pairCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
        _pairCombo.Items.AddRange(new object[] { "Bot A  vs  Bot B", "Bot B  vs  Bot C", "Bot A  vs  Bot C" });
        _pairCombo.SelectedIndex = 0;
        _pairCombo.SelectedIndexChanged += (_, _) => RefreshDiff();
        diffTop.Controls.Add(_pairCombo);
        _diffInfo = new Label { AutoSize = true, Tag = "muted", Margin = new Padding(12, 6, 0, 0) };
        diffTop.Controls.Add(_diffInfo);

        _diffGrid = CreateGrid();
        _diffGrid.Dock = DockStyle.Fill;
        _diffGrid.Font = new Font("Consolas", 9.5f);
        _diffGrid.ColumnHeadersVisible = true;
        _diffGrid.RowHeadersVisible = false;
        _diffGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        _diffGrid.Columns.Add("ln", "#");
        _diffGrid.Columns.Add("left", "Left");
        _diffGrid.Columns.Add("rn", "#");
        _diffGrid.Columns.Add("right", "Right");
        _diffGrid.Columns[0].Width = 40;
        _diffGrid.Columns[2].Width = 40;
        _diffGrid.Columns[1].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        _diffGrid.Columns[3].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        _diffGrid.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
        diffTab.Controls.Add(_diffGrid);
        diffTab.Controls.Add(diffTop);

        tabs.TabPages.Add(simTab);
        tabs.TabPages.Add(metricsTab);
        tabs.TabPages.Add(diffTab);

        Controls.Add(tabs);
        Controls.Add(top);

        Theme.Apply(this, P);
        RefreshAll();
    }

    // ==================================================================
    private void RefreshAll()
    {
        FillMatrix(_jaccardGrid, _round.Similarity?.Jaccard);
        FillMatrix(_cosineGrid, _round.Similarity?.Cosine);
        FillMetrics();
        RefreshDiff();
    }

    private string PaneLabel(int i)
    {
        var r = i < _round.Responses.Length ? _round.Responses[i] : null;
        string model = r?.Model ?? "?";
        int slash = model.IndexOf('/');
        if (slash >= 0) model = model[(slash + 1)..];
        return $"Bot {(char)('A' + i)}\n{Truncate(model, 28)}";
    }

    private void FillMatrix(DataGridView grid, double?[,]? m)
    {
        grid.Columns.Clear();
        grid.Rows.Clear();
        int n = _round.Responses.Length;
        grid.RowHeadersVisible = true;
        grid.RowHeadersWidth = 170;
        for (int j = 0; j < n; j++) grid.Columns.Add($"c{j}", PaneLabel(j));
        for (int i = 0; i < n; i++)
        {
            int row = grid.Rows.Add();
            grid.Rows[row].HeaderCell.Value = PaneLabel(i).Replace('\n', ' ');
            grid.Rows[row].Height = 48;
            for (int j = 0; j < n; j++)
            {
                var cell = grid.Rows[row].Cells[j];
                double? v = m?[i, j];
                cell.Value = v is null ? "N/A" : v.Value.ToString("P1", CultureInfo.InvariantCulture);
                cell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
                cell.Style.BackColor = HeatColor(v, i == j);
                cell.Style.ForeColor = v is null || i == j ? P.Text : Color.White;
            }
        }
    }

    private static Color HeatColor(double? v, bool diagonal)
    {
        if (v is null) return P.NaCell;
        if (diagonal) return P.DiagonalCell;
        double t = Math.Clamp(v.Value / ComparisonAnalyzer.ConsensusThreshold, 0, 1);
        // red (divergent) → amber → green (consensus)
        int r = (int)(170 - 120 * t);
        int g = (int)(55 + 95 * t);
        int b = 60;
        return Color.FromArgb(r, g, b);
    }

    private void FillMetrics()
    {
        var g = _metricsGrid;
        g.Columns.Clear();
        g.Rows.Clear();
        int n = _round.Responses.Length;
        g.RowHeadersVisible = true;
        g.RowHeadersWidth = 210;
        for (int j = 0; j < n; j++) g.Columns.Add($"p{j}", PaneLabel(j).Replace('\n', ' '));

        void Row(string label, Func<ResponseMetrics, string> f)
        {
            int idx = g.Rows.Add();
            g.Rows[idx].HeaderCell.Value = label;
            for (int j = 0; j < n; j++)
            {
                var r = _round.Responses[j];
                g.Rows[idx].Cells[j].Value = r is null ? "—" : f(r);
            }
        }

        var inv = CultureInfo.InvariantCulture;
        Row("Status", r => r.Status == ResponseStatus.Completed ? "✓ Completed" : $"✕ {r.Status}");
        Row("Model (resolved)", r => r.Model);
        Row("TTFT", r => r.TtftMs is null ? "N/A" : $"{r.TtftMs} ms");
        Row("Total time", r => $"{r.TotalMs / 1000.0:0.00} s");
        Row("Completion tokens", r => r.CompletionTokens is null ? "N/A" : r.CompletionTokens + (r.TokensEstimated ? " (est.)" : ""));
        Row("Tokens / sec", r => r.IsValid ? r.TokensPerSecond.ToString("0.0", inv) : "N/A");
        Row("Characters", r => r.CharCount.ToString(inv));
        Row("Words", r => r.WordCount.ToString(inv));
        Row("Type-Token Ratio", r => r.IsValid ? r.TypeTokenRatio.ToString("0.000", inv) : "N/A");
        Row("Headers", r => r.IsValid ? r.HeaderCount.ToString(inv) : "N/A");
        Row("List items", r => r.IsValid ? r.ListItemCount.ToString(inv) : "N/A");
        Row("Code blocks", r => r.IsValid ? r.CodeBlockCount.ToString(inv) : "N/A");
        Row("Links", r => r.IsValid ? r.LinkCount.ToString(inv) : "N/A");
        Row("Flesch-Kincaid grade", r => r.IsValid && r.ReadabilityGrade.HasValue ? r.ReadabilityGrade.Value.ToString("0.0", inv) : "N/A");
        Row("Reasoning / answer chars", r => r.ReasoningOverhead.HasValue ? r.ReasoningOverhead.Value.ToString("0.00", inv) + "×" : "N/A");
        Row("Badges", r => _round.Winners.TryGetValue(r.PaneIndex, out var w) ? string.Join(", ", w) : "");
        Row("Error", r => r.Status == ResponseStatus.Completed ? "" : r.ErrorMessage ?? "");

        // Highlight winners' columns lightly
        foreach (var (pane, _) in _round.Winners)
            if (pane < n) g.Columns[pane].DefaultCellStyle.BackColor = P.WinnerColumn;
    }

    private void RefreshDiff()
    {
        (int a, int b) = _pairCombo.SelectedIndex switch
        {
            1 => (1, 2),
            2 => (0, 2),
            _ => (0, 1),
        };
        _diffGrid.Rows.Clear();
        _diffGrid.Columns[1].HeaderText = PaneLabel(a).Replace('\n', ' ');
        _diffGrid.Columns[3].HeaderText = PaneLabel(b).Replace('\n', ' ');

        var ra = a < _round.Responses.Length ? _round.Responses[a] : null;
        var rb = b < _round.Responses.Length ? _round.Responses[b] : null;
        if (ra is not { IsValid: true } || rb is not { IsValid: true })
        {
            _diffInfo.Text = "N/A — one of the panes did not complete successfully.";
            return;
        }

        var ca = ComparisonAnalyzer.ExtractFirstCodeBlock(ra.Content);
        var cb = ComparisonAnalyzer.ExtractFirstCodeBlock(rb.Content);
        if (ca is null || cb is null)
        {
            _diffInfo.Text = ca is null && cb is null
                ? "Neither response contains a fenced code block."
                : $"Only {(ca is null ? PaneLabel(b) : PaneLabel(a)).Replace('\n', ' ')} contains a fenced code block.";
            var only = ca ?? cb;
            if (only is not null)
            {
                int ln = 1;
                foreach (var line in only.Code.Replace("\r\n", "\n").Split('\n'))
                {
                    _diffGrid.Rows.Add(ca is null ? "" : ln.ToString(), ca is null ? "" : line,
                                       cb is null ? "" : ln.ToString(), cb is null ? "" : line);
                    ln++;
                }
            }
            return;
        }

        var diff = ComparisonAnalyzer.DiffLines(ca.Code, cb.Code);
        int same = diff.Count(d => d.Kind == DiffKind.Same);
        _diffInfo.Text = $"Languages: {Or(ca.Language)} / {Or(cb.Language)} · {same}/{diff.Count} aligned lines identical";

        int l = 0, r = 0;
        _diffGrid.SuspendLayout();
        foreach (var d in diff)
        {
            string ln = d.Left is null ? "" : (++l).ToString();
            string rn = d.Right is null ? "" : (++r).ToString();
            int idx = _diffGrid.Rows.Add(ln, d.Left ?? "", rn, d.Right ?? "");
            var row = _diffGrid.Rows[idx];
            switch (d.Kind)
            {
                case DiffKind.Removed:
                    row.Cells[1].Style.BackColor = P.DiffRemoved;
                    break;
                case DiffKind.Added:
                    row.Cells[3].Style.BackColor = P.DiffAdded;
                    break;
                case DiffKind.Changed:
                    row.Cells[1].Style.BackColor = P.DiffRemoved;
                    row.Cells[3].Style.BackColor = P.DiffAdded;
                    break;
            }
        }
        _diffGrid.ResumeLayout();

        static string Or(string s) => string.IsNullOrEmpty(s) ? "(none)" : s;
    }

    // ==================================================================
    private static DataGridView CreateGrid()
    {
        var g = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            SelectionMode = DataGridViewSelectionMode.CellSelect,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            BorderStyle = BorderStyle.None,
            EnableHeadersVisualStyles = false,
            ColumnHeadersHeight = 44,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
        };
        Theme.StyleGrid(g, P);
        return g;
    }

    private static Label Caption(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Font = new Font("Segoe UI Semibold", 10f),
        Margin = new Padding(0, 0, 0, 6),
    };

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
