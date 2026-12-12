# MultiBotComparator

**Ask once, compare three LLMs side by side.**
A Windows desktop app that sends a single prompt to three OpenRouter models at the same time, streams their answers live in parallel panes, and scores the responses against each other.

![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet)
![C#](https://img.shields.io/badge/C%23-WinForms-239120?logo=csharp)
![WebView2](https://img.shields.io/badge/UI-WebView2-0078D4)
![Status](https://img.shields.io/badge/status-work%20in%20progress-orange)

<!-- Add a screenshot or GIF here once you have one: docs/screenshot.png -->
<!-- ![MultiBotComparator screenshot](docs/screenshot.png) -->

---

## Why I built it

Picking the right model for a task usually means pasting the same prompt into several tabs and eyeballing the results. I wanted that to be one keystroke, with numbers on the side: which answer was fastest, which one agreed with the others, which one had the richest vocabulary, and where the code answers actually differ.

## Features

- **Parallel streaming:** one prompt goes to three models at once, and tokens render live in each pane as they arrive (Server-Sent Events).
- **Model picker:** the free model list comes live from the OpenRouter API, and each pane can be switched on its own.
- **Comparison dashboard:** 3×3 Jaccard and cosine similarity matrices, a per-response metrics table, and a side-by-side **code diff** (LCS-based).
- **Response metrics:** time to first token, tokens per second, total latency, type-token ratio, structure counts (headings, lists, code blocks) and Flesch-Kincaid readability.
- **Winner badges:** awarded per round (fastest, richest vocabulary, and so on). Failed panes are excluded and never win.
- **Retry failed panes only:** resends the same prompt, system prompt and temperature to just the panes that failed, keeps the good answers, and recalculates the metrics.
- **Reasoning models:** "thinking" output is shown in a collapsible block.
- **Markdown export:** saves the whole session, metrics included, as a report.
- **Dark and light themes,** remembered between runs.
- **Secure key storage:** the API key is encrypted with Windows DPAPI (per user) and never written to the project folder.

## Engineering highlights

| Area | What I did |
|---|---|
| **Concurrency** | Requests are orchestrated with `Task.WhenAll`. Each pane has its own `CancellationTokenSource`, linked to a global Stop, so a user cancel, a first-token timeout (45 s) and a total timeout (180 s) are all reported as different outcomes. |
| **Streaming** | The SSE parser is exposed as an `IAsyncEnumerable<StreamChunk>` and normalizes content, reasoning, usage frames and inline provider errors. A single `HttpClient` is shared across all panes. |
| **UI performance** | Chunks are queued and flushed to WebView2 on a 50 ms timer. On the JavaScript side, rendering is batched with `requestAnimationFrame`, so fast models don't freeze the UI. |
| **Conversation integrity** | Failed or stopped turns are discarded together with their pending user message, so each model's history always alternates user and assistant. If all three fail, the prompt goes back into the input box. |
| **Text analytics** | Similarity, readability and diff are implemented from scratch: shingle-based Jaccard, cosine similarity, Flesch-Kincaid and an LCS line diff. Readability is skipped for non-English text (for example Turkish), where English syllable rules don't apply. |
| **Error handling** | Rate limits (429), saturated free providers and malformed stream frames each have their own classification and a clear toast message. |
| **Security** | `HtmlEscape` runs before markdown rendering in the web view. The key is encrypted with DPAPI, and only an `sk-or-` key format unlocks sending. |

## Architecture

```
MultiBotComparator/
├── MainForm.cs              Top bar, settings drawer, prompt box, Task.WhenAll orchestration
├── Controls/
│   ├── BotPaneControl.cs    One pane: model combo, WebView2, metrics footer, chunk queue, timeouts
│   ├── ComparisonModalForm  Similarity matrices, metrics grid, side-by-side code diff
│   ├── ToastBanner.cs       Non-blocking notifications
│   └── Theme.cs             Dark/light palettes with a recursive applier
├── Services/
│   ├── OpenRouterClient.cs  Model discovery, key/quota status, SSE streaming
│   ├── ComparisonAnalyzer   Metrics, similarity, readability, diff, winner badges
│   └── MarkdownExporter.cs  Session report generator
├── State/ChatSession.cs     Per-pane history with a sliding window and discard on failure
├── Models/                  Immutable DTOs (messages, chunks, metrics, rounds)
└── Assets/chat.html         Renderer: postMessage protocol, marked.js + highlight.js (bundled offline)
```

All UI is built in code (no designer files), so every class is self-contained and reviewable.

## Getting started

**Requirements**
- Windows 10 or 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- Microsoft Edge WebView2 Runtime (preinstalled on Windows 11)
- A free OpenRouter API key from [openrouter.ai/keys](https://openrouter.ai/keys)

**Run**
```powershell
git clone https://github.com/akbyk/CompareChatbots.git
cd CompareChatbots/MultiBotComparator
dotnet run
```
Or open `MultiBotComparator.csproj` in Visual Studio and press **F5**.

**Use**
1. Paste your OpenRouter key into the top bar.
2. Pick a model for each pane, or keep the defaults.
3. Type a prompt and press **Enter** (Shift+Enter adds a new line).
4. Open **Compare Matrix / Code Diff** to see the analysis, or **Export (.md)** to save the session.

> Note: OpenRouter's free tier has daily and per-minute request limits, and failed attempts count toward them.

## Status and roadmap

This is a work in progress. The core flow (streaming, comparison, export, retry, theming) works. Planned next:

- [ ] Unit test project for `ComparisonAnalyzer` and the SSE parser
- [ ] Screenshots and a demo GIF
- [ ] Support for any number of panes (2 to 4), not just a fixed 3
- [ ] Optional paid models and cost tracking per round
- [ ] Packaged release (single-file publish)

## Tech stack

C# · .NET 10 · Windows Forms · WebView2 · HTML/CSS/JavaScript · OpenRouter REST API (SSE) · marked.js · highlight.js

## Credits

Bundled third-party libraries: [marked](https://github.com/markedjs/marked) (MIT) and [highlight.js](https://github.com/highlightjs/highlight.js) (BSD-3-Clause).

---

Built by **[@akbyk](https://github.com/akbyk)**. Feedback and issues are welcome.
