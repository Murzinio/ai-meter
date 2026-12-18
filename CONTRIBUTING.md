# Contributing to AI Meter

Thanks for helping! AI Meter is a small, native Windows 11 app, and contributions of every size are welcome: a bug report, a translation, a new service or a feature.

## Ways to contribute

- **Report a bug** or **ask for a feature**: open an [issue](https://github.com/dichiara19/ai-meter/issues/new/choose) with the matching form.
- **Questions, ideas, your setup**: use [Discussions](https://github.com/dichiara19/ai-meter/discussions).
- **Chat with users and contributors**: join the [Discord server](https://discord.gg/dNwTnw9Q6g). Larger pieces of work have a post in its `#workstreams` forum, but decisions are still recorded on the GitHub issue.
- **Add a service**: most services are a small JSON file, no code needed. See [docs/PROVIDERS.md](docs/PROVIDERS.md).
- **Translate**: strings live in [`src/StringsTable.cs`](src/StringsTable.cs) and [`src/StringsHistory.cs`](src/StringsHistory.cs). Improving an existing language or adding a new one are both welcome.
- **Security issues**: please don't open a public issue, see [SECURITY.md](SECURITY.md).

For anything bigger than a small fix, open an issue first so we can agree on the approach before you write code.

## Build and run

You need Windows 10 or 11; no SDK and no Visual Studio are required.

```powershell
# compile into bin\ with the C# compiler that ships with .NET Framework 4.8
powershell -ExecutionPolicy Bypass -File build.ps1 -NoInstall
```

Run the regression tests with `powershell -NoProfile -Sta -ExecutionPolicy Bypass -File tests/run.ps1`. They compile the application sources in memory, use temporary files and isolated registry keys that are removed afterwards, and contact only local HTTP fixtures. They do not start AI Meter or use your saved accounts. CI runs them before building.

- **Run the build:** start `bin\AIMeter.exe`. If Smart App Control blocks unsigned executables on your PC, run `AIMeter.ps1` from the repository instead (`Start AI Meter.cmd` does the same).
- **Close the installed copy first.** Only one instance runs at a time: exit any installed AI Meter from its menu before starting your build.
- Launching a test build preserves existing startup registrations, including entries disabled in Windows. Use `build.ps1` without `-NoInstall` to update the installation and its shortcuts; changing *Start with Windows* explicitly in the app applies to the copy currently running.
- **`--demo`** shows demo data, handy for UI work and screenshots.
- **`tools\render-media.ps1`** regenerates the README images in `docs\media` from the real interface (the GIF needs ffmpeg).
- **`tools\render-history.ps1`** renders the history dashboard from isolated sample data, including both themes, empty states and release compositions. Copy the two `history-*-release.png` images to `docs/media/history-dark.png` and `docs/media/history-light.png` when updating release screenshots.
- **`build.ps1 -Package`** also builds the Microsoft Store MSIX (needs the Windows SDK, which GitHub Actions has).

## Guidelines

**Code**
- C# 5, compiled by `csc.exe` of .NET Framework 4.8 with `/langversion:5`. That means no string interpolation, `?.`, `nameof` or expression-bodied members. Pull requests that don't build are caught by CI.
- No NuGet packages and no new dependencies. The app uses WPF and the Windows APIs only; no WebView, no Electron.
- Match the style of the surrounding code. Write comments in British English, explaining behavior or constraints that are not obvious from the code. Translate existing comments when revising a file.
- Keep it light. No tight polling loops and no timers under a second. Read files only when they change and large logs only from their tail. Never wake WSL: it is read only when it is already running.

**Strings**
- Write user-facing text in English through `L.T`, `L.F` or `L.N`.
- Add the translations to `src/StringsTable.cs` (or `src/StringsHistory.cs` for history features) for the other five languages. If you can't, say so in the pull request and we'll fill them in.

**Privacy rules** (non-negotiable)
- **No telemetry.** Do not add analytics or update checks. The existing GitHub release check is optional and disabled in the Store build.
- **Usage requests** go only to the service's own endpoint and only for services the user turned on. Keep model catalogue and metadata requests within the [documented destinations](README.md#network-connections-and-local-data). Query local models only on `127.0.0.1` and check for side effects such as loading a model or keeping it awake.
- **Never refresh, store or send another app's tokens** anywhere but to that service. Never read browser cookies.
- **Saved API keys** in AI Meter's own store are encrypted with Windows Data Protection. See the separate consent and storage rules for managed Pi below.

**Delegating tasks** (preview, see [ADR 0001](docs/adr/0001-optional-agent-orchestration.md) and [ADR 0002](docs/adr/0002-delegation-through-coordinator-plugins.md))

Delegation does not loosen the rules above. AI Meter chooses where a task runs and keeps capacity leases. Coordinator plugins in `plugins/` run the coding agent the user already has, such as Pi or OpenCode. Work on it must keep these limits:
- **The plugin starts delegated agents.** Only the user can install [managed Pi](docs/MCP.md#managed-pi) through Settings. No MCP call installs an agent.
- **Keys.** Permission to find keys covers monitoring only. Agents use their own sign-in. Copying a key into managed Pi's plain-text `auth.json` requires separate consent for that service. The plugin reads the file to redact keys from job output.
- **What MCP returns.** MCP tools never return keys, tokens or account identities. Dispatch descriptions never contain the task text or a shell string.
- **What is stored.** Leases hold only pool, model, agent, times and outcome counters: never task text, code, logs or keys. Nothing from delegation goes into the usage history.
- **Code.** The core stays C# 5 with no NuGet or Node. The plugins are separate, use what their coordinator's plugins use, and are not built into the app.
- **Plugin defaults.** Tasks are read-only. A task that changes a repository runs in a new worktree and is never merged automatically.
- **Plugin tests.** `node --test plugins/ai-meter/tests/delegate.test.mjs plugins/ai-meter/tests/plan.test.mjs` runs the plugin against a fake AI Meter and fake agents, on Windows and Linux in CI. The plugin uses only Node's standard library.

The roadmap and its status are in [docs/plans](docs/plans/agent-orchestration.md).

**User interface**
- Follow Windows 11 Fluent design, in both themes.
- Attach screenshots in light and dark mode to pull requests that change the UI. `--demo` helps.

## Commits and pull requests

1. Fork the repository and create a branch from `main` (for example `fix/taskbar-dpi` or `feat/gemini-cli`).
2. Keep one topic per pull request.
3. Write commit messages in English with an imperative title: "Add Gemini CLI quota", "Fix pill position with a vertical taskbar".
4. Open the pull request and fill in the template. The CI build must pass. A pull request that changes only documentation (Markdown at the root or in `.github`, the issue templates, anything under `docs/`) skips the build, and its `build` check is reported as skipped.
5. A maintainer ([MAINTAINERS.md](MAINTAINERS.md)) reviews it. Pull requests are merged with **squash**, so the pull request title becomes the commit title.

## License

AI Meter is licensed under the [Apache License 2.0](LICENSE). As stated in its section 5, contributions you submit are licensed under the same terms; there is no CLA. The project name and logo are covered by [TRADEMARKS.md](TRADEMARKS.md).
