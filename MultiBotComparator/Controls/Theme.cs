namespace MultiBotComparator.Controls;

/// <summary>All colors used by the app for one theme.</summary>
public sealed record Palette
{
    public required string Name { get; init; }
    public required bool IsDark { get; init; }

    // Surfaces
    public required Color WindowBg { get; init; }      // gaps between panes, form background
    public required Color BarBg { get; init; }         // top control bar
    public required Color DrawerBg { get; init; }      // system prompt drawer
    public required Color Surface { get; init; }       // pane body / WebView background
    public required Color PaneHeader { get; init; }
    public required Color PaneFooter { get; init; }
    public required Color PaneBorder { get; init; }
    public required Color PaneBorderActive { get; init; } // while streaming

    // Text
    public required Color Text { get; init; }
    public required Color MutedText { get; init; }
    public required Color Accent { get; init; }

    // Inputs & buttons
    public required Color InputBg { get; init; }
    public required Color InputBorder { get; init; }
    public required Color ButtonBg { get; init; }
    public required Color ButtonBorder { get; init; }
    public required Color ButtonText { get; init; }
    public required Color PrimaryButton { get; init; }
    public required Color DangerButton { get; init; }
    public required Color WarnButton { get; init; }

    // Badges
    public required Color BadgeNeutral { get; init; }
    public required Color BadgeOk { get; init; }
    public required Color BadgeWarn { get; init; }
    public required Color BadgeError { get; init; }

    // Grids (comparison dialog)
    public required Color GridCell { get; init; }
    public required Color GridHeader { get; init; }
    public required Color GridLine { get; init; }
    public required Color GridSelection { get; init; }
    public required Color NaCell { get; init; }
    public required Color DiagonalCell { get; init; }
    public required Color DiffRemoved { get; init; }
    public required Color DiffAdded { get; init; }
    public required Color WinnerColumn { get; init; }
}

/// <summary>
/// Theme registry + a recursive applier. Controls opt into special colors through their
/// <c>Tag</c> string ("bar", "drawer", "paneHeader", "paneFooter", "paneBorder", "surface",
/// "inputBorder", "input", "muted", "accent", "badge", "primary", "keep").
/// "keep" means the owner manages the colors itself (toasts, stateful buttons).
/// </summary>
public static class Theme
{
    public static readonly Palette Dark = new()
    {
        Name = "dark",
        IsDark = true,
        WindowBg = Color.FromArgb(11, 13, 17),
        BarBg = Color.FromArgb(26, 30, 38),
        DrawerBg = Color.FromArgb(22, 25, 32),
        Surface = Color.FromArgb(20, 23, 29),
        PaneHeader = Color.FromArgb(38, 44, 56),
        PaneFooter = Color.FromArgb(32, 37, 47),
        PaneBorder = Color.FromArgb(72, 82, 102),
        PaneBorderActive = Color.FromArgb(88, 150, 255),
        Text = Color.FromArgb(238, 240, 244),
        MutedText = Color.FromArgb(170, 178, 192),
        Accent = Color.FromArgb(110, 172, 255),
        InputBg = Color.FromArgb(30, 34, 43),
        InputBorder = Color.FromArgb(90, 100, 122),
        ButtonBg = Color.FromArgb(52, 59, 74),
        ButtonBorder = Color.FromArgb(96, 106, 128),
        ButtonText = Color.White,
        PrimaryButton = Color.FromArgb(46, 110, 220),
        DangerButton = Color.FromArgb(190, 60, 60),
        WarnButton = Color.FromArgb(176, 120, 20),
        BadgeNeutral = Color.FromArgb(52, 60, 78),
        BadgeOk = Color.FromArgb(34, 100, 66),
        BadgeWarn = Color.FromArgb(120, 90, 30),
        BadgeError = Color.FromArgb(130, 45, 45),
        GridCell = Color.FromArgb(32, 36, 45),
        GridHeader = Color.FromArgb(46, 52, 66),
        GridLine = Color.FromArgb(70, 78, 96),
        GridSelection = Color.FromArgb(60, 86, 135),
        NaCell = Color.FromArgb(62, 62, 70),
        DiagonalCell = Color.FromArgb(46, 52, 64),
        DiffRemoved = Color.FromArgb(105, 38, 44),
        DiffAdded = Color.FromArgb(32, 92, 52),
        WinnerColumn = Color.FromArgb(34, 56, 42),
    };

    public static readonly Palette Light = new()
    {
        Name = "light",
        IsDark = false,
        WindowBg = Color.FromArgb(206, 212, 222),
        BarBg = Color.FromArgb(244, 246, 249),
        DrawerBg = Color.FromArgb(234, 238, 244),
        Surface = Color.White,
        PaneHeader = Color.FromArgb(222, 229, 239),
        PaneFooter = Color.FromArgb(234, 238, 244),
        PaneBorder = Color.FromArgb(150, 162, 182),
        PaneBorderActive = Color.FromArgb(31, 111, 235),
        Text = Color.FromArgb(24, 28, 36),
        MutedText = Color.FromArgb(82, 92, 110),
        Accent = Color.FromArgb(25, 95, 210),
        InputBg = Color.White,
        InputBorder = Color.FromArgb(140, 152, 172),
        ButtonBg = Color.FromArgb(226, 231, 239),
        ButtonBorder = Color.FromArgb(150, 162, 182),
        ButtonText = Color.FromArgb(24, 28, 36),
        PrimaryButton = Color.FromArgb(31, 111, 235),
        DangerButton = Color.FromArgb(200, 55, 55),
        WarnButton = Color.FromArgb(200, 130, 20),
        BadgeNeutral = Color.FromArgb(214, 221, 232),
        BadgeOk = Color.FromArgb(196, 236, 208),
        BadgeWarn = Color.FromArgb(250, 228, 180),
        BadgeError = Color.FromArgb(248, 205, 205),
        GridCell = Color.White,
        GridHeader = Color.FromArgb(226, 231, 239),
        GridLine = Color.FromArgb(190, 198, 212),
        GridSelection = Color.FromArgb(190, 214, 250),
        NaCell = Color.FromArgb(205, 208, 214),
        DiagonalCell = Color.FromArgb(226, 231, 239),
        DiffRemoved = Color.FromArgb(255, 210, 212),
        DiffAdded = Color.FromArgb(205, 240, 212),
        WinnerColumn = Color.FromArgb(226, 245, 230),
    };

    public static Palette Current { get; private set; } = Dark;

    public static event EventHandler? Changed;

    public static void Set(bool dark)
    {
        var next = dark ? Dark : Light;
        if (ReferenceEquals(next, Current)) return;
        Current = next;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Recursively colors a control tree according to type and Tag role.</summary>
    public static void Apply(Control root, Palette p)
    {
        // Owner-managed controls (and their children, e.g. the toast's label) are left alone.
        if (root is ToastBanner || root.Tag as string == "keep") return;
        ApplyOne(root, p);
        foreach (Control child in root.Controls)
            Apply(child, p);
    }

    private static void ApplyOne(Control c, Palette p)
    {
        string role = c.Tag as string ?? "";
        if (role == "keep" || c is ToastBanner) return;

        switch (role)
        {
            case "bar": c.BackColor = p.BarBg; c.ForeColor = p.Text; return;
            case "drawer": c.BackColor = p.DrawerBg; c.ForeColor = p.Text; return;
            case "paneHeader": c.BackColor = p.PaneHeader; c.ForeColor = p.Text; return;
            case "paneFooter": c.BackColor = p.PaneFooter; c.ForeColor = p.MutedText; return;
            case "paneBorder": c.BackColor = p.PaneBorder; return;
            case "surface": c.BackColor = p.Surface; c.ForeColor = p.Text; return;
            case "inputBorder": c.BackColor = p.InputBorder; return;
            case "input": c.BackColor = p.InputBg; c.ForeColor = p.Text; return;
            case "muted": c.ForeColor = p.MutedText; return;
            case "accent": c.ForeColor = p.Accent; return;
            case "badge": c.ForeColor = p.Text; return; // owner sets BackColor by state
            case "primary":
                if (c is Button pb) StyleButton(pb, p, p.PrimaryButton, Color.White);
                return;
        }

        switch (c)
        {
            case Form f: f.BackColor = p.WindowBg; f.ForeColor = p.Text; break;
            case Button b: StyleButton(b, p, p.ButtonBg, p.ButtonText); break;
            case TextBox t: t.BackColor = p.InputBg; t.ForeColor = p.Text; break;
            case ComboBox cb: cb.BackColor = p.InputBg; cb.ForeColor = p.Text; break;
            case CheckBox chk: chk.ForeColor = p.Text; break;
            case TrackBar tb: tb.BackColor = p.DrawerBg; break;
            case Label l: l.ForeColor = p.Text; break;
            case TabPage tp: tp.BackColor = p.Surface; tp.ForeColor = p.Text; break;
            case DataGridView g: StyleGrid(g, p); break;
            case Panel or TableLayoutPanel or FlowLayoutPanel: c.BackColor = p.WindowBg; c.ForeColor = p.Text; break;
        }
    }

    public static void StyleButton(Button b, Palette p, Color back, Color fore)
    {
        b.FlatStyle = FlatStyle.Flat;
        b.BackColor = back;
        b.ForeColor = fore;
        b.FlatAppearance.BorderColor = p.ButtonBorder;
        b.FlatAppearance.BorderSize = 1;
    }

    public static void StyleGrid(DataGridView g, Palette p)
    {
        g.BackgroundColor = p.Surface;
        g.GridColor = p.GridLine;
        g.EnableHeadersVisualStyles = false;
        g.DefaultCellStyle.BackColor = p.GridCell;
        g.DefaultCellStyle.ForeColor = p.Text;
        g.DefaultCellStyle.SelectionBackColor = p.GridSelection;
        g.DefaultCellStyle.SelectionForeColor = p.Text;
        g.ColumnHeadersDefaultCellStyle.BackColor = p.GridHeader;
        g.ColumnHeadersDefaultCellStyle.ForeColor = p.Text;
        g.ColumnHeadersDefaultCellStyle.SelectionBackColor = p.GridHeader;
        g.RowHeadersDefaultCellStyle.BackColor = p.GridHeader;
        g.RowHeadersDefaultCellStyle.ForeColor = p.Text;
        g.RowHeadersDefaultCellStyle.SelectionBackColor = p.GridHeader;
    }
}
