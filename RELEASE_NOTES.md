## What changed since 0.15.0

Two new services, the order of services in your hands, and OpenCode Go in every language.

### New services
- **OrcaRouter**: the wallet balance, the spendable amount, the agent's monthly cap and the total usage of an OrcaRouter account, read with an `sk-orca-` API key. You can also choose a free-tier daily limit: AI Meter then reads the request count from an optional local counting proxy on 127.0.0.1, so the connection stays on this PC. The logo is OrcaRouter's own, bundled with its permission. By [@Murzinio](https://github.com/Murzinio) (#151).
- **Kimi Code**: the Kimi (Moonshot) card now also shows the 5-hour, weekly and monthly quotas of a Kimi Code subscription, beside the API balance: one card and one switch for both. AI Meter reads them through the installed Kimi Code CLI, which uses its own sign-in; it never reads the CLI's credentials, and the CLI never outlives the reading, even if AI Meter closes. By [@Murzinio](https://github.com/Murzinio) (#167).

### Settings
- **Order of services.** Sort the services by name, by most or least used, or in your own order, dragged in Settings → Services. The panel, the desktop widget, the pill, the tooltips and Settings all follow it. A search box above the list finds a service as you type. By [@Murzinio](https://github.com/Murzinio) (#166).

### Fixes
- **OpenCode Go in every language.** Its description, sign-in texts and quota names were in English in Italian, Spanish, French, German and Portuguese.

### Thanks
- [@Murzinio](https://github.com/Murzinio) wrote the OrcaRouter service (#151), the order of services (#166) and Kimi Code support (#167).

## What changed in 0.15.0

Five new services, sessions on more cards, off-peak hours, video memory read from one graphics card at a time, and slow services that no longer hold up the others.

### New services
- **Xiaomi MiMo**: the balance of a MiMo pay-as-you-go API account, with its bonus credit, today's and this month's spending, and this month's requests and tokens. By [@Murzinio](https://github.com/Murzinio) (#137).
- **Muse Code**: the 5-hour and weekly quotas of a Muse Code subscription, Meta's coding agent, read with the sign-in `muse login` saves. While the 5-hour window is idle Meta sends no quotas at all, so the card keeps the last reading, labelled with its age, until each quota resets. By [@Murzinio](https://github.com/Murzinio) (#144).
- **OpenCode Go**: the rolling 5-hour, weekly and monthly quotas of an OpenCode Go subscription, and when each resets. AI Meter reads them with a Go API key or, without one, through the sign-in of the OpenCode v2 CLI on Windows; the CLI runs in the background, so it never holds up the other cards. By [@Murzinio](https://github.com/Murzinio) (#163).
- **Alibaba · Qwen Token Plan** (off by default): the 5-hour, weekly and monthly quotas of a Qwen Token Plan or Coding Plan, read by running the installed `bl` (bailian-cli) program with its own console sign-in. AI Meter makes no request to Alibaba itself. By [@Murzinio](https://github.com/Murzinio) (#154).
- **Amazon Bedrock** (off by default): today's and this month's requests and input and output tokens, read through the installed AWS CLI from CloudWatch, with CloudTrail as a fallback when access is denied. You can opt in to a cost estimate for Amazon Ergo 1.0, or to the account's billed spend from Cost Explorer, which AWS charges $0.01 per query and AI Meter reads at most once a day. AI Meter never reads your AWS credentials. Permissions and coverage are in [docs/BEDROCK.md](docs/BEDROCK.md). By [@Murzinio](https://github.com/Murzinio) (#156).

### Sessions on the right card
- **Mistral Vibe sessions** active in the last 30 minutes appear on the Mistral Vibe card, on Windows and in WSL, with title, model, context in use and whether the agent is working. Conversation logs are not read. By [@Murzinio](https://github.com/Murzinio) (#142).
- **Current OpenCode sessions.** OpenCode's newer database format returned no sessions; they are read again, and a session on a service with its own card, such as OpenRouter, appears on that card. Their tokens and costs are not yet in the history or today's spending. By [@Murzinio](https://github.com/Murzinio) (#153).

### Off-peak hours
- **DeepSeek and Z.ai** have cheaper hours. Their cards show those hours in local time, whether they apply now and when that changes, and the taskbar pill marks the service with a green dot while they do. **Off-peak hours** under *In the panel*, on each service's page in Settings, hides the section. By [@Murzinio](https://github.com/Murzinio) (#143).

### Local models
- **Video memory as Task Manager shows it.** The card's usage added up every process's video memory, which counts memory shared between processes several times: a 24 GB card with 4 GB in use read as 1 GB free. It now comes from the card's own counter. By [@Murzinio](https://github.com/Murzinio) (#141).
- **One graphics card at a time.** On a PC with more than one, such as a laptop with an integrated and a discrete card, the video memory row mixed the cards' total, usage and models. It now shows the card the models are on, otherwise the one with the most memory, and every figure in the row belongs to that card (#140, #160).
- **llama.cpp can sleep.** Reading `/slots` kept an idle `llama-server` awake, so it never released its model. **Settings → Services → Local models → llama.cpp monitoring** offers *Slots*, the default, which reads `/slots` only while a request is running, and *Passive checks*, which never does. On builds with idle sleep, activity needs b10519 or later started with `--metrics`; a note on the model says so when it is missing. By [@Murzinio](https://github.com/Murzinio) (#155).

### Steadier refreshes
- **A slow service no longer holds up the others.** Modal's reading runs its CLI, which can take up to 30 seconds; it now runs in the background, and the other cards refresh meanwhile. A program that runs out of time is ended together with everything it started. An MCP refresh waits for a reading in progress instead of returning the previous one as new (#159).

### Modal
- **Usage as Modal's dashboard counts it.** The card counted the gross metered cost, before the free storage and network egress allowances: on a real workspace $13.51, where Modal counts $6.91 of the $30 credits. It now counts usage after those allowances and before credits. By [@Murzinio](https://github.com/Murzinio) (#162).

### Look
- **Official logos for Grok, xAI and Modal**, which their owners publish to identify their services (#158).
- **Readable in the dark theme.** Grok's bars, activity dots and pill were dark grey on dark surfaces; they are now light. A monogram's letter is now black or white, whichever contrasts more with its badge. By [@Murzinio](https://github.com/Murzinio) (#152).

### History and MCP
- **Counts apart from money.** A service definition can say what a number counts, such as requests or tokens. Such figures, and the weekly usage shares, are listed in the history under a new *Counts and shares* table, and MCP `get_spend` no longer reports a token count as credits spent (#137).

### Privacy policy
- **Every connection listed.** The privacy policy in the README now lists each connection AI Meter can make (sign-in, usage, model information, updates and optional downloads) and how to remove everything it set up. By [@Murzinio](https://github.com/Murzinio) (#161).

### Thanks
- [@Murzinio](https://github.com/Murzinio) wrote the Xiaomi MiMo service (#137), the Muse Code service (#144), the OpenCode Go service (#163), the Qwen Token Plan service (#154), the Amazon Bedrock service (#156), the Mistral Vibe sessions (#142), the off-peak hours (#143), the video memory reading that matches Task Manager (#141), the current OpenCode sessions (#153), the dark-theme contrast fix (#152), the llama.cpp idle-sleep support (#155), the Modal usage fix (#162) and the privacy documentation (#161), reported the mixed graphics cards (#140), and reviewed the background reads and the per-card video memory (#159, #160).

## What changed in 0.14.1

- **ChatGPT's limits stay in place while T3 Code runs a chat.** With T3 Code's *Connect with ChatGPT* sign-in, Codex logs usage readings without the plan's limits, and AI Meter took the newest of them as the current reading: the taskbar pill showed a dash instead of ChatGPT's percentage. Those readings are now skipped (#136).
- **Reset times are no longer cut in half.** When a limit's line was too long for its card, the cut could fall inside the reset time: "resets Tue 16:34" read as "resets Tue 1…", a different day. Lines are now shortened between words, and the tooltip still gives the full times (#145).

### Thanks
- [@lalibi](https://github.com/lalibi) reported the missing ChatGPT limits with T3 Code (#136).

## What changed in 0.14.0

Modal joins the services, Grok and Antigravity show their CLI sessions on their own cards, and the PC's memory is one bar, with WSL as part of it.

![The local models card: video memory, then the PC's physical memory as one bar split into Windows system and apps, the models, WSL and what is available, with WSL's line beneath it; a mixture-of-experts model with its own bar, and ComfyUI](https://raw.githubusercontent.com/dichiara19/ai-meter/v0.14.0/docs/media/local-models-dark.png)

### New service
- **Modal**: the metered spend of your Modal workspace this month, read by running the installed Modal CLI with its own sign-in; AI Meter makes no request to Modal. With a monthly budget for Modal in Settings, a bar with a forecast and notifications at 80% and 95%; without one, the month's amount. The tooltip breaks the amount down by resource and lists credits and adjustments. Read every 30 minutes, hourly on battery, since each reading starts the Python CLI. Off by default. By [@Murzinio](https://github.com/Murzinio) (#130).

### Sessions on the right card
- **Grok CLI sessions** active in the last 30 minutes appear on the Grok card, with their title, model and whether a turn is in progress. Only each session's summary and the end of its event log are read, never the conversation. By [@Murzinio](https://github.com/Murzinio) (#132).
- **Antigravity CLI sessions**, on Windows and in WSL, appear on the Antigravity card. Until now they stayed under the local models (#134).

### Grok
- **A fresh week reads as unused.** At the start of a weekly credit window the Grok card stayed empty until some credit was spent: the service sends no percentage when it is 0. It now shows the whole week left. By [@Murzinio](https://github.com/Murzinio) (#132).

### Local models
- **One bar for the PC's physical memory.** The card drew two bars for one memory, the PC's and the WSL virtual machine's, and an outline of the room up to WSL's ceiling that looked like memory set aside. The PC's bar now shows Windows system and apps, the models, WSL and what is available. Beneath it, a line in WSL's colour says how much physical memory WSL holds and what Linux sees as available inside it, which counts reusable cache and the room up to its limit; the tooltip explains the difference (#131).

### Microsoft Store version
- **Updates on request.** The Store version asked the Store once a day, in the background, whether an update was waiting; on a Store install that left the update paused in the Store's download queue. **Settings → About** now has *Check for updates* and, when one is available, *Update*, which has the Store download and install it. After an update, Windows starts AI Meter again (#129).

### Thanks
- [@Murzinio](https://github.com/Murzinio) wrote the Modal service (#130) and the Grok fresh-week fix and CLI sessions (#132), and checked both against real accounts.

## What changed in 0.13.1

- **Plainer texts, in all six languages.** Descriptions in Settings, on the welcome screen, in the history and in the notifications now say what a setting does in one short line, as the settings of Windows do. What leaves the PC is described in the privacy policy, which **Settings → About** opens with its own *Privacy policy* button.
- **Touchpad scrolling at the right speed.** With a precision touchpad, Settings and the history scrolled several times too far. They now move with the fingers, as they do with a mouse wheel.
- **The close button reaches the window edge.** In Settings and in the history, its red highlight stopped a few pixels short of the corner.
- **History tabs.** A tab's title was highlighted while the pointer was anywhere on its page. It now is only while the pointer is on the title.

## What changed in 0.13.0

Local models are shown where they really are: in video memory, in system memory, in swap or still on disk, on Windows and inside WSL, for any engine.

![The local models card: bars for video memory, system memory split into Windows, the models and WSL, and memory inside WSL; a mixture-of-experts model with its own bar, its experts, key-value cache and speed; ComfyUI with the memory it holds](https://raw.githubusercontent.com/dichiara19/ai-meter/v0.13.0/docs/media/local-models-dark.png)

### Local models
- **System memory, not only video memory.** Until now a model in WSL showed its video memory alone, and one on Windows showed system memory only when its video memory was unknown: a model kept mostly in system memory looked far smaller than it is. Each model now shows what its process holds, on Windows and inside WSL, without starting anything in WSL.
- **A map of each memory.** Video memory, system memory and, with WSL, the memory inside its virtual machine are bars split into what holds them: the models, other programs and WSL, with an outline of how much more WSL may take before its own ceiling. A memory that is running out is told by the colour of its value.
- **Where each model is.** A model in more than one place has a bar of its own: video memory, system memory, then what is in swap or still on disk. What is on disk is an estimate (the model file's size less what is in memory), marked with `~`. The tooltip says how each figure is known: reported by the server or measured from the process.
- **Under memory pressure** the card says how much of what WSL uses Windows has compressed or paged out.
- **What the engine says of the model's inside**: the experts of a mixture-of-experts model (where they are, how many the card keeps, how often a routed one is found there, how much is being moved to the card), the capacity and format of the key-value cache, and the generation speed. Read from [NInfer](https://github.com/iamwavecut/ninfer-all), now recognised behind its llama-server interface, and, for the speed, from a `llama-server` started with `--metrics`.
- **GGUF model files.** For a model `llama-server` loaded, the file's header says whether it is a mixture of experts and gives the sizes from which the key-value cache's weight is estimated.
- **Not only text.** ComfyUI is recognised, with its version, the video memory it holds and its queue. Any server that answers the OpenAI-compatible `/v1/models` is shown as one entry while its process holds at least a gigabyte, so that a proxy to a cloud service is not taken for a local model. Whatever llama-swap started is recognised by its own interface.
- **MCP.** `list_local_models` returns the same figures: where each model's memory is and how it is known, its engine, speed, key-value cache and experts.
- LocalAI, text-generation-webui and ComfyUI were not always found: a refused request kept its connection, and later requests to the same server timed out. Fixed.

### New services
- **Z.ai Coding Plan**: the 5-hour, weekly and MCP quotas of a GLM Coding Plan, with their reset times.
- **xAI**: the prepaid credit balance of an xAI API team, with a Management API key and the team ID.
- **Mistral Vibe**: the monthly Vibe Code allowance of a Mistral account, as the Vibe CLI shows it, with its reset date and, when one is set, the monthly API budget.
- All three by [@Murzinio](https://github.com/Murzinio), checked against real accounts.
- **Grok**: the weekly credits of a Grok subscription, as grok.com shows them, read with the Grok CLI sign-in. Also by [@Murzinio](https://github.com/Murzinio) (#104).
- Z.ai and Mistral Vibe are shown with their own logos.

### Taskbar and desktop
- **Choose which services the taskbar shows.** With many services on, the pill grew too wide. Each service's page in Settings now has a **Show in the taskbar** switch: a service switched off there leaves the pill and stays in the summary, the panel and the widget.
- **The desktop widget survives Win + D.** *Show desktop* hid the widget together with the windows. It now sits just above the desktop icons: still beneath every app, and visible when the desktop is raised.
- Both asked for by [@Murzinio](https://github.com/Murzinio).

### Lighter
- **A refresh costs less than in 0.12.0.** The processes of the PC, their parents and the memory they hold now come from one system query: on a PC with 618 processes a refresh without network requests went from about 39 ms to about 28 ms. Memory inside WSL is read at most every 30 seconds, 60 on battery.

### Thanks
- [@Murzinio](https://github.com/Murzinio) wrote the Z.ai Coding Plan, xAI, Mistral Vibe and Grok services (#107, #117, #104), checked the first three against real accounts, and asked for the taskbar switch and the desktop widget fix (#111, #112).

## What changed in 0.12.0

Delegation no longer needs a coding agent of your own: AI Meter can set one up for you, and Settings guide you through it.

![Settings, MCP, Delegation agent: what AI Meter found on the PC, Pi installed inside WSL and on offer for Windows, and the keys it may use](https://raw.githubusercontent.com/dichiara19/ai-meter/v0.12.0/docs/media/delegation-dark.png)

### Delegation without your own agent (preview)
- **A coding agent managed by AI Meter.** Until now a delegated task needed Pi or OpenCode already installed, with its own key. In **Settings → MCP → Delegation agent** you can now have AI Meter download Pi, an open-source coding agent, and keep it for delegated tasks:
  - **inside WSL**, where a distribution exists: tasks get a Linux shell, also when the coordinator runs on Windows;
  - **on Windows**, for PCs without WSL: tasks that change files use Git Bash when Git for Windows is installed, otherwise PowerShell, and the page says so.
- **Nothing happens unless you ask.** AI Meter downloads one fixed release of Pi (1.5.2) from its project on GitHub, only when you press *Download*, and checks its SHA-256 before unpacking it. It never updates it on its own, and *Remove* deletes the program, its settings and its keys.
- **Your keys, by your choice.** The copy uses only the keys you switch on in that page, among those AI Meter already has. A key is copied to Pi's own key file in plain text, as in any Pi installation; switching it off or removing Pi deletes it. No MCP tool returns a key, and the plugin removes them from every report it gives the coordinator.
- **Your own agent wins.** Where you have a Pi of your own that can run the task, it is used; the managed copy fills the gaps. It never runs on a subscription plan.
- **The next step, in words.** When a task cannot start, the report now says what you can do: install a copy, switch a key on, or start WSL.
- This part is in the GitHub version. The Microsoft Store version does not offer the download yet.

### Cloudflare Workers AI
- **Models that need the Workers Paid plan are no longer shown as free.** Cloudflare keeps some models for its paid plan and refuses them on a free account. AI Meter now asks Cloudflare's own model catalogue which they are, with each reading of the model list, so the list corrects itself when Cloudflare changes it. They leave the panel's free models and are never offered to a delegated task.
- **Clearer refusals.** When Cloudflare refuses a token that can read your usage but may not run models, the report names the missing permission (*Workers AI*) and where to add it.
- NVIDIA API Catalog and Cloudflare models can be delegated through the managed copy, with your consent for the free tier.

### Settings
- **AI apps is now MCP**, an overview with a page for each purpose instead of one long scroll: *Connected apps*, *Delegation agent*, *Model order* and *Subscription plans*. Each row of the overview shows its state at a glance.
- The texts of these pages are rewritten, shorter and plainer, in all six languages.
- Replacing a service's key keeps it selected for delegation: the switch comes back with the new key.

### Plugin for Claude Code and Codex
- Version 0.3.0. It asks AI Meter for a managed copy when you have no agent, picks the shell for each task, and keeps working with older versions of AI Meter without the new parts.

### Privacy
- Only if you press *Download*: a request to `github.com` for Pi's release archive. Nothing about you is sent.
- While Cloudflare Workers AI is on: a request to `api.cloudflare.com` for its model catalogue, with your token and account ID, every 12 hours. A token without the *Workers AI: Read* permission is refused there, and AI Meter then uses the list it ships with.

### Known limits
- One WSL distribution, the one AI Meter is set to.
- A task started from Windows in the copy inside WSL runs without your shell profile, so tools installed per user (such as a Node managed by `nvm`) are not found.
- Like any coding agent run as you, the copy can read your files, its own key file included. Select only keys whose free-tier exposure you accept, and do not delegate tasks on content you do not trust.

## What changed in 0.11.1

- **Antigravity is found on Windows.** Current versions of Antigravity CLI keep their sign-in in Windows Credential Manager instead of a file, so AI Meter said "Not found on this PC" although the CLI was signed in (#94, reported by [@Murzinio](https://github.com/Murzinio)). AI Meter now reads the sign-in from there. It only reads it and never changes it.
- **Sign in…** for Antigravity opens the CLI in your user folder, so it no longer asks whether to trust a Windows system folder.
- **Gemini quotas for Antigravity.** The 5-hour and weekly limits of the Gemini models now appear beside those of the Claude and GPT models. Thanks to [@Juris-S](https://github.com/Juris-S) (#93).

## What changed in 0.11.0

### Delegation (preview)
- **The most suitable model first.** Without a model of your choice, a delegated task went to the first free model in alphabetical order. AI Meter now orders the candidates by suitability and says why each one stands where it is:
  - your preference comes first: in **Settings → AI apps → Delegated tasks** each free model can be *Preferred* or *Avoided*;
  - then how each model did on this PC over the last 30 days (tasks completed, failed or rate limited);
  - then what the model states: a reply long enough for a coding task, the size of its weights, its context window;
  - for the same model, the agent that spends fewer tokens per request.
- **Your subscription plans, if you allow it.** A task can run on Claude Code or Codex with the room left in your Claude or ChatGPT plan. It is off by default and never pay-as-you-go:
  - each plan is turned on in **Settings → AI apps → Delegated tasks**, with a reserve that delegation never touches (40% of the 5-hour window and 25% of the weekly one, unless you change them);
  - a plan with extra usage or credits on is left out, and so is the plan the coordinator itself runs on;
  - free models still come first, unless the plan's room would be lost at its next reset;
  - the agents start without API keys and without your own configuration, and only where their sign-in is with the plan. For now they run in WSL.
- **A report the coordinator can check.** The result of a task now lists what the agent did (commands, files written, failures), includes new files in the diff, tells errors the agent recovered from apart from a failure, and gives the duration and, for a plan, the window the task drew from.
- The plugin for Claude Code and Codex is version 0.2.0. It works with older versions of AI Meter, without the new order and the plans.

### Fixes
- **Settings are not lost when the file is busy.** If another program held `settings.json` for a moment (OneDrive, an antivirus), AI Meter could start as if for the first time and then overwrite your settings with the defaults. It now waits and retries, and never writes over a file it could not read.
- The Copilot sign-in opens only GitHub's own https page.
- A model name with an empty part, such as `gpt-5-`, no longer causes an error.

### Privacy
- To order models by size, AI Meter asks `huggingface.co`'s public API for the number of parameters of a model whose list names its repository, as OpenRouter's does. No key is sent, only the repository's name, once per model.

## What changed in 0.10.3

- **Start with Windows after moving to the Store version, without a gap.** In 0.10.2, if Windows could not tell AI Meter the state of its startup task at the moment it started, the Store version treated the question as answered and never asked again. It now asks at the next launch instead.
- The Microsoft Store receives 0.10.2's changes with this version.

## What changed in 0.10.2

- **Start with Windows after moving to the Store version.** If you used the GitHub version before installing AI Meter from the Microsoft Store, the Store version kept your settings but never asked whether to start with Windows, so AI Meter no longer started at sign-in. It now shows the first-launch window once more, with your other choices as they were: closing it changes only *Start with Windows*.
- **A visible start.** Until the first reading arrives, the taskbar pill shows a gently pulsing placeholder instead of nothing, so it is clear that AI Meter has started and where it lives.
- **Delegation plugin.** On Windows, a task delegated to Pi in WSL could be reported as failed after it had finished, because WSL kept its working folder open for a while. After a move from the GitHub version, the plugin could also fail to start AI Meter. Both are fixed.

## What changed in 0.10.1

- **The notification-area menu opens on every PC.** On some PCs with a touchscreen or pen, right-clicking the AI Meter icon showed an error window instead of the menu (#74). The cause was a pen or touch driver that reports one of its properties twice, which Windows' newer touch support in .NET cannot handle. AI Meter now checks the devices when it starts. On such a PC it uses the older touch support: the mouse and keyboard work as usual, and touch behaves as it did before 0.10.0. Any other unexpected error in the icon's menu is written to `errors.log` instead of showing an error window.

## What changed in 0.10.0

Everything since 0.8.6, including the 0.10.0-rc.1 release candidate and the fixes that followed it.

### Touch and full-screen apps
- **Touch.** A tap on the taskbar pill opens the panel at the first try, every list scrolls with a finger, press and hold shows a tooltip or the right-click menu, and buttons and rows are larger.
- **The taskbar pill stays out of full-screen apps.** It hides while a video, game or presentation fills the screen and comes back right after, just above the taskbar.

### Clearer numbers
- **Every value says what is left, in its own unit.** Quotas read "18% left", credit limits "$0.73 left of $15.00" (just "$0.73" in the taskbar pill), and local models' video memory "4.6/16 GB" free out of the total. The same wording appears in the pill, the panel, the widget, the overlay, tooltips and the notification-area menu. Bars match the number shown.
- **Your choice.** In **Settings → Where to see it** you can show what is used instead of what is left, or show credit limits as a percentage. Notifications always say what is left, since they warn that a limit is running out.
- **Logos without the apps.** When Copilot or ChatGPT/Codex is not installed, AI Meter shows the official logo that GitHub and OpenAI publish to identify their services. Claude and any other service without a logo show their initials.

### New services and agents
- **Cloudflare Workers AI:** the Neurons used today against the free 10,000 a day, which reset at midnight UTC, and what the Neurons beyond them cost today, this week and this month, so spending and budgets work as for OpenRouter. *Create a key* opens Cloudflare's token page with the read-only analytics permission already filled in. The token and account ID can also come from OpenCode, Pi or Hermes. An account ID copied together with the dashboard's address now works too.
- **Hermes Agent:** its recent sessions appear among the coding agents, and what it spent counts among today's models. Its `.env` keys are found like those of OpenCode and Pi, and **Settings → AI apps** copies its `hermes mcp add` command.
- **NVIDIA API Catalog and Gemini API:** these services cannot report usage or limits. They are listed in Settings as model catalogues for the AI apps you connect, never on the taskbar, panel or widget.
- **Antigravity CLI** replaces the discontinued Gemini CLI in **Settings → AI apps**, and its recent sessions appear among the coding agents with their title, status and model.

### Claude
- Signing in to Claude no longer opens a console window, and the desktop app's Claude Code is found.
- The Claude card shows your plan's monthly API credits.
- AI Meter keeps one data folder even when it is started from another app's package.

### Delegation (preview)
- **A plugin for Claude Code and Codex** hands self-contained tasks to a coding agent you already have (Pi or OpenCode) on a free model that AI Meter finds has room.
  - Agents are read-only by default, and their changes go to a new Git worktree.
  - API keys and tokens are kept away from the delegated agent.
  - A job counts as done only when its outcome is verified.
  - See the [plugin's README](https://github.com/dichiara19/ai-meter/blob/main/plugins/ai-meter/README.md).
- **AI apps can ask for fresh data:** MCP tools accept `max_age_seconds`.
- **Choosing where a task runs:**
  - `list_candidates` lists the free models a task can run on now, through which agent and with how much room.
  - `describe_dispatch` says how a plugin starts that agent.
- **Cloudflare Workers AI as a free tier:** with your consent, its models can take delegated tasks within the day's free Neurons. AI Meter grants each task a budget that keeps a reserve, and the plugin stops the agent when the task reaches it.

### Updates
- AI Meter now tells stable releases from pre-releases. The update notice offers only stable versions, unless you opt in to betas and release candidates in **Settings → About**.

### Also
- The copy buttons in **Settings → AI apps** confirm on the button itself.
- Many fixes from code reviews: lease times, CLI discovery, failing services, the Codex `config.toml` editor and the MCP pipe host.

## Download

- **AIMeter-script.zip** (recommended): unzip and run `Start AI Meter.cmd`. Works with Smart App Control enabled.
- **AIMeter.zip**: unzip and run `AIMeter.exe`. The executable is unsigned and may be blocked by Smart App Control.

To update, exit AI Meter, replace the files in its existing folder and start it again. Settings and usage history are retained. Requires Windows 10 or 11 with .NET Framework 4.8.
