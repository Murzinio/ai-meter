# Maintainers

| Maintainer | Role | Looks after |
|---|---|---|
| [@dichiara19](https://github.com/dichiara19) | Owner | The whole project. Releases, the Microsoft Store, CI, signing and repository settings are the owner's alone. |
| [@Murzinio](https://github.com/Murzinio) | Maintainer | Reviews and approves pull requests: services and providers, coding-agent sessions, local models, the interface, tests and documentation. |

[.github/CODEOWNERS](.github/CODEOWNERS) follows this table, so GitHub asks the right maintainer to review each pull request.

## How pull requests are reviewed

- Every pull request is reviewed by a maintainer who did not write it: the owner's pull requests by the maintainer, the maintainer's by the owner, and other contributors' by either.
- One approval from a maintainer is enough to merge. Pull requests are merged with **squash**, and the `build` check must pass.
- Either maintainer can merge without the other's approval when waiting is not reasonable, for example an urgent fix while the other is away. Say why in the pull request.
- Changes to CI, the build scripts, releases, the Store and the files that govern the project (see CODEOWNERS) need the owner's review.

## What a review checks

Beyond the guidelines in [CONTRIBUTING.md](CONTRIBUTING.md):

- **Privacy.** Usage requests go only to the enabled service's own endpoint. Check sign-in, model catalogues, public metadata, updates and optional downloads against the [documented connections](README.md#network-connections-and-local-data). Local requests go to `127.0.0.1` and must never load a model. Check that polling lets idle models sleep. No telemetry.
- **Performance.** No tight polling and no timers under a second. Command-line tools and databases are read no more often than the data changes. A slow or hung service must not hold up the other cards.
- **Logos and brands.** A logo is bundled only when its owner publishes it to identify the service, it is used only for that, and it is attributed in [NOTICE](NOTICE). Otherwise the card shows a monogram.
- **Code quality.** C# 5, no new dependencies, the style of the surrounding code, tests for new behaviour, and translations for every new string.
- **Interface.** Screenshots in light and dark mode, and a note on whether they show real data or sample data.

## Owner only

- Release tags (`v*`), GitHub releases and the release notes.
- Submissions to the Microsoft Store and the Partner Center credentials.
- Code signing, Actions secrets and environments, branch and tag rules, and repository settings.
- Changes to this file, the licence, the trademark policy and the security policy.

## Becoming a maintainer

Maintainers are invited by the owner after a sustained run of contributions that already follow these rules. Ask on [Discussions](https://github.com/dichiara19/ai-meter/discussions) or [Discord](https://discord.gg/dNwTnw9Q6g) if you would like to help review.
