namespace MultiBotComparator.Controls;

public enum ToastKind { Info, Success, Warning, Error }

/// <summary>
/// Non-blocking status strip. Docked (not overlaid) so it never fights WebView2's HWND airspace.
/// </summary>
public sealed class ToastBanner : Panel
{
    private readonly Label _label;
    private readonly System.Windows.Forms.Timer _hideTimer;

    public ToastBanner()
    {
        Height = 26;
        Visible = false;
        Padding = new Padding(8, 0, 8, 0);

        _label = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.White,
            AutoEllipsis = true,
            Font = new Font("Segoe UI", 9f, FontStyle.Regular),
        };
        _label.Click += (_, _) => HideToast();
        Controls.Add(_label);

        _hideTimer = new System.Windows.Forms.Timer();
        _hideTimer.Tick += (_, _) => HideToast();
    }

    public void ShowToast(string text, ToastKind kind = ToastKind.Info, int durationMs = 3500)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            BeginInvoke(() => ShowToast(text, kind, durationMs));
            return;
        }

        BackColor = kind switch
        {
            ToastKind.Success => Color.FromArgb(34, 120, 74),
            ToastKind.Warning => Color.FromArgb(160, 112, 20),
            ToastKind.Error => Color.FromArgb(170, 50, 50),
            _ => Color.FromArgb(44, 62, 102),
        };
        string icon = kind switch
        {
            ToastKind.Success => "✓ ",
            ToastKind.Warning => "⚠ ",
            ToastKind.Error => "✕ ",
            _ => "ℹ ",
        };
        _label.Text = icon + text;
        Visible = true;
        BringToFront();

        _hideTimer.Stop();
        if (durationMs > 0)
        {
            _hideTimer.Interval = durationMs;
            _hideTimer.Start();
        }
    }

    public void HideToast()
    {
        _hideTimer.Stop();
        Visible = false;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _hideTimer.Dispose();
        base.Dispose(disposing);
    }
}
