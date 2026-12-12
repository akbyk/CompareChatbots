using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using MultiBotComparator.Models;
using MultiBotComparator.Services;
using MultiBotComparator.State;

namespace MultiBotComparator.Controls;

/// <summary>Everything one request needs that is shared across panes.</summary>
public sealed record PromptRequest(int TurnId, string Prompt, string ApiKey, string SystemPrompt, double Temperature);

/// <summary>
/// Reusable pane: model selector header, WebView2 Markdown viewport, telemetry footer.
/// Owns its ChatSession, Stopwatch, ConcurrentQueue, flush Timer and CancellationTokenSource.
/// </summary>
public sealed class BotPaneControl : UserControl
{
    public static readonly TimeSpan TtftTimeout = TimeSpan.FromSeconds(45);
    public static readonly TimeSpan TotalTimeout = TimeSpan.FromSeconds(180);

    private const string VirtualHost = "multibot.assets";
    private const string ChatUrl = "https://" + VirtualHost + "/chat.html";

    private readonly OpenRouterClient _client;
    private readonly Label _titleLabel;
    private readonly ComboBox _modelCombo;
    private readonly ToastBanner _toast;
    private readonly WebView2 _web;
    private readonly Label _footer;
    private readonly System.Windows.Forms.Timer _flushTimer;

    private readonly ConcurrentQueue<StreamChunk> _queue = new();
    private readonly List<string> _pendingWebMessages = new();
    private readonly Stopwatch _stopwatch = new();

    private CancellationTokenSource _paneCts = new();
    private Task _currentRun = Task.CompletedTask;
    private bool _webReady;
    private int _activeTurnId;
    private int _liveChars;

    public BotPaneControl(int paneIndex, OpenRouterClient client)
    {
        PaneIndex = paneIndex;
        _client = client;
        Dock = DockStyle.Fill;
        Margin = new Padding(4);
        Padding = new Padding(2);  // the 2px around the children is the visible pane border
        Tag = "paneBorder";

        // ---------- header ----------
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 36,
            ColumnCount = 2,
            Padding = new Padding(6, 5, 6, 3),
            Tag = "paneHeader",
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        _titleLabel = new Label
        {
            Text = $"Bot {(char)('A' + paneIndex)}",
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 10.5f),
            Anchor = AnchorStyles.Left,
            Margin = new Padding(2, 4, 8, 0),
            Tag = "accent",
        };
        _modelCombo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Dock = DockStyle.Fill,
            FlatStyle = FlatStyle.Flat,
            DropDownWidth = 420,
        };
        // Trigger guard: SelectionChangeCommitted only fires on *user* interaction,
        // never on programmatic Items.Add / SelectedIndex assignment at startup.
        _modelCombo.SelectionChangeCommitted += OnModelSelectionCommitted;
        header.Controls.Add(_titleLabel, 0, 0);
        header.Controls.Add(_modelCombo, 1, 0);

        // 1px separators so header / body / footer read as distinct blocks
        var headerLine = new Panel { Dock = DockStyle.Top, Height = 1, Tag = "paneBorder" };
        var footerLine = new Panel { Dock = DockStyle.Bottom, Height = 1, Tag = "paneBorder" };

        // ---------- toast strip (docked, airspace-safe) ----------
        _toast = new ToastBanner { Dock = DockStyle.Top };

        // ---------- WebView2 ----------
        _web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Theme.Current.Surface };

        // ---------- footer ----------
        _footer = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 26,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(6, 0, 6, 0),
            Font = new Font("Consolas", 9f),
            AutoEllipsis = true,
            Text = "Idle",
            Tag = "paneFooter",
        };

        // Order matters for docking: Fill first, then edges (last added = outermost).
        Controls.Add(_web);
        Controls.Add(_toast);
        Controls.Add(headerLine);
        Controls.Add(header);
        Controls.Add(footerLine);
        Controls.Add(_footer);

        _flushTimer = new System.Windows.Forms.Timer { Interval = 50 };
        _flushTimer.Tick += (_, _) => FlushQueue();
    }

    // ==================================================================
    // Public surface
    // ==================================================================
    public int PaneIndex { get; }
    public ChatSession Session { get; } = new(maxTurns: 10);
    public bool IsStreaming { get; private set; }

    /// <summary>Mirror of the global "Keep history on model switch" checkbox.</summary>
    public bool KeepHistoryOnModelSwitch { get; set; } = true;

    public string SelectedModelId =>
        (_modelCombo.SelectedItem as OpenRouterModelInfo)?.Id ?? OpenRouterModelInfo.FreeRouter.Id;

    public event EventHandler? StreamingStateChanged;

    /// <summary>Initializes WebView2 against the single shared browser environment.</summary>
    public async Task InitializeAsync(CoreWebView2Environment environment)
    {
        try
        {
            await _web.EnsureCoreWebView2Async(environment);
            var core = _web.CoreWebView2;
            string assets = Path.Combine(AppContext.BaseDirectory, "Assets");
            core.SetVirtualHostNameToFolderMapping(VirtualHost, assets, CoreWebView2HostResourceAccessKind.Allow);
            core.Settings.AreDevToolsEnabled = Debugger.IsAttached;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = true;

            core.WebMessageReceived += OnWebMessageReceived;
            core.NewWindowRequested += (_, e) => { e.Handled = true; OpenExternal(e.Uri); };
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith("https://" + VirtualHost + "/", StringComparison.OrdinalIgnoreCase))
                {
                    e.Cancel = true;
                    OpenExternal(e.Uri);
                }
            };

            var navigated = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Handler(object? s, CoreWebView2NavigationCompletedEventArgs e)
            {
                core.NavigationCompleted -= Handler;
                navigated.TrySetResult(e.IsSuccess);
            }
            core.NavigationCompleted += Handler;
            core.Navigate(ChatUrl);

            bool ok = await navigated.Task;
            if (!ok) ShowToast("Failed to load chat.html — check the Assets folder.", ToastKind.Error, 0);

            _webReady = true;
            foreach (var json in _pendingWebMessages) core.PostWebMessageAsJson(json);
            _pendingWebMessages.Clear();
        }
        catch (Exception ex)
        {
            _footer.Text = "WebView2 init failed";
            ShowToast("WebView2 failed to initialize: " + ex.Message +
                      " (install the WebView2 Runtime from Microsoft).", ToastKind.Error, 0);
        }
    }

    /// <summary>Fills the model ComboBox (own copy of items → no shared CurrencyManager across panes).</summary>
    public void BindModels(IReadOnlyList<OpenRouterModelInfo> models, int initialIndex)
    {
        string? previous = (_modelCombo.SelectedItem as OpenRouterModelInfo)?.Id;
        _modelCombo.BeginUpdate();
        _modelCombo.Items.Clear();
        foreach (var m in models) _modelCombo.Items.Add(m);
        _modelCombo.EndUpdate();

        int idx = previous is null ? -1 : models.ToList().FindIndex(m => m.Id == previous);
        if (idx < 0) idx = Math.Clamp(initialIndex, 0, Math.Max(0, models.Count - 1));
        if (models.Count > 0) _modelCombo.SelectedIndex = idx;
    }

    public void ShowToast(string text, ToastKind kind = ToastKind.Info, int durationMs = 3500) =>
        _toast.ShowToast(text, kind, durationMs);

    /// <summary>Recolors the WinForms chrome and tells chat.html to switch its stylesheet.</summary>
    public void ApplyTheme(Palette p)
    {
        Theme.Apply(this, p);
        if (IsStreaming) BackColor = p.PaneBorderActive;
        _web.DefaultBackgroundColor = p.Surface;
        PostToWeb(new { type = "theme", mode = p.Name });
    }

    public void PostBadges(int turnId, IEnumerable<string> badges) =>
        PostToWeb(new { type = "badges", turnId, badges = badges.ToArray() });

    /// <summary>Cancels this pane's in-flight request (Stop button).</summary>
    public void Cancel()
    {
        try { _paneCts.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// Refresh: cancel, AWAIT stream teardown, then clear session + DOM, so late SSE
    /// packets can never land in the freshly cleared conversation.
    /// </summary>
    public async Task ResetAsync()
    {
        Cancel();
        try { await _currentRun; } catch { /* already reported */ }
        while (_queue.TryDequeue(out _)) { }
        Session.Clear();
        PostToWeb(new { type = "clear" });
        _footer.Text = "Idle";
        _paneCts.Dispose();
        _paneCts = new CancellationTokenSource();
    }

    // ==================================================================
    // Sending
    // ==================================================================
    /// <summary>
    /// Sends the prompt and streams the answer into this pane. Never throws: every failure is
    /// isolated and reported inside this pane, returned as a ResponseMetrics with an error status.
    /// </summary>
    public Task<ResponseMetrics> SendPromptAsync(PromptRequest request, CancellationToken masterToken, bool isRetry = false)
    {
        var task = SendCoreAsync(request, masterToken, isRetry);
        _currentRun = task;
        return task;
    }

    private async Task<ResponseMetrics> SendCoreAsync(PromptRequest request, CancellationToken masterToken, bool isRetry)
    {
        if (_paneCts.IsCancellationRequested)
        {
            _paneCts.Dispose();
            _paneCts = new CancellationTokenSource();
        }

        string model = SelectedModelId;
        var metrics = new ResponseMetrics { PaneIndex = PaneIndex, TurnId = request.TurnId, Model = model };

        SetStreaming(true);
        _activeTurnId = request.TurnId;
        _liveChars = 0;
        while (_queue.TryDequeue(out _)) { }

        Session.BeginTurn(request.Prompt);
        var messages = Session.BuildRequestMessages(request.SystemPrompt);

        // On a retry the user bubble is already on screen; only a new answer bubble is added.
        if (!isRetry) PostToWeb(new { type = "user_turn", turnId = request.TurnId, text = request.Prompt });
        PostToWeb(new { type = "assistant_start", turnId = request.TurnId, model, retry = isRetry });

        _stopwatch.Reset();
        _flushTimer.Start();
        try
        {
            // Network loop runs on the thread pool; the UI thread only drains the queue.
            await Task.Run(() => StreamIntoQueueAsync(request, model, messages, metrics, masterToken));
        }
        catch (Exception ex)
        {
            // Defensive: StreamIntoQueueAsync already catches everything.
            metrics.Status = ResponseStatus.Error;
            metrics.ErrorMessage = ex.Message;
        }
        finally
        {
            _stopwatch.Stop();
            _flushTimer.Stop();
        }

        if (IsDisposed) return metrics;
        FlushQueue(); // final flush after [DONE] / error

        metrics.TotalMs = _stopwatch.ElapsedMilliseconds;
        ComparisonAnalyzer.Analyze(metrics);

        if (metrics.Status == ResponseStatus.Completed)
            Session.CompleteTurn(metrics.Content, metrics.Model);
        else
            Session.DiscardPendingTurn(); // incomplete-turn discard policy

        PostToWeb(new
        {
            type = "assistant_end",
            turnId = request.TurnId,
            model = metrics.Model,
            metrics = metrics.ToJsPayload(),
            status = metrics.StatusText,
            error = metrics.ErrorMessage,
        });

        UpdateFooter(metrics);
        if (metrics.Status is ResponseStatus.TimeoutTtft or ResponseStatus.TimeoutTotal or ResponseStatus.Error)
            ShowToast(metrics.ErrorMessage ?? "Request failed", ToastKind.Error, 6000);

        SetStreaming(false);
        return metrics;
    }

    /// <summary>Background: consumes the SSE stream, applies dual timeouts, classifies failures.</summary>
    private async Task StreamIntoQueueAsync(PromptRequest request, string model, List<ChatMessage> messages,
                                            ResponseMetrics metrics, CancellationToken masterToken)
    {
        using var ttftCts = new CancellationTokenSource(TtftTimeout);
        using var totalCts = new CancellationTokenSource(TotalTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            masterToken, _paneCts.Token, ttftCts.Token, totalCts.Token);

        var content = new StringBuilder();
        var reasoning = new StringBuilder();
        bool firstActivity = false;

        try
        {
            await foreach (var chunk in _client
                               .StreamChatAsync(request.ApiKey, model, messages, request.Temperature,
                                                onRequestSent: () => _stopwatch.Start(), ct: linked.Token)
                               .ConfigureAwait(false))
            {
                if (chunk.IsError)
                {
                    metrics.Status = ResponseStatus.Error;
                    metrics.ErrorMessage = $"Provider error{(chunk.ErrorCode is null ? "" : $" {chunk.ErrorCode}")}: {chunk.Error}";
                    break;
                }

                if (chunk.ResolvedModel is { Length: > 0 } resolved) metrics.Model = resolved;

                if (chunk.HasReasoning || chunk.HasContent)
                {
                    if (!firstActivity)
                    {
                        firstActivity = true;
                        ttftCts.CancelAfter(Timeout.InfiniteTimeSpan); // disarm the TTFT watchdog
                    }
                    if (chunk.HasContent && metrics.TtftMs is null)
                        metrics.TtftMs = _stopwatch.ElapsedMilliseconds;

                    if (chunk.HasContent) content.Append(chunk.ContentDelta);
                    if (chunk.HasReasoning) reasoning.Append(chunk.ReasoningDelta);
                    _queue.Enqueue(chunk);
                }

                if (chunk.HasUsage)
                {
                    metrics.PromptTokens = chunk.PromptTokens ?? metrics.PromptTokens;
                    metrics.CompletionTokens = chunk.CompletionTokens ?? metrics.CompletionTokens;
                }
            }

            if (metrics.Status == ResponseStatus.Pending)
            {
                if (content.Length == 0)
                {
                    metrics.Status = ResponseStatus.Error;
                    metrics.ErrorMessage = reasoning.Length > 0
                        ? "Model produced reasoning but no final answer."
                        : "Empty response from provider.";
                }
                else
                {
                    metrics.Status = ResponseStatus.Completed;
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException || linked.IsCancellationRequested)
        {
            // Cancellation can surface as OCE or (mid-read) as IOException/HttpRequestException.
            if (ttftCts.IsCancellationRequested && !firstActivity)
            {
                metrics.Status = ResponseStatus.TimeoutTtft;
                metrics.ErrorMessage = $"No tokens within {TtftTimeout.TotalSeconds:0}s (free-tier queue). Request aborted.";
            }
            else if (totalCts.IsCancellationRequested)
            {
                metrics.Status = ResponseStatus.TimeoutTotal;
                metrics.ErrorMessage = $"Generation exceeded {TotalTimeout.TotalSeconds:0}s and was cut off.";
            }
            else
            {
                metrics.Status = ResponseStatus.Stopped;
                metrics.ErrorMessage = "Stopped by user.";
            }
        }
        catch (OpenRouterApiException ex)
        {
            metrics.Status = ResponseStatus.Error;
            metrics.ErrorMessage = ex.Message;
        }
        catch (HttpRequestException ex)
        {
            metrics.Status = ResponseStatus.Error;
            metrics.ErrorMessage = "Network error: " + ex.Message;
        }
        catch (IOException ex)
        {
            metrics.Status = ResponseStatus.Error;
            metrics.ErrorMessage = "Stream dropped: " + ex.Message;
        }
        catch (Exception ex)
        {
            metrics.Status = ResponseStatus.Error;
            metrics.ErrorMessage = ex.GetType().Name + ": " + ex.Message;
        }
        finally
        {
            metrics.Content = content.ToString();
            metrics.Reasoning = reasoning.ToString();
        }
    }

    // ==================================================================
    // UI-thread queue drain (50 ms)
    // ==================================================================
    private void FlushQueue()
    {
        if (IsDisposed || _queue.IsEmpty)
        {
            if (IsStreaming && !IsDisposed) UpdateLiveFooter();
            return;
        }

        var content = new StringBuilder();
        var reasoning = new StringBuilder();
        while (_queue.TryDequeue(out var c))
        {
            if (c.ContentDelta is { } cd) content.Append(cd);
            if (c.ReasoningDelta is { } rd) reasoning.Append(rd);
        }
        _liveChars += content.Length;

        PostToWeb(new
        {
            type = "delta",
            turnId = _activeTurnId,
            content = content.ToString(),
            reasoning = reasoning.ToString(),
        });
        UpdateLiveFooter();
    }

    private void UpdateLiveFooter() =>
        _footer.Text = $"● streaming  {_stopwatch.Elapsed.TotalSeconds:0.0}s  ·  {_liveChars} chars";

    private void UpdateFooter(ResponseMetrics m)
    {
        if (m.Status != ResponseStatus.Completed)
        {
            _footer.Text = $"✕ {m.Status}  ·  {m.TotalMs / 1000.0:0.0}s";
            return;
        }
        string ttft = m.TtftMs is null ? "N/A" : $"{m.TtftMs} ms";
        string tok = m.TokensEstimated ? "~" : "";
        _footer.Text = $"TTFT {ttft} · Total {m.TotalMs / 1000.0:0.00}s · {tok}{m.TokensPerSecond:0.0} tok/s · {m.WordCount} words · {m.CharCount} chars";
    }

    // ==================================================================
    // Model switching / handoff
    // ==================================================================
    private void OnModelSelectionCommitted(object? sender, EventArgs e)
    {
        if (IsStreaming) return; // combo is disabled anyway
        if (Session.CompletedTurns == 0) return; // nothing to hand off

        if (KeepHistoryOnModelSwitch)
        {
            ShowToast("Your new model is using the chat history!", ToastKind.Success);
        }
        else
        {
            Session.Clear();
            PostToWeb(new { type = "clear" });
            _footer.Text = "Idle";
            ShowToast("Chat history refreshed for new model.", ToastKind.Info);
        }
    }

    private void SetStreaming(bool streaming)
    {
        IsStreaming = streaming;
        if (!IsDisposed)
        {
            _modelCombo.Enabled = !streaming; // stream lock
            BackColor = streaming ? Theme.Current.PaneBorderActive : Theme.Current.PaneBorder;
        }
        StreamingStateChanged?.Invoke(this, EventArgs.Empty);
    }

    // ==================================================================
    // C# → JS bridge
    // ==================================================================
    private void PostToWeb(object message)
    {
        if (IsDisposed || Disposing) return;
        string json = JsonSerializer.Serialize(message);
        if (InvokeRequired)
        {
            try { BeginInvoke(() => PostJson(json)); } catch (InvalidOperationException) { }
            return;
        }
        PostJson(json);
    }

    private void PostJson(string json)
    {
        if (IsDisposed) return;
        if (!_webReady || _web.CoreWebView2 is null)
        {
            _pendingWebMessages.Add(json);
            return;
        }
        try { _web.CoreWebView2.PostWebMessageAsJson(json); }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            if (doc.RootElement.TryGetProperty("type", out var t) && t.GetString() == "open_link" &&
                doc.RootElement.TryGetProperty("url", out var u))
            {
                OpenExternal(u.GetString());
            }
        }
        catch (JsonException) { }
    }

    private static void OpenExternal(string? url)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return;
        if (uri.Host.Equals(VirtualHost, StringComparison.OrdinalIgnoreCase)) return;
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); } catch { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { _paneCts.Cancel(); } catch { }
            _flushTimer.Dispose();
            _paneCts.Dispose();
        }
        base.Dispose(disposing);
    }
}
