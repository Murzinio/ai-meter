<div align="center">

<img src="assets/logo.png" alt="" width="96">

# AI Meter

**AI limits in your taskbar. A local history of what you use.**

[![Latest release](https://img.shields.io/github/v/release/dichiara19/ai-meter?label=download&color=2563eb)](https://github.com/dichiara19/ai-meter/releases/latest)
[![Windows 11](https://img.shields.io/badge/Windows-11-0078d4)](#install)
[![License: Apache 2.0](https://img.shields.io/badge/license-Apache%202.0-16a34a)](LICENSE)
[![Languages](https://img.shields.io/badge/languages-6-7c3aed)](#languages)
[![Discord](https://img.shields.io/badge/Discord-join-5865f2?logo=discord&logoColor=white)](https://discord.gg/dNwTnw9Q6g)

<a href="https://apps.microsoft.com/detail/9PKMRQWBWHDM"><img src="https://get.microsoft.com/images/en-us%20dark.svg" alt="Get it from Microsoft" width="200"></a>

</div>

<p align="center"><img src="docs/media/hero-taskbar.png" alt="The AI Meter pill inside the Windows 11 taskbar, with its tooltip: Claude, ChatGPT, Antigravity and OpenRouter limits and a local model loaded in Ollama"></p>

That's all of it, most of the time: a pill **inside** the taskbar. No widget to arrange, no window stuck on top of your work. Hover for the summary, click for everything.

- **Lives in the taskbar.** The pill is part of the taskbar, not a window floating on it: it hides with an auto-hiding taskbar and with full-screen apps, follows the taskbar's light or dark mode and finds the free space for your layout. A desktop widget and a compact overlay are there if you want them.
- **Understand your usage over time.** A local dashboard shows quota cycles, daily activity, models and tools, and signals when recorded consumption changes. Optional session feedback asks whether the useful result was worth the quota or money consumed. [Explore usage history](#your-usage-over-time).
- **Looks like Windows made it.** Fluent design, Mica and Acrylic, your accent color, Windows fonts and notifications, a Settings page built like Windows 11 Settings. Six languages.
- **Practically free to run.** About 0.02% CPU and 120 MB at rest. No Electron, no WebView, no runtime to install: WPF on the .NET Framework already in Windows. Efficiency cores, slower refresh on battery and when nothing is visible, nothing at all while the PC is locked.
- **Windows and WSL, one view.** Claude Code, Codex and other coding agents running in WSL, model servers inside WSL (NAT or mirrored networking), the video memory of the WSL VM, the system memory each model holds inside it: shown next to their Windows counterparts. Monitoring only reads distributions that are already running. See [Resource usage](#resource-usage) for when AI Meter runs a command inside WSL.
- **Local models are first-class.** Ollama, LM Studio, llama.cpp, llama-swap, vLLM and more: video and system memory, context window, how much context the current request uses, requests in flight, and which coding agent (OpenCode, Pi, Gemini CLI, Qwen Code…) is talking to which model.
- **Your subscriptions, before the wall.** Claude, ChatGPT / Codex, GitHub Copilot, Google Antigravity, Grok, Modal, Alibaba · Qwen Token Plan, Amazon Bedrock, Cursor, OpenRouter, OrcaRouter, Cloudflare Workers AI, Vercel AI Gateway, Experiential Labs, DeepSeek, Kimi (API and Kimi Code), Z.ai Coding Plan, Mistral Vibe, Muse Code, xAI, Xiaomi MiMo, plus, for the AI apps you connect, the model lists of NVIDIA API Catalog and Gemini API. For the services with limits: 5-hour and weekly limits, a forecast ("at this pace it runs out at 15:40"), a notification at 20% and 5% that tells you which service still has room, and a tip before a reset when part of a limit would go unused. Pick which services appear in the pill and which limit each one shows there, and get notified whenever the limits you choose reset.
- **Private and open.** No telemetry. The [privacy policy](#privacy-policy) lists the connections used for sign-in, usage, model information, updates and optional downloads. AI Meter is Apache 2.0 licensed. You can [add a service with JSON](docs/PROVIDERS.md).

<p align="center"><img src="docs/media/demo.gif" alt="A notification warns that the Claude session is running low, then a click on the pill opens the panel, which scrolls through Claude, ChatGPT, Antigravity, OpenRouter with its budget and today's models, local models and agents" width="440"></p>

<table>
<tr>
<td width="50%"><img src="docs/media/panel-dark.png" alt="The panel in dark mode"></td>
<td width="50%"><img src="docs/media/panel-light.png" alt="The panel in light mode"></td>
</tr>
<tr>
<td colspan="2" align="center"><img src="docs/media/notification.png" alt="A Windows notification: Claude session 18% left, runs out at this pace before it resets, ChatGPT still has 77%" width="60%"></td>
</tr>
</table>

## Local models, where they really are

A local model is rarely in video memory alone: part of it sits in system memory, part may still be on disk, and with WSL it lives inside a virtual machine that takes its share of the PC. The local models card shows all of it, for any engine.

<p align="center"><img src="docs/media/local-models-dark.png" alt="The local models card: bars for video memory and for the PC's physical memory, split into Windows system and apps, the models, WSL and what is available, with WSL's line beneath it; a mixture-of-experts model served by llama.cpp in WSL with its own bar for video memory, system memory and what is still on disk, its experts, key-value cache and speed; ComfyUI with the memory it holds" width="440"></p>

- **Each memory is a bar split into what holds it**: the models, other programs and, for the PC, the WSL virtual machine. What is available stays empty. WSL has no bar of its own, since its memory is the PC's: a line joined to its segment says how much physical memory it holds and, beneath, what Linux sees as available and the WSL limit.
- **Each model has its own bar** when it is in more than one place: video memory, system memory, then what is in swap or still on disk. Estimates are marked with `~`, and the tooltip says how each figure is known.
- **What the engine says of the model's inside**, where it says so: the experts of a mixture-of-experts model, the key-value cache, the generation speed. For a GGUF file the header gives the experts and the sizes of the cache.
- **Not only text**: ComfyUI and any server with the OpenAI-compatible interface are shown too, with the memory of their process.

## Your usage, over time

Open **Usage history** from the notification-area menu or **Settings → Usage history**. AI Meter starts collecting when you first run this version and continues with the panel closed. It keeps the data on your PC, so you can look back without saving prompts or conversation text.

<p align="center"><img src="docs/media/history-dark.png" alt="The usage history dashboard with daily activity, recorded sessions and optional session ratings, composed from the real interface with sample data"></p>

- **See what you use.** Daily charts and model/tool summaries separate responses, input, output, cache reads, cache writes and tool-computed API costs. Session token records come from Claude Code, Codex, Pi, Kilo and older OpenCode databases on Windows and in running WSL distributions. With OpenCode's `session_v2` format, live sessions appear on the cards, but their tokens and costs are missing from [history](docs/HISTORY.md#collection-boundaries) and today's spending.
- **Compare quota cycles.** Account identities, limits and resets stay separate. The dashboard shows observed peaks and remaining quota at the last reading; it does not assign an account's consumption to a single session or add overlapping limits together.
- **Spot changes with enough evidence.** Consumption signals compare recorded rates against your own active history. A new archive, a first reading, a missing value and a reported zero have different states. Until there is enough comparable data, the dashboard says so. A signal cannot prove that a provider changed its billing rules.
- **Reflect on value, optionally.** Rate whether the useful result justified the consumption: yes, partly or no. Feedback requests are off by default; you can rate manually, edit or clear a rating. Ignoring a request leaves the session unrated.
- **Keep control of the archive.** Disable collection, inspect storage size, export the retained measurements or delete the history. There is no telemetry, and the archive contains no prompts, response text, session titles or credentials.

<details>
<summary>See the light theme</summary>
<p align="center"><img src="docs/media/history-light.png" alt="The same usage history dashboard in light mode, with sample data"></p>
</details>

Screenshots use sample data. Your archive starts from collection time; it cannot recover unobserved provider-side activity. Computed API costs are not subscription charges, and missing counters are not zero. See [data sources, collection limits and feedback behaviour](docs/HISTORY.md).

## Install

**From the Microsoft Store.** [AI Meter - Windows](https://apps.microsoft.com/detail/9PKMRQWBWHDM) is signed by Microsoft, so Smart App Control and SmartScreen trust it, and the Store keeps it updated with stable versions. Install it and the pill appears in your taskbar.

**From GitHub.**

1. Download **AIMeter-script.zip** from the [latest release](https://github.com/dichiara19/ai-meter/releases/latest) and unzip it anywhere.
2. Run **`Start AI Meter.cmd`**. It works with Smart App Control on: Windows PowerShell, signed by Microsoft, compiles and runs the source you can read.
3. The pill appears in your taskbar: AI Meter finds the services on your PC and starts with Windows. In Settings you can add a desktop widget or a compact overlay.

Prefer a single executable? **AIMeter.zip** has `AIMeter.exe` (unsigned for now, see [Code signing policy](#code-signing-policy)).

**Updates.** The Store version is updated by the Store. The GitHub versions check once a day: AI Meter asks GitHub whether a newer stable version exists and, if so, shows a notice with a link to its release page. It never downloads or installs an update: to update, exit AI Meter, replace the files in its folder with those of the new zip and start it again (settings and history stay). Turn the check off, or opt in to betas and release candidates, in Settings → About.

<a id="languages"></a>Available in English, Italian, Spanish, French, German and Portuguese. It follows the Windows display language, or you can pick one in Settings. Translations live in `src/StringsTable.cs` and `src/StringsHistory.cs`: new languages are welcome.

## What you get

| Surface | What it does |
|---|---|
| **Taskbar pill** (default) | A compact pill inside the taskbar of the main monitor, placed in its free space (left corner or next to the notification area, based on how your taskbar is set up). It is a child window of the taskbar, so it hides with an auto-hiding taskbar and with full-screen apps. Local models get their own area at the end: video memory in use, with a dot while a model is working. With many services turned on, keep the pill short by turning off **Show in the taskbar** in a service's page in Settings: that service stays in the summary, the panel and the widget. Hover: summary. Click: full panel. |
| **Notification area icon** | Click: full panel (Acrylic, like Windows' own flyouts). Right click: menu. Never shows up in the taskbar. |
| **Desktop widget** | Off by default. Always stays *below* your windows, like part of the wallpaper. Compact cards; click a card header to show its sessions. Drag it by its header. |
| **Compact overlay** | A tiny always-on-top pill (off by default) with two micro buttons: collapse to a live ring icon, or close. Never steals focus, hides itself during full-screen games, videos and presentations, shows details on hover. |
| **Settings** | Built like Windows 11 Settings: connected services, searchable and in the order you choose, what to show, where, start with Windows, theme, refresh rate, live resource usage. |
| **MCP** | Claude Desktop, Claude Code, Codex, Antigravity CLI, Hermes, OpenCode, Pi, Cursor and VS Code can read your limits, running sessions, free models and today's spending through AI Meter's MCP server, which changes nothing except its own `leases.json` when coding agents lease capacity. Open Settings → MCP → Connected apps. For Hermes, copy and run its command under *Command line*. For other detected apps, use their switches. [Details](docs/MCP.md). |
| **Delegation (preview)** | A plugin for Claude Code and Codex hands self-contained tasks to a coding agent you already have (Pi or OpenCode) on a free model that AI Meter finds has room. Read-only by default; changes go to a new Git worktree. With no agent of your own, you can optionally let AI Meter download Pi for this, inside WSL (with a Linux shell) or on Windows, or both (Settings → MCP → Delegation agent, which also shows what AI Meter found on your PC; not yet in the Microsoft Store build). [Details](plugins/ai-meter/README.md), [managed Pi](docs/MCP.md#managed-pi). |
| **Usage history** | Local quota cycles, spending, session tokens, models and tools, daily totals and consumption signals. Optional feedback records whether the result was worth the consumption. Open from the notification-area menu or Settings → Usage history. |

<p align="center"><img src="docs/media/ai-apps.gif" alt="Settings, MCP, Connected apps: switching on Claude Code and Codex, which then read AI Meter through MCP, and copying the command that adds AI Meter to Codex in WSL" width="720"></p>

<details>
<summary>See the delegation agent page</summary>
<p align="center"><img src="docs/media/delegation-dark.png" alt="Settings, MCP, Delegation agent: what AI Meter found on the PC, Pi installed inside WSL and on offer for Windows, and the keys it may use" width="720"></p>
</details>

<details>
<summary>See the connected apps page in the light theme</summary>
<p align="center"><img src="docs/media/ai-apps-light.png" alt="The connected apps page in the light theme: apps found on the PC, each with its configuration file and a switch"></p>
</details>

For each service: remaining share of the **5-hour** and **weekly** limits with reset times, plus the active sessions with title, model and status.

**Reading the values.** Every surface says what is left, in the limit's own unit: a percentage for quotas ("18% left"), money for credit limits ("$0.73 left of $15.00"; the pill shows just "$0.73") and free memory out of the total for local models ("4.6/16 GB"). Bars show the same thing. In **Settings → Where to see it** you can show what is used instead, or credit limits as a percentage. Notifications always say what is left, since they warn that a limit is running out.

**Forecast and notifications.** At the current pace, AI Meter tells you when a limit will run out if that happens before it resets ("At this pace it runs out at 15:40"), in the panel, in tooltips and with a yellow bar in the pill. The pace is the trend of the last hour and a half of readings, or the average since the window started. Windows notifications arrive when a limit drops below 20% and 5%, with the forecast and the other service that still has room ("ChatGPT still has 80% left"), and when a limit you had almost used up is available again. Each one comes once per window, follows Do not disturb, and can be turned off in Settings.

**Local history.** Collection starts when AI Meter first runs this version and continues with the panel closed. Readings retain their source, time, account scope and data quality; cached snapshots do not become new measurements. Supported local logs supply input/output/cache counters and tool-computed costs, while provider quotas stay account-wide. Feedback is off by default and measures useful output relative to consumption; ignoring it leaves a session unrated. Export, deletion, storage size and collection controls are in the dashboard and settings. See [history behaviour and limitations](docs/HISTORY.md) and [history architecture](docs/ARCHITECTURE.md).

## Where the data comes from

Session information is read from files and databases the AI apps already write. Live quota and balance readings use each enabled service's own usage endpoint. You can turn those connections off; nothing is sent to AI Meter's authors.

- **Claude**
  - Claude Code sessions (desktop app, CLI, also inside WSL, VS Code): `~/.claude/sessions`, titles and models from the Claude desktop app metadata.
  - Cowork tasks and whether the Claude app is open.
  - Limits **in real time** from your account's usage endpoint, using your existing Claude Code login. The token never leaves your PC except to call Anthropic, and it is refreshed by the Claude Code CLI itself: AI Meter never touches the refresh token. Without a login it falls back to the last value saved by the Claude app.
  The panel shows the 5-hour session with its start and end time, weekly and per-model weekly limits, cloud session credits, extra usage credits and how the week splits between Claude Code, chats and Cowork.
- **ChatGPT / Codex**: active Codex threads (app, CLI, VS Code) from Codex's local logs. Limits **in real time** by asking the installed `codex` program (`codex app-server`, JSON-RPC `account/rateLimits/read`): Codex uses its own login, AI Meter never reads or refreshes its tokens. Includes credits and free limit resets. If Codex is not available, the last value in its logs is used.
- **GitHub Copilot** (off by default): premium requests and monthly quotas from GitHub's Copilot usage API. You sign in to GitHub from AI Meter with a device code; the token is encrypted with Windows Data Protection (DPAPI) for your user only. GitHub shows the request as "Visual Studio Code", the official Copilot app that can read quotas.
- **Google Antigravity** (off by default): the 5-hour and weekly quotas of your Google AI plan, per model group (Gemini, Claude + GPT), from the API Antigravity itself uses. AI Meter reads the sign-in of Antigravity CLI (on Windows or in WSL, only while WSL is running) and never renews it: when it expires, it asks the CLI to (`agy models`, at most every 30 minutes). The Gemini app does not expose its limits, so they are not shown.
- **Grok** (off by default): the weekly credits of your Grok subscription, the same number grok.com's usage page shows, from the same billing endpoint the Grok CLI reads. AI Meter also reads local session metadata (`<GROK_HOME>\sessions\<folder>\<id>\summary.json` if `GROK_HOME` is set, else `~\.grok\sessions\<folder>\<id>\summary.json`, and the tail of `events.jsonl`) to show active Grok CLI sessions, without reading conversation transcripts. AI Meter reads the sign-in of the Grok CLI on Windows (`auth.json` in `GROK_HOME` when that is set, else `~\.grok`; a CLI inside WSL is not read) and never renews it: when it expires, the card asks you to sign in again in the CLI. One weekly bar, with each product's share of the pool (Grok Build, Chat) beside it.
- **Modal** (off by default): the metered and billed spend of your Modal workspace in the current monthly billing cycle, read by running the installed Modal CLI ('modal billing summary --json') with its own sign-in (~\.modal.toml or MODAL_TOKEN_ID); AI Meter never reads that file's contents and makes no request to Modal itself. The card shows the month's amount, with a percentage bar only when you set a monthly budget for Modal in Settings.
- **Alibaba · Qwen Token Plan** (off by default): your Token Plan / Coding Plan quotas from Alibaba Cloud Model Studio, read by running the installed `bl` (bailian-cli) program with its own console sign-in created by `bl auth login --oauth --console-site international`; AI Meter itself makes no request to Alibaba. The `sk-sp` Token Plan key cannot read quota (only the model list), so usage comes from `bl usage token-plan --output json` and `bl usage coding-plan --output json`.
- **Amazon Bedrock** (off by default): daily and monthly requests and input/output tokens from CloudWatch, with CloudTrail Event history as a Bedrock Runtime fallback if access is denied. You can opt in to an Ergo 1.0 cost estimate from CloudTrail or local OpenCode history, or to account-wide billed spend from Cost Explorer ($0.01 per query, at most once per 24 hours). See [docs/BEDROCK.md](docs/BEDROCK.md) for permissions and coverage.
- **Kimi (Moonshot)**: one card for both accounts, like Mistral Vibe's subscription and API budgets. The API balance comes from `api.moonshot.ai` with your Moonshot API key (see below); the 5-hour, weekly and monthly Kimi Code quotas come through the installed Kimi Code CLI. AI Meter starts the CLI's local server on 127.0.0.1 with an ephemeral in-memory bearer token and reads its usage endpoint; the CLI uses its own sign-in and contacts Kimi. AI Meter never reads the CLI's credentials or refresh token, and the token is never saved or sent off this PC. The service turns on when it finds either the API key or the CLI; either half can be absent.
- **Services described by a definition file** ([`providers/`](providers), format in [docs/PROVIDERS.md](docs/PROVIDERS.md)):
  - **Cursor**: included usage and on-demand spend for the billing cycle, from cursor.com, using the sign-in the Cursor app already keeps on your PC (read from its local database with the SQLite library built into Windows). AI Meter never refreshes or stores that token and never reads browser cookies.
  - **NVIDIA API Catalog** and **Gemini API** (off by default): the models your key can use, with their token limits where the service gives them, for the AI apps you connect. Neither service lets a key read its limits or say which models are free on your account. They are therefore model catalogues: listed in Settings under *Model catalogues for AI apps*, never on the taskbar, panel or widget, and their models are reported to AI apps as models whose price is not stated.
  - **OpenRouter**: spending and limit of your API key. **Experiential Labs**: credits used and left. **Vercel AI Gateway**, **DeepSeek** and **xAI** (prepaid credits, with a Management API key and your team ID): account balance, with spending by day, week and month, optional spending budgets, and the models your agents used today, with cost and tokens where available. OpenCode costs require the older `message` table. Period totals reported by the service support budget bars and notifications. Spending derived from sampled totals or balances is labelled as an estimate with its observation start; a first reading is unavailable, and estimates do not imply remaining budget or trigger forecasts and threshold alerts. **Xiaomi MiMo** shows both accounts of the service on one card: the balance of the pay-as-you-go account with the consumption the service reports for today and this month (UTC), and this month's requests and tokens, read with its `sk-` key, and the credits of a Token Plan subscription over its period, with the reset time, read with a `tp-` key, which works only on the cluster that issued it. Both keys are read from the credentials file of the MiMo Code CLI, where the cluster address stored beside the `tp-` key says which of the service's three clusters is asked, or they are pasted in Settings, the key together with that address; each key goes only to its own host. **Z.ai Coding Plan** shows its 5-hour, weekly and MCP quotas with their reset times instead, **Mistral Vibe** the monthly Vibe Code allowance the Vibe CLI shows in its footer (and the monthly API budget, when one is set), with its reset time, and **Muse Code** the 5-hour and weekly quotas of your Muse Code subscription, read with the Muse CLI sign-in. Meta sends them only while the 5-hour window is active: in between, the last weekly figure is shown, marked as cached. **DeepSeek** and **Z.ai Coding Plan** can also show the hours in which they charge less, as the services publish them: turn on *Off-peak hours* in the service's page in Settings, and its card shows whether it is off-peak now, when that changes and the week in your time zone. If a program on your PC already uses the key (OpenCode, Pi, Crush, Hermes's `.env`, or an `export` in your shell profile, on Windows or in WSL), AI Meter uses it from there; otherwise you paste one in Settings (or set the usual environment variable), encrypted with Windows Data Protection. Settings says which key is in use, and finding keys can be turned off.
  - **Cloudflare Workers AI**: the Neurons used today against the free 10,000 a day, which reset at midnight UTC, from Cloudflare's GraphQL Analytics API. It needs an API token with the *Account Analytics: Read* permission and the account ID. *Create a key* in Settings opens Cloudflare's token page with that read-only permission already filled in. AI Meter takes them from OpenCode, Pi or Hermes when they already use Workers AI (OpenCode keeps the account ID beside the key when its `/connect` saved it, Hermes in its `.env`), from `CLOUDFLARE_API_KEY` and `CLOUDFLARE_ACCOUNT_ID` on Windows or exported in your shell profile, or pasted in Settings. A token made only to run models may lack the analytics permission: the card then says so. Cloudflare's analytics can lag a few minutes and are not its billing figures, so near the limit Cloudflare's own answer decides.
  - *Z.ai Coding Plan, Mistral Vibe, Muse Code, xAI, Xiaomi MiMo, OrcaRouter and Kimi (Moonshot) have been checked against real accounts. The MiMo Token Plan endpoint was read from a real account on 2026-12-19; the app's reading of it was not. The others have been tested against recorded API responses, not yet with real accounts: reports are welcome.*
- **Local models**: AI Meter looks for model servers listening on this PC and recognises them from their own API: Ollama, LM Studio, llama.cpp `llama-server` (also in router mode), llama-swap, vLLM, KoboldCpp, LocalAI and text-generation-webui, and ComfyUI, which generates images and video. A server that answers only the `/v1/models` every OpenAI-compatible server has is shown too, as one entry, while its process holds at least a gigabyte of memory: a proxy to a cloud service answers the same way and holds none. What a model gives, when not text, is stated where its server lists it. Whatever llama-swap started is shown under the name llama-swap gives it. For each loaded model it shows video and system memory, the context window, requests in progress and how much context the current request uses, when the server tells. Servers inside WSL are found only while WSL is already running (their ports are read from the Linux kernel's TCP table as a file, at most once a minute and without starting anything in the distribution); video memory comes from the Windows GPU counters: the card's usage from the same adapter counter Task Manager shows, each model's share from its process (in WSL it is all charged to the WSL virtual machine). On a PC with more than one graphics card, such as a laptop with an integrated and a discrete one, the card shown is the one the models are on, otherwise the one with the most memory, and its total, usage and the models' share all belong to that card. System memory is what the server reports or, failing that, what its process holds: on Windows from the process counters, in WSL from the files of `/proc` read through the WSL share, where the process is found by the port or the model file its command line names (nothing else of a command line is kept). The card maps the graphics card's memory and the PC's physical memory: each bar is split into what the models hold, what WSL holds and everything else, and a line under the PC's bar says how much of it WSL holds and what Linux sees as available inside it. A model in more than one place has a bar of its own: video memory, system memory, then what is in swap or still on disk (the size of the model file less what is in memory: an estimate, marked with `~`). Its tooltip says how each figure is known: reported by the server or measured from the process. Under memory pressure the card also says how much of what WSL uses Windows has compressed or paged out, another estimate. An engine can say more of a model's inside, and the card shows what it reports and nothing else: for NInfer, recognised behind its llama-server interface, the experts of a mixture-of-experts model (where they are, how many the card keeps, how often a routed one is found there, how much is being moved to the card) and the capacity and format of the key-value cache; for it and for `llama-server` started with `--metrics` on builds before idle sleep (b7492) or with the safe metrics endpoint (b10519 and newer), the generation speed. In Settings → Services → Local models → llama.cpp monitoring, **Slots** is the default. It checks the active request count from `/metrics` and reads `/slots` for context usage only while requests are active. On builds with idle sleep this requires both endpoints; older builds, which cannot sleep, also work with `/slots` alone. A request can end between those reads, and the slot check can then reset the idle timer or wake the model. **Passive checks** reads model state and slot capacity from `/props` and request counts from passive metrics when available. Per-slot context usage is omitted in this mode. For a GGUF model file, whatever loaded it, the header says whether the model is a mixture of experts and gives the sizes from which the key-value cache's weight is estimated (marked with `~`); only the header is read, with every length in it bounded. Of the options a server was started with, only the two that say where a model's parts are get read. The WSL logo is the icon of the WSL installed on the PC. AI Meter contacts only `127.0.0.1` and sets `autoload=false` on requests for individual llama.cpp router models.
- **OpenCode Go** shows the rolling 5-hour, weekly and monthly usage and reset times for Go, Go Plus and Go Teams. Enable it in Settings → Services. AI Meter uses a Go API key from `OPENCODE_GO_API_KEY`, Settings or key discovery when available. Otherwise, it reads quotas through your existing OpenCode v2 sign-in on Windows. CLI readings are grouped by workspace in history. [OpenCode Go usage API](https://opencode.ai/docs/console/go#usage)
- **Coding agents**: sessions active in the last 30 minutes of OpenCode, Kilo, Pi, Hermes, Gemini CLI, Antigravity CLI, Qwen Code, Goose, Crush, Cline CLI and Mistral Vibe, read from their local session files and databases (Windows and WSL), with title, model, context in use (not for Antigravity CLI, which does not record it in plain form) and whether the agent is working. Pi runs that keep their sessions elsewhere (`--session-dir`, `PI_CODING_AGENT_DIR`, also from scripts or inside a `bwrap` sandbox) are found through the running process: its arguments on Windows, `\\wsl.localhost\<distro>\proc` in WSL while it is running. A session that uses a model loaded locally is shown under that model; a session on a service with a card (OpenRouter, Experiential Labs, Claude…) is shown on that card. Long session lists fold behind a count.
- Individual claude.ai / ChatGPT chats leave no trace on disk, so for those you only see whether the app is open.
- Service logos are read at runtime from the apps installed on your PC. When an app is missing, AI Meter shows the official logo that GitHub (Copilot), OpenAI (ChatGPT, Codex), xAI (Grok) and Modal publish to identify their services, bundled as published, as it does for the API services; Claude then shows its initial, since Anthropic allows its logo only with permission. Logos are trademarks of their owners, used only to identify each service; see [NOTICE](NOTICE).

## Resource usage

Taskbar-view baseline measured on a Windows 11 laptop before the history dashboard was added:

| | |
|---|---|
| RAM | ~100 MB as executable, ~125 MB private with the PowerShell launcher |
| CPU at rest | ~0.016% of the machine (0.26% of one core) with the taskbar pill, Claude, Codex and a local model server in WSL |
| GPU | 0% (software drawing; Mica/Acrylic composed by Windows) |

These figures are a baseline for the taskbar view. Opening the dashboard or processing newly written session logs adds work; memory and query time also depend on the retained history. Collection remains incremental and uses the existing background worker.

How:
- WPF on .NET Framework 4.8, already part of Windows: no runtime to install, no browser engine.
- Software drawing: no Direct3D device on the GPU.
- No continuous animations: the window is redrawn only when something changes.
- Data collection runs on a low-priority thread with **EcoQoS** (efficiency cores). Refresh every 10 s while the panel or Settings are open, every 30 s when only the pill, widget or overlay are visible, twice as slow on battery or Energy Saver, 120 s when nothing is visible, and **stopped** while the PC is locked or asleep. A refresh takes about 50 ms.
- The taskbar pill checks every 2 s, with two window-position reads, whether the taskbar moved; it repositions itself only when something changed.
- Files are read only when they change, large logs only from their tail, and only the needed fields are cached.
- **WSL monitoring** checks which distributions are running at most once a minute and reads listening ports from the kernel's TCP table. In a running distribution, AI Meter can ask Claude Code or Antigravity to renew its own sign-in (`claude auth status` or `agy models`). Clicking *Sign in* can start the configured distribution to launch the CLI. Installing [managed Pi](docs/MCP.md#managed-pi) inside WSL runs `chmod` and `tar` only in an already running distribution.
- Local model servers are contacted only on `127.0.0.1`; a port that does not answer HTTP is dropped after one short request. GPU memory is read with PDH only while a local server runs. The processes of the PC, with their parents and the memory they hold, come from one system query per refresh. Memory inside WSL is read at most every 30 s (60 on battery), however often the panel refreshes.
- The Claude limit is fetched over the network every 5 minutes (15 on battery), only while something is visible.
- Full-screen detection is event-driven, not polled.

## Download files

From the [latest release](https://github.com/dichiara19/ai-meter/releases/latest):

- **AIMeter.zip**: unzip and run `AIMeter.exe`.
- **AIMeter-script.zip**: if Smart App Control blocks the unsigned executable, unzip and run `Start AI Meter.cmd`, which starts the same app from source with Windows PowerShell.

Pre-releases (`vX.Y.Z-beta.N`, `vX.Y.Z-rc.N`) are on the [releases page](https://github.com/dichiara19/ai-meter/releases) for anyone who wants to test them; the latest release and the update notice only ever point to stable versions. How versions are cut: [docs/RELEASING.md](docs/RELEASING.md).

The [Microsoft Store version](https://apps.microsoft.com/detail/9PKMRQWBWHDM) is signed by Microsoft and updated automatically by the Store, with stable versions only. How it is built and submitted: [docs/STORE.md](docs/STORE.md).

## Build and install

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Compiles with the `csc.exe` that ships with .NET Framework (no SDK needed), installs to `%LOCALAPPDATA%\Programs\AI Meter`, adds a Start menu shortcut and updates any existing startup registration to the installed copy. On first use the welcome window asks whether to start with Windows (on by default); startup is registered only after that window closes, if no registration exists (you can turn this off later in Settings). Launching another copy preserves existing startup entries, including those disabled in Windows. `-NoInstall` only builds into `bin\`.

Two install modes:

- **`-Mode script` (default).** Installs the source with the `AIMeter.ps1` launcher. Windows PowerShell, which is signed by Microsoft, compiles the C# code in memory at startup (about 2 s) and runs it, without a console window (`conhost --headless`). This works with **Smart App Control on**, at the cost of roughly 45 MB more RAM.
- **`-Mode exe`.** Installs the compiled `AIMeter.exe`. Lighter, but with Smart App Control on Windows blocks it until releases are signed (see [Code signing policy](#code-signing-policy)).

`-Package` also builds the MSIX package for the Microsoft Store (`bin\AIMeter.msix`, needs the Windows SDK; see [docs/STORE.md](docs/STORE.md)).

Command line: `--settings` opens Settings of the running instance and `--gpu` draws with the GPU.

## Uninstall

Before removing AI Meter, disconnect apps in **Settings → MCP → Connected apps** and [remove any connections you added from the command line](docs/MCP.md#from-the-command-line).

If you installed **managed Pi**, finish any delegated tasks and choose **Remove** for each copy in **Settings → MCP → Delegation agent**. Start the configured WSL distribution first if you installed Pi there. Uninstalling AI Meter alone leaves Pi's plain-text keys in `%LOCALAPPDATA%\AIMeter\managed\pi\config\auth.json` (GitHub build) or `~/.aimeter/managed/pi/config/auth.json` (inside WSL). Leave your own `~/.pi` folder alone.

For the Microsoft Store build, uninstall AI Meter from Windows Settings → Apps → Installed apps. For the GitHub build, turn off *Start with Windows* in AI Meter's Settings, choose *Exit* from the menu, then delete `%LOCALAPPDATA%\Programs\AI Meter`, `%APPDATA%\AIMeter`, the *AI Meter* shortcuts in the Start menu and in the Startup folder, and the registry key `HKCU\Software\Classes\AppUserModelId\AIMeter.App` (name and icon of its notifications).

## Project layout

A selection of the main source files and tools.

```
src/Native.cs          Win32: processes (Toolhelp), DWM, EcoQoS, power state, full-screen detection
src/Probe.cs           shared probe (processes, WSL, file cache) and the collector that runs each service
src/ProviderClaude.cs  Claude: Claude Code and Cowork sessions, usage API
src/ProviderCodex.cs   ChatGPT / Codex: threads from local logs, limits via codex app-server
src/ProviderCopilot.cs GitHub Copilot: device-code sign-in, quotas API
src/ProviderAntigravity.cs Google Antigravity: quota groups with the Antigravity CLI sign-in
src/ProviderGrok.cs    Grok: weekly credits with the Grok CLI sign-in (JSON billing endpoint) and active Grok CLI sessions
src/ProviderModal.cs  Modal: monthly workspace spend with the Modal CLI sign-in (control plane is gRPC-only)
src/ProviderBedrock.cs Amazon Bedrock: requests and tokens from CloudWatch or CloudTrail, and optional spend from Cost Explorer, with the AWS CLI sign-in
src/Model.cs           data model and JSON helpers
src/ProviderDefined.cs services described by JSON definitions: requests, spending and response mapping
src/ServiceDefinition.cs JSON service definitions and their loader
src/JPath.cs           dotted-path lookups in JSON responses
src/ApiKeys.cs         API keys encrypted with Windows DPAPI
src/ApiKeyWindow.cs    API key prompt
src/Sqlite.cs          read-only SQLite reader for local agent databases
src/ProviderLocal.cs   local model servers: discovery on Windows and WSL, loaded models, memory, context
src/CodingAgents.cs    sessions of terminal coding agents (OpenCode, Pi, Gemini CLI, Antigravity CLI, Mistral Vibe, …)
src/RunningAgents.cs   session folders named by running Pi processes (Windows and WSL /proc)
src/McpServer.cs       MCP server on a per-user named pipe, with its tools (only leases write)
src/Candidates.cs      delegation candidates, eligibility and ordering
src/CandidatesPlans.cs subscription plans and reserves
src/Dispatch.cs        launch instructions for a chosen agent
src/Leases.cs          capacity leases and outcomes
src/McpClients.cs      AI apps that can use it, their config edits, and the mcp.ps1 relay they start
src/JsonText.cs        indented JSON for config files and MCP tool text
src/GpuMemory.cs       video memory of the card and per process from the Windows GPU counters
src/OffPeak.cs         weekly off-peak pricing hours of a service, evaluated in local time
src/HostMemory.cs      system memory of the PC, of the WSL virtual machine and of a process inside WSL
src/EngineNInfer.cs    what NInfer reports of a model's inside: experts, key-value cache, speed
src/GgufHeader.cs      the header of a GGUF model file: architecture, experts, sizes of the key-value cache
src/UiMemory.cs        the memory map of the local models card: segmented bars, legend, the WSL logo
src/Forecast.cs        when each limit runs out at the current pace; low-limit and reset notifications, tips
src/HistoryCollector.cs incremental, read-only local usage capture
src/HistoryStore.cs    transactional history, feedback, export and deletion
src/HistoryDatabase.cs parameterised Windows SQLite connection
src/HistoryAnalysis.cs read-only history summaries
src/ConsumptionAnalysis.cs quota intervals, personal reference ranges, readiness and evidence
src/ConsumptionAlerts.cs unusual-consumption episodes, notices and overlapping sessions
src/HistoryWindow.cs   native history dashboard
src/HistoryVisuals.cs  settings-style cards, charts and explicit data states
src/StringsHistory.cs  history translations
providers/*.json       built-in service definitions
plugins/ai-meter/      delegation plugin for Claude Code and Codex (Node, separate from the app)
agents/*.json          built-in coding agent definitions: folders, keys and how delegation starts them
src/AgentDefinitions.cs loads agents/*.json and %APPDATA%\AIMeter\agents
src/ManagedPi.cs       the optional copies of Pi (Windows, inside WSL) that Settings downloads for delegation: pinned release, SHA-256 check, their own key files
tools/render-media.ps1 regenerates the README images (docs/media) from the real UI with demo data
tools/render-history.ps1 renders history previews with sample data (tools/HistoryPreview.cs)
tools/copy-script-app.ps1 copies the files for the script distribution
tools/render-mcp.ps1   renders the Delegation agent page (docs/media/delegation-*.png) from an isolated fixture (tools/McpPreview.cs)
tools/render-store.ps1 renders the Microsoft Store screenshots in six languages (tools/StoreScreenshots.cs)
src/Settings.cs        preferences and start with Windows
src/PackageStartup.cs  start with Windows in the Microsoft Store package (StartupTask)
src/UpdateCheck.cs     daily check for a newer GitHub release (zip and script builds) and SemVer comparison
src/StoreUpdates.cs    in the Store package, asks the Store for an update and has it installed, on request
src/Theme.cs           Fluent light/dark tokens, Windows accent color, control styles
src/Ui.cs              text, icons, formatting and limit selection shared by every surface
src/UiLogos.cs         service logos from installed apps or bundled assets
src/Taskbar.cs         positions the pill in the taskbar and follows layout changes
src/UiPill.cs          taskbar pill rows and ring icon
src/UiCards.cs         bars, usage and session rows, service and local-model cards
src/UiWindows.cs       Fluent window chrome and Mica backdrop
src/Surfaces.cs        desktop widget, overlay pill, panel
src/SettingsWindow.cs  Settings window and section navigation
src/SettingsWindow.Services.cs Settings: service list and service pages
src/SettingsWindow.Pages.cs Settings: display, notifications, history, general and about pages
src/SettingsWindow.Controls.cs Settings-style rows, toggles and lists
src/Program.cs         entry points, single instance and startup
src/Controller.cs      services, refresh loop, settings and system events
src/ControllerSignIn.cs sign-in and API keys for each service
src/ControllerSurfaces.cs panel, pills, desktop widget and windows
src/ControllerTray.cs  notification icon, menu and notifications
src/Strings.cs         translation engine (English text as key, Windows language or user choice)
src/StringsTable.cs    translations: Italian, Spanish, French, German, Portuguese
assets/app.ico         app icon (generated by build.ps1)
```

## Code signing policy

> Current releases are **not signed**. The project plans to apply for free open source code signing once it has broader adoption; this policy describes how signed releases will be produced.

- Releases are built only by the [GitHub Actions workflow](.github/workflows/build.yml) of this repository, from the tagged source. No binary is built or uploaded by hand.
- Every signing request is approved manually.
- Committers and reviewers: [dichiara19](https://github.com/dichiara19)
- Approvers: [dichiara19](https://github.com/dichiara19)
- Contributions from people outside the team (pull requests) are reviewed by a team member before merge, with particular attention to build scripts and CI configuration.

## Privacy policy

AI Meter sends no data to its authors and contains no telemetry or analytics. The connections below depend on the features you use and the services you enable.

It reads local files written by the AI apps and coding agents on your PC and keeps its own settings in `%APPDATA%\AIMeter`. Windows can sync this folder if you use a roaming profile.

Local usage history is enabled by default. Its SQLite archive contains quota/spending readings, supported session token metrics, tool-computed costs and optional feedback. It stores no prompts, response text, source code, session titles, raw identifiers or authentication tokens. Account/session fingerprints remain local. Disable collection in Settings → Usage history; export or delete retained history from the dashboard. [Storage, data sources and limits](docs/HISTORY.md).

### Network connections and local data

- **Claude limits** (on by default): a request to Anthropic's API (`api.anthropic.com`) with the OAuth access token of your existing Claude Code login. Governed by [Anthropic's privacy policy](https://www.anthropic.com/legal/privacy). You choose it on the first-launch screen and can turn it off in Settings → Services → Claude → *Real-time limits*.
- **Codex limits**: requested by the installed `codex` program with its own login; AI Meter never handles that token.
- **GitHub Copilot quotas** (off by default) use `github.com` for device sign-in and `api.github.com` for quota requests.
- **Google Antigravity quotas** (off by default) use your Antigravity CLI sign-in to query `cloudcode-pa.googleapis.com` and `daily-cloudcode-pa.googleapis.com`.
- **Grok weekly credits** (off by default): a request to `cli-chat-proxy.grok.com`, only if you enable Grok, with the sign-in of the Grok CLI on Windows.
- **Modal usage** (off by default): requested by the installed 'modal' program with its own sign-in; AI Meter itself makes no request to Modal.
- **Alibaba · Qwen Token Plan** (off by default): requested by the installed 'bl' (bailian-cli) program with its own console sign-in created by `bl auth login --oauth --console-site international`; AI Meter itself makes no request to Alibaba. The `sk-sp` Token Plan key cannot read quota (only the model list), so usage comes from `bl usage token-plan --output json` and `bl usage coding-plan --output json`.
- **Amazon Bedrock usage** (off by default): the installed AWS CLI calls CloudWatch GetMetricData in the selected region. It calls CloudTrail LookupEvents there on access denial or when CloudTrail is selected for cost estimates. AI Meter reads invocation metadata and token counts from CloudTrail in memory. Local OpenCode usage is an alternative estimate source. When **AWS Cost Explorer** is selected as the cost source, the CLI calls Cost Explorer GetCostAndUsage in `us-east-1` at most once per 24 hours. The CLI handles AWS credentials.
- **Cursor usage**: a request to `cursor.com` with the Cursor app's own sign-in, only if Cursor is enabled.
- **NVIDIA API Catalog, Gemini API**: every six hours, a request for the model list to `integrate.api.nvidia.com` or `generativelanguage.googleapis.com` with your API key (in a header, never in the address), only if you turn the service on and a key is added or found on the PC.
- **Cloudflare Workers AI**: a request to `api.cloudflare.com/client/v4/graphql` every 10 minutes with your API token and account ID, only if you turn the service on and a token is added or found on the PC. Every 12 hours, while it is on and its usage can be read, AI Meter also reads Cloudflare's model list from `models.dev`'s public catalogue, with no key or token, and asks `api.cloudflare.com` (`/ai/models/search`, with your token and account ID) which of those models need the Workers Paid plan, so that they are not shown as free; a token without the *Workers AI: Read* permission is refused there, and AI Meter then uses the list it ships with.
- **Xiaomi MiMo**: one service for both accounts, only if you turn it on and a key is added or found on the PC. To `api.xiaomimimo.com` it sends your pay-as-you-go `sk-` key for the balance and the daily consumption, never a `tp-` key, which Settings does not accept as that key. To `token-plan-ams.xiaomimimo.com`, `token-plan-sgp.xiaomimimo.com` or `token-plan-cn.xiaomimimo.com` (`/platform/token_plan`, every 15 minutes) it sends your Token Plan `tp-` key, never the `sk-` key, and only to one of those three addresses. Both keys are read from `~\.local\share\mimocode\auth.json`, the credentials file of the MiMo Code CLI (and from the WSL home while WSL is running), as the keys of OpenCode, Pi and Crush are; when a key is found there, AI Meter does not save it, and the cluster address stored beside the `tp-` key decides which of the three clusters is asked — it is accepted only if it is one of the three.
- **OpenCode Go** reads usage every five minutes while enabled. With an API key it sends a bearer-authenticated request to `opencode.ai/inference/go/v1/usage`. With an existing sign-in it asks the OpenCode v2 CLI for usage and keeps only quota percentages and reset times in its response cache.
- **OrcaRouter**: requests to `api.orcarouter.ai` every 15 minutes (`/v1/tools/balance` and `/v1/dashboard/billing/usage`) with your API key, only if you turn the service on and a key is added or found on the PC. With a free-tier limit chosen, it also reads request counts from the local counting proxy (`GET http://127.0.0.1:8789/stats`, OpenCode's provider proxy at Murzinio/orcarouter-opencode-proxy); the connection stays on this PC. It counts only requests that go through that proxy, bucketed by UTC day.
- **OpenRouter, Vercel AI Gateway, Experiential Labs, DeepSeek**: a request to `openrouter.ai`, `ai-gateway.vercel.sh`, `api.experientiallabs.ai` or `api.deepseek.com` with your API key, only if you turn the service on and a key is added or found on the PC. For OpenRouter and Experiential Labs, AI Meter also reads the model list every six hours to show the free models (OpenRouter's is public and gets no key; Experiential Labs' needs the key). When a list names a model's Hugging Face repository, as OpenRouter's does, AI Meter asks `huggingface.co`'s public API once, with no key, for the number of parameters in its weights, which orders delegation candidates; the answer is kept in `%APPDATA%\AIMeter\model-sizes.json`, and a repository that gives none is asked again after a week. Only the repository's name is sent. Click the free models count to list them all; a click on a model copies its id. Keys saved by other programs are looked for only if you allow it on the first-launch screen or in Settings → Services; a key found there is read in place and sent only to its own service. Copying a key to managed Pi requires a separate choice for that service. Values that are commands (`!…` in Pi) are never run.
- **Kimi (Moonshot)**: the API balance is a request to `api.moonshot.ai` with your API key, only if you turn the service on and a key is added or found on the PC. The Kimi Code quotas are read through the installed Kimi Code CLI, every 15 minutes (30 on battery): AI Meter starts its local server on 127.0.0.1 with an ephemeral in-memory bearer token and reads `/api/v1/oauth/usage`; the CLI uses its own sign-in and contacts Kimi. AI Meter never reads the CLI's credentials or refresh token, and the token is never saved or sent off this PC. The server is shut down after the read. Only loopback is contacted by AI Meter.
- **Z.ai Coding Plan**: a request to `api.z.ai` (`/api/monitor/usage/quota/limit`) with your API key, only if you turn the service on and a key is added or found on the PC. It reads your plan's quotas and their reset times.
- **Mistral Vibe**: a request to `api.mistral.ai` (`/v1/billing/budget`, the address the Vibe CLI reads for its footer) every 10 minutes with your Mistral API key, only if you turn the service on and a key is added or found on the PC (`MISTRAL_API_KEY`, or the key OpenCode or Pi keep for Mistral). The Vibe CLI keeps its own key in Windows Credential Manager, which AI Meter does not read: paste the key in Settings or set the variable. It reads the share of the monthly allowance used and when it resets. Active Vibe sessions are read from local session metadata (`listing-summary.json` and active session locks in `VIBE_HOME` or `~\.vibe`, Windows and WSL) without reading conversation transcripts; the prompt preview in that metadata is discarded.
- **Muse Code**: a request to `api.meta.ai` (`/muse-code/key`, the address the Muse CLI uses) with the sign-in token `muse login` saved in `~/.config/muse/auth.json`, only while the service is on. It reads the 5-hour and weekly subscription quotas and their reset times. The key, name and e-mail address that Meta repeats in the answer are not kept. API keys from `dev.meta.ai` are not used: Meta gives them no usage data.
- **xAI**: a request to `management-api.x.ai` (`/v1/billing/teams/<team ID>/prepaid/balance`) with an xAI Management API key and your team ID, only if you turn the service on and both are added (the key can also come from the `XAI_MANAGEMENT_API_KEY` environment variable). It reads your prepaid credit balance; regular API keys are never sent to it.
- **Pi for delegated tasks** (off until you ask): in Settings → MCP → Delegation agent you can have AI Meter download Pi, the coding agent, so that delegation works without installing one yourself. There are two copies of one fixed release of [earendil-works/pi](https://github.com/earendil-works/pi) (MIT licence), each with its own button: `pi-windows-x64.zip` (59 MB) for Windows and `pi-linux-x64.tar.gz` (59 MB) for the WSL distribution AI Meter is set to. Pressing a button makes one request to `github.com` for that archive, which GitHub redirects to its release storage (`release-assets.githubusercontent.com` or `objects.githubusercontent.com`). It sends no cookies, account or identifier. The Microsoft Store build does not offer this download yet: it will only once the Store listing discloses it. AI Meter checks the file against a SHA-256 written in its own sources and discards any other. The Windows copy is unpacked to `managed\pi` in `%LOCALAPPDATA%\AIMeter`, which stays on this PC (the Store build, when it offers it, will keep it in `%USERPROFILE%\.aimeter\managed\pi`, because a packaged app's AppData is private to the package). The copy inside WSL is unpacked to `~/.aimeter/managed/pi` in the Linux home. During installation, AI Meter checks the archive on Windows and runs `chmod` to protect the configuration folder and `tar` to unpack the archive in the running distribution. Both are outside `PATH`, and a button removes each. Each has its own configuration folder and never reads or writes `~/.pi`; the one inside WSL is readable by your Linux user only. When it runs a delegated task, Pi contacts the model's service like any coding agent; the plugin starts it with Pi's own update check and telemetry off, and with Pi's offline mode on, so that it downloads nothing while it works (without ripgrep or fd on `PATH`, its search tools fail with an error instead of fetching them). **Limit:** Pi's tools are not confined to the task's folder. Like any coding agent run as your user, it can read your files, including its own plain-text key file (one on Windows and, if you install both copies, a second in your Linux home), so a model that is told to, or tricked into it, can see the keys copied there (all of them, not only the key of the service the task runs on). The plugin removes any of those keys from the answers it returns to the coordinator, but the model's service has then already received it. Copy only keys of services whose free-tier exposure you accept, and do not delegate tasks on content you do not trust. The same holds for your own Pi and its `~/.pi`. Pi is never updated on its own: a newer release comes only with a new AI Meter version, and only if you press the button again.
- **Service definitions** can make requests to the addresses they name. AI Meter saves [raw usage responses](docs/PROVIDERS.md) locally for diagnostics. Only top-level fields listed in the definition's `private` setting are masked. Install definitions only from sources you trust.
- **Local models**: requests to `127.0.0.1` only, which never leave the PC. To tell how much memory a model holds, AI Meter also reads on this PC the memory counters of the server's process, for a server in WSL the files `/proc/meminfo`, `/proc/<pid>/status` and `/proc/<pid>/cmdline` through the WSL share (of a command line only the port, the model file and two options are used, and nothing is kept), and the header of a GGUF model file. None of it leaves the PC.
- **Update check** (on by default, Settings → About → *Check for updates*): in the zip and script builds, at most once a day, one anonymous request to `api.github.com` for the latest release of AI Meter (`/repos/dichiara19/ai-meter/releases/latest`, or the list of recent releases if you include pre-releases). It sends no cookies, account, identifier or version, only the `User-Agent: ai-meter` header that GitHub requires, and like any request it reveals your IP address to GitHub ([GitHub's privacy statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement)). If a newer version exists it shows a notice; it never downloads or installs an update, and offline or rate-limited checks fail silently. The Microsoft Store version does not run this check and does not contact GitHub for it. It looks for nothing by itself: the Store installs updates, and only when you press *Check for updates* in Settings → About does it ask the Microsoft Store, through Windows, whether an update is available; *Update* then has the Store download and install it.
- **Delegation (MCP)**: coding-agent plugins can reserve room on a free model's pool through AI Meter. AI Meter keeps these leases in `%APPDATA%\AIMeter\leases.json`: pool, model, agent, times and the counts the plugin reports (requests, rate limits, tokens, cost), for 30 days, per pool and per model; each model's counts are its track record, which orders the candidates. The models you mark as preferred or avoided for delegation are kept in the settings. The lease book contains no task text, code or keys. The plugin starts the delegated agent. The one place AI Meter keeps a key outside its own encrypted store is the optional Pi above: for each service you tick there, it copies that key into Pi's own `auth.json`, a plain-text file as in any Pi installation (readable by the agent, see the limit above), and removes the entry when you untick the service, remove the key in AI Meter or remove that copy of Pi. A stopped WSL distribution keeps its file until AI Meter can sync it again. If a key found in another app becomes unavailable, Pi can keep its copy while the service stays ticked. No MCP tool returns a key. The [delegation plugin](plugins/ai-meter/README.md#privacy) keeps each task's text and the agent's output in `~/.aimeter/jobs` on your PC for seven days. Delegation on your Claude or ChatGPT plan is off until you turn it on in Settings → MCP → Subscription plans; to offer it, AI Meter uses only what it already reads for the limits (the windows, extra usage, Codex credits, and from Codex's own `account/read` only whether it is signed in with ChatGPT or an API key), plus the list of models Codex caches in its own folder (`~/.codex/models_cache.json`). Before starting Claude Code or Codex on a plan, the plugin runs their own `auth status` or `login status` command and keeps only the sign-in method, never the account it names.
- **AI apps (MCP)**: apps you connect in Settings → MCP read AI Meter's latest data through a named pipe that only your Windows user can open. An app can ask for newer data. AI Meter then reads your usage again from the same services listed above, at most once a minute per service. Nothing else leaves the PC because of it, but what an app reads can reach that app's model provider as part of your conversation. Keys, tokens and account identities are never shared; session titles only if you turn on *Share session titles*.

You can turn off service connections in Settings → Services and the GitHub update check in Settings → About. Local model queries stay on the PC.


## Contributing

Bug reports, translations, new services and code are welcome: see [CONTRIBUTING.md](CONTRIBUTING.md). Questions and ideas go to [Discussions](https://github.com/dichiara19/ai-meter/discussions), security issues to a [private report](SECURITY.md). To chat with other users and contributors, join the [Discord server](https://discord.gg/dNwTnw9Q6g). Everyone is expected to follow the [code of conduct](CODE_OF_CONDUCT.md).

## Contributors

Thank you to everyone who has made AI Meter better.

- [@Murzinio](https://github.com/Murzinio): the Z.ai Coding Plan, xAI, Mistral Vibe, Grok, Modal, Xiaomi MiMo, Muse Code, OpenCode Go, Qwen Token Plan, Amazon Bedrock and OrcaRouter services, Kimi Code support, the order of services, Grok CLI and Mistral Vibe sessions, off-peak hours for DeepSeek and Z.ai, the video memory reading, and the reports behind the Antigravity sign-in fix, the taskbar switch and the desktop widget fix.
- [@Juris-S](https://github.com/Juris-S): the Gemini quotas for Antigravity.
- [@lalibi](https://github.com/lalibi): the report behind the ChatGPT limits fix with T3 Code.

## Support

AI Meter is free and open source, and it stays that way. If it is useful to you and you would like to chip in, you can [buy me a coffee](https://buymeacoffee.com/giuseppedichiara); a star or a bug report helps just as much.

[![Buy me a coffee](https://img.shields.io/badge/Buy%20me%20a%20coffee-support-f59e0b)](https://buymeacoffee.com/giuseppedichiara)

## Third-party services

AI Meter is an independent project, not affiliated with, endorsed or sponsored by Anthropic, OpenAI, GitHub, Microsoft, Anysphere (Cursor) or any other service it shows. Names and logos belong to their owners (see [NOTICE](NOTICE)); logos are read at runtime from apps installed on your PC, and screenshots show them only to identify the services.

Some of the usage data comes from endpoints that the services use in their own apps but do not document publicly. They can change or stop working at any time, and AI Meter reads them only for your own account, with the sign-in those apps already have. You are responsible for using each service according to its terms.

## License

Copyright 2026 Giuseppe Gabriele Di Chiara. Licensed under the [Apache License 2.0](LICENSE); versions up to 0.3.1 were released under the MIT License.

The name "AI Meter" and its logo are trademarks and are not covered by the license: forks and modified builds need their own name and icon, see [TRADEMARKS.md](TRADEMARKS.md).
