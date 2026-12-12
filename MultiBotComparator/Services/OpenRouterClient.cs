using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using MultiBotComparator.Models;

namespace MultiBotComparator.Services;

/// <summary>Thrown for non-success HTTP responses, with a human-readable cause.</summary>
public sealed class OpenRouterApiException : Exception
{
    public HttpStatusCode StatusCode { get; }
    public string? LimitSource { get; }

    public OpenRouterApiException(HttpStatusCode statusCode, string message, string? limitSource = null)
        : base(message)
    {
        StatusCode = statusCode;
        LimitSource = limitSource;
    }
}

/// <summary>Result of GET /api/v1/key.</summary>
public sealed record KeyStatus(bool IsValid, bool IsFreeTier, decimal? LimitRemaining, decimal? Usage, string? Label, string? Error)
{
    public string BadgeText
    {
        get
        {
            if (!IsValid) return Error ?? "Key invalid";
            if (LimitRemaining is null) return "Free Tier (50 RPD / 20 RPM)";
            return $"Credits: ${LimitRemaining.Value.ToString("0.####", CultureInfo.InvariantCulture)}";
        }
    }
}

/// <summary>
/// Stateless wrapper around ONE shared HttpClient. Every pane uses the same instance;
/// only the Authorization header (per request) and the "model" field change.
/// </summary>
public sealed class OpenRouterClient
{
    private const string BaseUrl = "https://openrouter.ai/api/v1/";

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2), // avoids stale DNS
            AutomaticDecompression = DecompressionMethods.All,
        };
        var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(BaseUrl),
            Timeout = Timeout.InfiniteTimeSpan, // per-request timeouts via linked CTS
        };
        // Attribution headers (OpenRouter app ranking / upstream acceptance)
        client.DefaultRequestHeaders.Add("HTTP-Referer", "https://github.com/MultiBotComparator");
        client.DefaultRequestHeaders.Add("X-Title", "MultiBotComparator");
        return client;
    }

    // ------------------------------------------------------------------
    // Model discovery (no auth)
    // ------------------------------------------------------------------
    public async Task<List<OpenRouterModelInfo>> GetFreeTextModelsAsync(CancellationToken ct = default)
    {
        using var resp = await Http.GetAsync("models", ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        var result = new List<OpenRouterModelInfo>();
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var m in data.EnumerateArray())
        {
            string id = GetString(m, "id") ?? "";
            if (id.Length == 0) continue;

            decimal prompt = 1m, completion = 1m;
            if (m.TryGetProperty("pricing", out var pricing))
            {
                prompt = ParsePrice(GetString(pricing, "prompt"));
                completion = ParsePrice(GetString(pricing, "completion"));
            }
            if (prompt != 0m || completion != 0m) continue;

            string modality = "";
            var outputs = new List<string>();
            if (m.TryGetProperty("architecture", out var arch))
            {
                modality = GetString(arch, "modality") ?? "";
                if (arch.TryGetProperty("output_modalities", out var om) && om.ValueKind == JsonValueKind.Array)
                    outputs.AddRange(om.EnumerateArray().Select(x => x.GetString() ?? "").Where(s => s.Length > 0));
            }
            if (!IsTextOutput(modality, outputs)) continue;

            int? ctx = m.TryGetProperty("context_length", out var cl) && cl.ValueKind == JsonValueKind.Number
                ? cl.GetInt32() : null;

            result.Add(new OpenRouterModelInfo
            {
                Id = id,
                Name = GetString(m, "name") ?? id,
                ContextLength = ctx,
                PromptPrice = prompt,
                CompletionPrice = completion,
                Modality = modality,
                OutputModalities = outputs,
            });
        }

        // The auto-router is handled separately (prepended by caller)
        result.RemoveAll(x => x.Id == OpenRouterModelInfo.FreeRouter.Id);
        result.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    private static bool IsTextOutput(string modality, List<string> outputs)
    {
        if (outputs.Count > 0) return outputs.Contains("text") && !outputs.Contains("image");
        if (string.IsNullOrEmpty(modality)) return true;
        int arrow = modality.IndexOf("->", StringComparison.Ordinal);
        string output = arrow >= 0 ? modality[(arrow + 2)..] : modality;
        return output.Trim() == "text";
    }

    private static decimal ParsePrice(string? s) =>
        decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 1m;

    // ------------------------------------------------------------------
    // Key / quota
    // ------------------------------------------------------------------
    public async Task<KeyStatus> GetKeyStatusAsync(string apiKey, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "key");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            return new KeyStatus(false, false, null, null, null, $"Key check failed ({(int)resp.StatusCode})");

        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("data", out var d))
            return new KeyStatus(false, false, null, null, null, "Unexpected /key response");

        decimal? remaining = GetDecimal(d, "limit_remaining");
        decimal? usage = GetDecimal(d, "usage");
        bool free = d.TryGetProperty("is_free_tier", out var ft) && ft.ValueKind == JsonValueKind.True;
        return new KeyStatus(true, free, remaining, usage, GetString(d, "label"), null);
    }

    // ------------------------------------------------------------------
    // Streaming chat completions
    // ------------------------------------------------------------------
    /// <summary>
    /// Streams a chat completion as normalized chunks. <paramref name="onRequestSent"/> is invoked
    /// immediately before SendAsync so callers can start their TTFT Stopwatch at the right moment.
    /// Throws <see cref="OpenRouterApiException"/> for non-2xx responses.
    /// Inline mid-stream errors are yielded as chunks with <see cref="StreamChunk.Error"/> set.
    /// </summary>
    public async IAsyncEnumerable<StreamChunk> StreamChatAsync(
        string apiKey,
        string model,
        IReadOnlyList<ChatMessage> messages,
        double temperature,
        Action? onRequestSent = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var payload = new
        {
            model,
            messages = messages.Select(m => new { role = m.Role, content = m.Content }).ToArray(),
            temperature,
            stream = true,
            stream_options = new { include_usage = true },
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        onRequestSent?.Invoke();
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw BuildApiException(resp.StatusCode, body);
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        while (!ct.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null) yield break;                 // EOF
            if (line.Length == 0) continue;                // event separator
            if (line[0] == ':') continue;                  // keep-alive comment (": OPENROUTER PROCESSING")
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

            string data = line[5..].TrimStart();
            if (data == "[DONE]") yield break;

            StreamChunk? chunk = ParseChunk(data);
            if (chunk is not null) yield return chunk;
        }
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>Parses one SSE data payload. Returns null for corrupted/empty frames.</summary>
    internal static StreamChunk? ParseChunk(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            // Inline error with HTTP 200
            if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
            {
                int? code = err.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : null;
                string msg = GetString(err, "message") ?? "Unknown provider error";
                if (err.TryGetProperty("metadata", out var md) && GetString(md, "provider_name") is { } prov)
                    msg += $" (provider: {prov})";
                return new StreamChunk { Error = msg, ErrorCode = code };
            }

            string? content = null, reasoning = null, finish = null;
            if (root.TryGetProperty("choices", out var choices) &&
                choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
            {
                var choice = choices[0];
                finish = GetString(choice, "finish_reason");
                if (choice.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
                {
                    content = GetString(delta, "content");
                    reasoning = GetString(delta, "reasoning") ?? GetString(delta, "reasoning_content");
                }
                // Some providers surface the error on the choice
                if (finish == "error")
                    return new StreamChunk { Error = "Provider terminated generation with finish_reason=error" };
            }

            int? promptTokens = null, completionTokens = null;
            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                if (usage.TryGetProperty("prompt_tokens", out var pt) && pt.ValueKind == JsonValueKind.Number) promptTokens = pt.GetInt32();
                if (usage.TryGetProperty("completion_tokens", out var ctok) && ctok.ValueKind == JsonValueKind.Number) completionTokens = ctok.GetInt32();
            }

            return new StreamChunk
            {
                ContentDelta = content,
                ReasoningDelta = reasoning,
                FinishReason = finish,
                PromptTokens = promptTokens,
                CompletionTokens = completionTokens,
                ResolvedModel = GetString(root, "model"),
            };
        }
        catch (JsonException)
        {
            return null; // skip corrupted frame
        }
    }

    internal static OpenRouterApiException BuildApiException(HttpStatusCode status, string body)
    {
        string message = $"HTTP {(int)status} {status}";
        string? limitSource = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                if (GetString(err, "message") is { } m) message = m;
                if (err.TryGetProperty("metadata", out var md) && md.ValueKind == JsonValueKind.Object)
                {
                    limitSource = GetString(md, "limit_source");
                    if (GetString(md, "raw") is { } raw && raw.Length < 300) message += $" — {raw}";
                }
            }
        }
        catch (JsonException) { /* non-JSON body */ }

        if (status == HttpStatusCode.TooManyRequests)
        {
            message = DescribeRateLimit(limitSource, message);
        }
        else if (status == HttpStatusCode.Unauthorized)
        {
            message = "401 Unauthorized — check your OpenRouter API key.";
        }
        else if (status == HttpStatusCode.PaymentRequired)
        {
            message = "402 Payment Required — insufficient credits for this model.";
        }
        return new OpenRouterApiException(status, message, limitSource);
    }

    private static string DescribeRateLimit(string? limitSource, string raw)
    {
        // OpenRouter tags 429s with metadata.limit_source; anything that is not the
        // account/key itself is treated as upstream free-provider saturation.
        bool personal = limitSource is null
            ? raw.Contains("free-models-per", StringComparison.OrdinalIgnoreCase) ||
              raw.Contains("per-day", StringComparison.OrdinalIgnoreCase) ||
              raw.Contains("per-min", StringComparison.OrdinalIgnoreCase)
            : limitSource.Contains("key", StringComparison.OrdinalIgnoreCase) ||
              limitSource.Contains("user", StringComparison.OrdinalIgnoreCase) ||
              limitSource.Contains("account", StringComparison.OrdinalIgnoreCase) ||
              limitSource.Contains("openrouter", StringComparison.OrdinalIgnoreCase);

        return personal
            ? $"429 — Your account rate limit was hit (free tier: 20 RPM / 50 RPD). {raw}"
            : $"429 — Upstream free provider is saturated{(limitSource is null ? "" : $" ({limitSource})")}. Try again shortly or pick another model. {raw}";
    }

    // ------------------------------------------------------------------
    // JSON helpers
    // ------------------------------------------------------------------
    private static string? GetString(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString() : null;

    private static decimal? GetDecimal(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var p)) return null;
        return p.ValueKind switch
        {
            JsonValueKind.Number => p.GetDecimal(),
            JsonValueKind.String when decimal.TryParse(p.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
            _ => null,
        };
    }
}
