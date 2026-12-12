using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Web.WebView2.Core;
using MultiBotComparator.Controls;
using MultiBotComparator.Models;
using MultiBotComparator.Properties;
using MultiBotComparator.Services;

namespace MultiBotComparator;

/// <summary>Single-view shell: top bar, collapsible drawer, prompt box, three comparison panes.</summary>
public sealed class MainForm : Form
{
    private const int PaneCount = 3;
    private const string KeyPrefix = "sk-or-";
    private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("MultiBotComparator.v1");

    private enum BadgeState { Neutral, Ok, Warn, Error }

    private readonly OpenRouterClient _client = new();
    private readonly BotPaneControl[] _panes = new BotPaneControl[PaneCount];
    private readonly List<ComparisonRound> _rounds = new();

    // top bar
    private readonly TextBox _apiKeyBox;
    private readonly Label _keyValidation;
    private readonly Label _quotaBadge;
    private readonly CheckBox _keepHistoryCheck;
    private readonly Button _sendButton;
    private readonly Button _retryButton;
    private readonly Button _refreshButton;
    private readonly Button _compareButton;
    private readonly Button _exportButton;
    private readonly Button _drawerButton;
    private readonly Button _themeButton;

    // drawer
    private readonly Panel _drawer;
    private readonly TextBox _systemPromptBox;
    private readonly TrackBar _temperatureBar;
    private readonly Label _temperatureLabel;

    // prompt + toast
    private readonly TextBox _promptBox;
    private readonly ToastBanner _toast;
    private readonly System.Windows.Forms.Timer _keyDebounce;

    private CancellationTokenSource _cts = new();
    private Task _runTask = Task.CompletedTask;
    private bool _isRunning;
    private bool _modelsLoaded;
    private int _turnId;
    private int _generation; // bumped by Refresh so stale rounds are dropped
    private string? _quotaText;
    private BadgeState _quotaState = BadgeState.Neutral;

    // Latest round + the exact request that produced it (used by "Retry failed")
    private ComparisonRound? _lastRound;
    private PromptRequest? _lastRequest;

    public MainForm()
    {
        Text = "Multi-Bot Comparator — OpenRouter Free Models";
        Size = new Size(1500, 920);
        MinimumSize = new Size(1000, 600);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.5f);

        // ================= Top control bar =================
        var topBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 46,
            Padding = new Padding(8, 8, 8, 0),
            WrapContents = false,
            Tag = "bar",
        };

        topBar.Controls.Add(BarLabel("API Key:"));
        _apiKeyBox = new TextBox
        {
            UseSystemPasswordChar = true,
            Width = 280,
            PlaceholderText = "sk-or-v1-…",
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 2, 4, 0),
        };
        _apiKeyBox.TextChanged += OnApiKeyChanged;
        topBar.Controls.Add(_apiKeyBox);

        _keyValidation = new Label { AutoSize = true, Margin = new Padding(0, 5, 8, 0), Tag = "keep" };
        topBar.Controls.Add(_keyValidation);

        _quotaBadge = new Label
        {
            AutoSize = true,
            Text = "Quota: —",
            Padding = new Padding(6, 3, 6, 3),
            Margin = new Padding(0, 2, 10, 0),
            Tag = "badge",
        };
        topBar.Controls.Add(_quotaBadge);

        _keepHistoryCheck = new CheckBox
        {
            Text = "Keep history on model switch",
            AutoSize = true,
            Checked = Settings.Default.KeepHistoryOnModelSwitch,
            Margin = new Padding(0, 4, 10, 0),
        };
        _keepHistoryCheck.CheckedChanged += (_, _) =>
        {
            foreach (var p in _panes) p.KeepHistoryOnModelSwitch = _keepHistoryCheck.Checked;
            Settings.Default.KeepHistoryOnModelSwitch = _keepHistoryCheck.Checked;
            Settings.Default.Save();
        };
        topBar.Controls.Add(_keepHistoryCheck);

        _sendButton = BarButton("▶ Send", "keep");
        _sendButton.Click += async (_, _) => await OnSendOrStopAsync();
        _retryButton = BarButton("↻ Retry failed", "keep");
        _retryButton.Visible = false;
        _retryButton.Click += async (_, _) => await RetryFailedAsync();
        _refreshButton = BarButton("⟳ Refresh Chats");
        _refreshButton.Click += async (_, _) => await RefreshChatsAsync();
        _compareButton = BarButton("▦ Compare Matrix / Code Diff");
        _compareButton.Click += (_, _) => OpenComparison();
        _exportButton = BarButton("⇩ Export (.md)");
        _exportButton.Click += (_, _) => ExportMarkdown();
        _drawerButton = BarButton("⚙ System Prompt ▾");
        _drawerButton.Click += (_, _) => ToggleDrawer();
        _themeButton = BarButton("☀ Light");
        _themeButton.Click += (_, _) => ToggleTheme();
        topBar.Controls.AddRange(new Control[]
        {
            _sendButton, _retryButton, _refreshButton, _compareButton, _exportButton, _drawerButton, _themeButton,
        });

        // ================= Collapsible drawer =================
        _drawer = new Panel { Dock = DockStyle.Top, Height = 124, Visible = false, Padding = new Padding(10, 6, 10, 8), Tag = "drawer" };
        var drawerLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Tag = "drawer" };
        drawerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        drawerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 280));
        drawerLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        drawerLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        drawerLayout.Controls.Add(new Label { Text = "System Prompt (shared by all three panes)", AutoSize = true }, 0, 0);
        _temperatureLabel = new Label { AutoSize = true };
        drawerLayout.Controls.Add(_temperatureLabel, 1, 0);
        _systemPromptBox = new TextBox
        {
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            Text = Settings.Default.SystemPrompt,
            PlaceholderText = "e.g. You are a concise senior C# engineer.",
        };
        _systemPromptBox.Leave += (_, _) => { Settings.Default.SystemPrompt = _systemPromptBox.Text; Settings.Default.Save(); };
        drawerLayout.Controls.Add(Framed(_systemPromptBox, 4), 0, 1);
        _temperatureBar = new TrackBar
        {
            Minimum = 0,
            Maximum = 200,
            TickFrequency = 25,
            SmallChange = 5,
            LargeChange = 25,
            Dock = DockStyle.Top,
            Value = (int)Math.Round(Math.Clamp(Settings.Default.Temperature, 0, 2) * 100),
        };
        _temperatureBar.ValueChanged += (_, _) =>
        {
            UpdateTemperatureLabel();
            Settings.Default.Temperature = Temperature;
            Settings.Default.Save();
        };
        drawerLayout.Controls.Add(_temperatureBar, 1, 1);
        _drawer.Controls.Add(drawerLayout);
        UpdateTemperatureLabel();

        // ================= Global toast =================
        _toast = new ToastBanner { Dock = DockStyle.Top };

        // ================= Prompt input =================
        var promptPanel = new Panel { Dock = DockStyle.Top, Height = 90, Padding = new Padding(9, 8, 9, 6) };
        _promptBox = new TextBox
        {
            Multiline = true,
            AcceptsReturn = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            Font = new Font("Segoe UI", 10.5f),
            PlaceholderText = "Type a prompt…  (Enter = send to all three · Shift+Enter = new line)",
        };
        _promptBox.KeyDown += OnPromptKeyDown;
        promptPanel.Controls.Add(Framed(_promptBox, 6));

        // ================= Three-pane workspace =================
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = PaneCount,
            RowCount = 1,
            Padding = new Padding(5, 0, 5, 5),
        };
        for (int i = 0; i < PaneCount; i++)
        {
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / PaneCount));
            var pane = new BotPaneControl(i, _client) { KeepHistoryOnModelSwitch = _keepHistoryCheck.Checked };
            pane.StreamingStateChanged += (_, _) => UpdateButtons();
            _panes[i] = pane;
            grid.Controls.Add(pane, i, 0);
        }
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // Dock order: Fill first, then top-docked items in reverse visual order
        Controls.Add(grid);
        Controls.Add(promptPanel);
        Controls.Add(_toast);
        Controls.Add(_drawer);
        Controls.Add(topBar);

        _keyDebounce = new System.Windows.Forms.Timer { Interval = 900 };
        _keyDebounce.Tick += async (_, _) => { _keyDebounce.Stop(); await RefreshQuotaAsync(); };

        Theme.Set(Settings.Default.DarkMode);
        ApplyTheme(Theme.Current);

        _apiKeyBox.Text = LoadApiKey(); // triggers validation
        UpdateButtons();
    }

    private double Temperature => _temperatureBar.Value / 100.0;
    private string ApiKey => _apiKeyBox.Text.Trim();
    private bool IsKeyValid => ApiKey.StartsWith(KeyPrefix, StringComparison.Ordinal) && ApiKey.Length > KeyPrefix.Length + 8;

    // ==================================================================
    // Startup
    // ==================================================================
    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _toast.ShowToast("Loading free models and starting WebView2…", ToastKind.Info, 0);

        // Model discovery does NOT need the key and runs in parallel with WebView2 startup.
        var modelsTask = DiscoverModelsAsync();
        var webTask = InitializeWebViewsAsync();

        await Task.WhenAll(modelsTask, webTask);
        if (_modelsLoaded) _toast.HideToast();
        UpdateButtons();
        _promptBox.Focus();
    }

    private async Task InitializeWebViewsAsync()
    {
        try
        {
            string userData = Path.Combine(Path.GetTempPath(), "MultiBotComparator_WebView2");
            // ONE shared environment → one Browser/GPU/Network process tree for all three panes.
            var env = await CoreWebView2Environment.CreateAsync(null, userData);
            await Task.WhenAll(_panes.Select(p => p.InitializeAsync(env)));
        }
        catch (Exception ex)
        {
            _toast.ShowToast("WebView2 Runtime not available: " + ex.Message, ToastKind.Error, 0);
        }
    }

    private async Task DiscoverModelsAsync()
    {
        var list = new List<OpenRouterModelInfo> { OpenRouterModelInfo.FreeRouter };
        List<OpenRouterModelInfo> discovered = new();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            discovered = await _client.GetFreeTextModelsAsync(cts.Token);
            list.AddRange(discovered);
        }
        catch (Exception ex)
        {
            _toast.ShowToast("Model discovery failed (" + ex.Message + "). Only the openrouter/free auto-router is available.", ToastKind.Warning, 8000);
        }

        int[] initial = PickDistinctDefaults(list);
        for (int i = 0; i < PaneCount; i++) _panes[i].BindModels(list, initial[i]);
        _modelsLoaded = true;
        if (discovered.Count > 0)
            _toast.ShowToast($"Discovered {discovered.Count} free text models.", ToastKind.Success);
    }

    /// <summary>Prefers three different providers so the very first comparison is meaningful.</summary>
    private static int[] PickDistinctDefaults(List<OpenRouterModelInfo> list)
    {
        var picks = new List<int>();
        var providers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < list.Count && picks.Count < PaneCount; i++)
            if (providers.Add(list[i].Provider)) picks.Add(i);
        for (int i = 0; i < list.Count && picks.Count < PaneCount; i++)
            if (!picks.Contains(i)) picks.Add(i);
        while (picks.Count < PaneCount) picks.Add(0);
        return picks.ToArray();
    }

    // ==================================================================
    // Theme
    // ==================================================================
    private void ToggleTheme()
    {
        Theme.Set(!Theme.Current.IsDark);
        Settings.Default.DarkMode = Theme.Current.IsDark;
        Settings.Default.Save();
        ApplyTheme(Theme.Current);
    }

    private void ApplyTheme(Palette p)
    {
        SuspendLayout();
        Theme.Apply(this, p);
        foreach (var pane in _panes) pane.ApplyTheme(p);
        _keyValidation.ForeColor = p.DangerButton;
        _themeButton.Text = p.IsDark ? "☀ Light" : "🌙 Dark";
        ApplyQuotaColor();
        UpdateButtons();
        ResumeLayout(true);
    }

    private void ApplyQuotaColor()
    {
        var p = Theme.Current;
        _quotaBadge.BackColor = _quotaState switch
        {
            BadgeState.Ok => p.BadgeOk,
            BadgeState.Warn => p.BadgeWarn,
            BadgeState.Error => p.BadgeError,
            _ => p.BadgeNeutral,
        };
        _quotaBadge.ForeColor = p.Text;
    }

    // ==================================================================
    // API key (DPAPI) + quota
    // ==================================================================
    private void OnApiKeyChanged(object? sender, EventArgs e)
    {
        if (ApiKey.Length == 0)
            _keyValidation.Text = "Enter your OpenRouter key";
        else if (!ApiKey.StartsWith(KeyPrefix, StringComparison.Ordinal))
            _keyValidation.Text = $"Key must start with \"{KeyPrefix}\"";
        else if (!IsKeyValid)
            _keyValidation.Text = "Key looks too short";
        else
            _keyValidation.Text = "";

        if (IsKeyValid)
        {
            SaveApiKey(ApiKey);
            _keyDebounce.Stop();
            _keyDebounce.Start();
        }
        else
        {
            _quotaBadge.Text = "Quota: —";
            _quotaState = BadgeState.Neutral;
            ApplyQuotaColor();
        }
        UpdateButtons();
    }

    private static string LoadApiKey()
    {
        try
        {
            string enc = Settings.Default.EncryptedApiKey;
            if (string.IsNullOrEmpty(enc)) return "";
            byte[] plain = ProtectedData.Unprotect(Convert.FromBase64String(enc), DpapiEntropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return ""; // corrupted or from another Windows user → ask again
        }
    }

    private static void SaveApiKey(string key)
    {
        try
        {
            byte[] enc = ProtectedData.Protect(Encoding.UTF8.GetBytes(key), DpapiEntropy, DataProtectionScope.CurrentUser);
            Settings.Default.EncryptedApiKey = Convert.ToBase64String(enc);
            Settings.Default.Save();
        }
        catch { /* non-fatal */ }
    }

    private async Task RefreshQuotaAsync()
    {
        if (!IsKeyValid) return;
        _quotaBadge.Text = "Quota: checking…";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var status = await _client.GetKeyStatusAsync(ApiKey, cts.Token);
            _quotaText = status.BadgeText;
            _quotaBadge.Text = status.BadgeText;
            _quotaState = status.IsValid ? BadgeState.Ok : BadgeState.Error;
        }
        catch (Exception ex)
        {
            _quotaBadge.Text = "Quota: unavailable";
            _quotaState = BadgeState.Warn;
            _toast.ShowToast("Quota check failed: " + ex.Message, ToastKind.Warning);
        }
        ApplyQuotaColor();
    }

    // ==================================================================
    // Send / Stop
    // ==================================================================
    private void OnPromptKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter && !e.Shift)
        {
            e.SuppressKeyPress = true; // no newline
            if (!_isRunning) _ = OnSendOrStopAsync();
        }
    }

    private async Task OnSendOrStopAsync()
    {
        if (_isRunning)
        {
            _cts.Cancel();
            _toast.ShowToast("Stopping…", ToastKind.Warning, 2000);
            return;
        }

        string prompt = _promptBox.Text.Trim();
        if (!IsKeyValid)
        {
            _toast.ShowToast($"Enter a valid OpenRouter API key (starts with \"{KeyPrefix}\").", ToastKind.Error);
            _apiKeyBox.Focus();
            return;
        }
        if (prompt.Length == 0) { _promptBox.Focus(); return; }
        if (!_modelsLoaded) { _toast.ShowToast("Models are still loading…", ToastKind.Warning); return; }

        int generation = _generation;
        int turnId = ++_turnId;
        var request = new PromptRequest(turnId, prompt, ApiKey, _systemPromptBox.Text.Trim(), Temperature);

        // A new prompt supersedes the previous round: it can no longer be retried.
        _lastRound = null;
        _lastRequest = null;

        BeginRun();
        _promptBox.Clear();

        ResponseMetrics[] results;
        try
        {
            // Non-blocking fan-out: each pane isolates its own failures.
            var all = Task.WhenAll(_panes.Select(p => p.SendPromptAsync(request, _cts.Token)));
            _runTask = all;
            results = await all;
        }
        finally
        {
            EndRun();
        }

        if (generation != _generation || IsDisposed) return; // Refresh happened meanwhile

        var round = new ComparisonRound
        {
            TurnId = turnId,
            Prompt = prompt,
            SystemPrompt = request.SystemPrompt,
            Temperature = request.Temperature,
            Responses = results.Cast<ResponseMetrics?>().ToArray(),
        };
        RecomputeRound(round);
        _rounds.Add(round);
        _lastRound = round;
        _lastRequest = request;

        ReportRoundOutcome(round, afterRetry: false);
        UpdateButtons();
    }

    /// <summary>
    /// Resends the SAME prompt (same system prompt + temperature) only to panes whose answer
    /// failed, timed out or was stopped. Successful answers are kept, so only the failed
    /// panes spend quota. A pane's model can be switched before retrying.
    /// </summary>
    private async Task RetryFailedAsync()
    {
        if (_isRunning || _lastRound is null || _lastRequest is null) return;
        if (!IsKeyValid) { _toast.ShowToast("Enter a valid API key first.", ToastKind.Error); return; }

        var failed = FailedPaneIndexes(_lastRound);
        if (failed.Count == 0) { UpdateButtons(); return; }

        var round = _lastRound;
        int generation = _generation;
        var request = _lastRequest with { ApiKey = ApiKey };

        BeginRun();
        ResponseMetrics[] results;
        try
        {
            var all = Task.WhenAll(failed.Select(i => _panes[i].SendPromptAsync(request, _cts.Token, isRetry: true)));
            _runTask = all;
            results = await all;
        }
        finally
        {
            EndRun();
        }

        if (generation != _generation || IsDisposed || !ReferenceEquals(round, _lastRound)) return;

        for (int k = 0; k < failed.Count; k++)
            round.Responses[failed[k]] = results[k];
        RecomputeRound(round);
        ReportRoundOutcome(round, afterRetry: true);
        UpdateButtons();
    }

    private static List<int> FailedPaneIndexes(ComparisonRound round) =>
        Enumerable.Range(0, round.Responses.Length).Where(i => round.Responses[i] is not { IsValid: true }).ToList();

    /// <summary>Recomputes similarity + winner badges and pushes badges to every pane.</summary>
    private void RecomputeRound(ComparisonRound round)
    {
        round.Similarity = ComparisonAnalyzer.ComputeSimilarity(round.Responses);
        round.Winners = ComparisonAnalyzer.ComputeWinners(round.Responses);
        for (int i = 0; i < PaneCount; i++)
        {
            var badges = round.Winners.TryGetValue(i, out var w) ? w : new List<string>();
            _panes[i].PostBadges(round.TurnId, badges); // empty list clears stale badges
        }
    }

    private void ReportRoundOutcome(ComparisonRound round, bool afterRetry)
    {
        int ok = round.Responses.Count(r => r is { IsValid: true });
        if (ok == PaneCount)
        {
            if (afterRetry) _toast.ShowToast("All three panes have an answer now. Metrics updated.", ToastKind.Success);
            return;
        }

        int failed = PaneCount - ok;
        bool userStopped = round.Responses.All(r => r is null || r.IsValid || r.Status == ResponseStatus.Stopped);
        string what = userStopped ? "stopped" : "failed";
        string tip = $"Click \"↻ Retry failed\" to resend the same prompt to {(failed == 1 ? "that pane" : "those panes")} only"
                     + " (you can switch a pane's model first).";
        _toast.ShowToast(ok == 0
            ? $"All three panes {what}. {tip}"
            : $"{ok}/{PaneCount} panes answered, {failed} {what}. {tip}",
            userStopped ? ToastKind.Warning : ToastKind.Error, 9000);
    }

    private void BeginRun()
    {
        _cts.Dispose();
        _cts = new CancellationTokenSource();
        _isRunning = true;
        UpdateButtons();
    }

    private void EndRun()
    {
        _isRunning = false;
        UpdateButtons();
    }

    // ==================================================================
    // Refresh / Compare / Export
    // ==================================================================
    private async Task RefreshChatsAsync()
    {
        _generation++;
        _refreshButton.Enabled = false;
        try
        {
            _cts.Cancel();
            try { await _runTask; } catch { /* panes report their own errors */ }
            await Task.WhenAll(_panes.Select(p => p.ResetAsync()));
            _rounds.Clear();
            _lastRound = null;
            _lastRequest = null;
            _turnId = 0;
            _toast.ShowToast("All chats cleared.", ToastKind.Info, 2000);
        }
        finally
        {
            UpdateButtons();
        }
    }

    private void OpenComparison()
    {
        if (_rounds.Count == 0)
        {
            _toast.ShowToast("Nothing to compare yet — send a prompt first.", ToastKind.Info);
            return;
        }
        using var dlg = new ComparisonModalForm(_rounds);
        dlg.ShowDialog(this);
    }

    private void ExportMarkdown()
    {
        if (_rounds.Count == 0)
        {
            _toast.ShowToast("Nothing to export yet — send a prompt first.", ToastKind.Info);
            return;
        }
        using var dlg = new SaveFileDialog
        {
            Filter = "Markdown (*.md)|*.md",
            FileName = $"comparison_{DateTime.Now:yyyyMMdd_HHmmss}.md",
            Title = "Export Comparison",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            string md = MarkdownExporter.Build(_rounds, _systemPromptBox.Text.Trim(), Temperature, _quotaText);
            File.WriteAllText(dlg.FileName, md, new UTF8Encoding(false));
            _toast.ShowToast("Exported to " + Path.GetFileName(dlg.FileName), ToastKind.Success);
        }
        catch (Exception ex)
        {
            _toast.ShowToast("Export failed: " + ex.Message, ToastKind.Error);
        }
    }

    // ==================================================================
    // UI helpers
    // ==================================================================
    private void ToggleDrawer()
    {
        _drawer.Visible = !_drawer.Visible;
        _drawerButton.Text = _drawer.Visible ? "⚙ System Prompt ▴" : "⚙ System Prompt ▾";
    }

    private void UpdateTemperatureLabel() =>
        _temperatureLabel.Text = "Temperature: " + Temperature.ToString("0.00", CultureInfo.InvariantCulture);

    private void UpdateButtons()
    {
        if (IsDisposed) return;
        var p = Theme.Current;
        bool anyStreaming = _isRunning || _panes.Any(x => x is { IsStreaming: true });
        if (anyStreaming)
        {
            _sendButton.Text = "■ Stop";
            Theme.StyleButton(_sendButton, p, p.DangerButton, Color.White);
            _sendButton.Enabled = true;
        }
        else
        {
            _sendButton.Text = "▶ Send";
            Theme.StyleButton(_sendButton, p, p.PrimaryButton, Color.White);
            _sendButton.Enabled = IsKeyValid && _modelsLoaded; // API key validation guard
        }

        int failedCount = _lastRound is null ? 0 : FailedPaneIndexes(_lastRound).Count;
        _retryButton.Visible = failedCount > 0 && !anyStreaming;
        _retryButton.Text = $"↻ Retry failed ({failedCount})";
        Theme.StyleButton(_retryButton, p, p.WarnButton, Color.White);
        _retryButton.Enabled = IsKeyValid;

        _refreshButton.Enabled = true;
        _compareButton.Enabled = !anyStreaming;
        _exportButton.Enabled = !anyStreaming;
        _apiKeyBox.ReadOnly = anyStreaming;
    }

    /// <summary>Wraps a borderless TextBox in a colored 1px frame (TextBox borders can't be recolored).</summary>
    private static Panel Framed(TextBox box, int innerPadding)
    {
        var inner = new Panel { Dock = DockStyle.Fill, Padding = new Padding(innerPadding), Tag = "input" };
        inner.Controls.Add(box);
        inner.Click += (_, _) => box.Focus();
        var border = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), Tag = "inputBorder" };
        border.Controls.Add(inner);
        return border;
    }

    private static Label BarLabel(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(0, 5, 4, 0) };

    private static Button BarButton(string text, string? role = null) => new()
    {
        Text = text,
        AutoSize = true,
        FlatStyle = FlatStyle.Flat,
        Margin = new Padding(0, 0, 6, 0),
        Padding = new Padding(4, 0, 4, 0),
        Height = 28,
        Cursor = Cursors.Hand,
        Tag = role,
    };

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        try { _cts.Cancel(); } catch { }
        Settings.Default.SystemPrompt = _systemPromptBox.Text;
        Settings.Default.Save();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _keyDebounce.Dispose();
            _cts.Dispose();
        }
        base.Dispose(disposing);
    }
}
