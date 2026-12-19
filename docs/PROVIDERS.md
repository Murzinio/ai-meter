# Adding a service

Most services in AI Meter are described by a small JSON file instead of code. A definition says where to find the sign-in or API key, which address to ask, and how to read the answer. For an API-only service, you can add and test one definition without compiling the app. If the service also has a local client, see the [session checklist](#checklist-for-a-pull-request).

- Built-in definitions live in [`providers/`](../providers). Include the definition in your pull request to make it available to everyone.
- Your own definitions go in `%APPDATA%\AIMeter\providers` (Settings → Services → *Add a service* → *Open folder*). Restart AI Meter to load them. A file with the same `id` as a built-in one replaces it, which is handy to test changes.
- AI Meter saves the main usage response to `%APPDATA%\AIMeter\<id>-usage-raw.json` for inspection. Extra requests use `<id>-more0-raw.json`, `<id>-more1-raw.json` and so on in the same folder.

> **Treat raw files as sensitive.** AI Meter masks only the top-level fields named in `private` before saving these responses. Without that list it writes the response unchanged. Nested fields can still contain secrets or personal data. Check and sanitise samples before sharing them. See [Muse](../providers/muse.json) for an example.

Claude, ChatGPT/Codex, GitHub Copilot, Antigravity, Grok and Modal have dedicated C# providers; Kimi Code's CLI reader is attached to the Kimi (Moonshot) definition. Local models have their own module.

> A definition can read local files and send what it reads to the address it names. Only install definitions you trust, as you would a script.

## Example

```json
{
  "id": "openrouter",
  "name": "OpenRouter",
  "description": "Spending and limit of your OpenRouter API key.",
  "color": { "light": "#5A5FD6", "dark": "#A6A9F7" },
  "detect": { "env": ["OPENROUTER_API_KEY"] },
  "auth": { "type": "key", "env": ["OPENROUTER_API_KEY"], "page": "https://openrouter.ai/settings/keys" },
  "request": { "url": "https://openrouter.ai/api/v1/key", "headers": { "Authorization": "Bearer {token}" }, "interval": 5 },
  "limits": [
    { "label": "Key limit", "short": "$", "when": "data.limit", "used": "data.usage", "limit": "data.limit", "currency": "USD" },
    { "label": "Spent with this key", "unless": "data.limit", "balance": "data.usage", "currency": "USD" }
  ],
  "i18n": { "it": { "Key limit": "Limite della chiave" } }
}
```

## Fields

| Field | Meaning |
|---|---|
| `id` | Lowercase letters, digits and `-`. `claude`, `openai`, `copilot`, `antigravity`, `grok`, `modal`, `aws-bedrock` and `local` are reserved. |
| `name`, `description` | Shown in Settings and in the panel. Write them in English and translate them in `i18n`. |
| `monogram` | Letter or two shown when there is no logo (default: first letter of `name`). Pick one no other service uses: `X` is Grok's. |
| `color` | Brand color for light and dark theme, `#RRGGBB`. |
| `detect` | When the service counts as installed, which turns it on at first run: `paths` (files or folders), `env` (environment variables), `commands` (programs on the `PATH`). |
| `logo` | `file` (PNG) or `exe` (its icon) of the installed app, first one found wins; paths accept `%VARIABLES%` and `~`. Without an installed app, `image` (and `imageDark` for the dark theme) is a PNG next to the definition file, for example the service's official logo. |
| `processes` | `[{ "name": "app.exe", "title": "App open" }]`: shown as an open app while the process runs. |
| `auth` | Where the secret comes from, see below. |
| `spend` | For services billed in credits: paths of `total` (spent to date), `balance`, and optionally `day`, `week`, `month` (spent in the current UTC period), with `currency` or `currencyPath`, and `scale` to turn the values into money. A value can also be `{ "items", "value", "above" }`: over the array at `items`, the sum of what each item's `value` exceeds `above` by, such as Cloudflare's paid Neurons beyond the free 10,000 of each day. Provider-reported period totals support budget bars, forecasts and threshold alerts. Totals and balances alone produce estimates labelled with their observation start; they cannot establish remaining budget or trigger threshold alerts. A first reading is unavailable, not zero. History is isolated by a hash of the credential and currency; legacy histories without that identity do not seed a baseline. Today's model costs can come from Pi, Hermes and the legacy `message` table in OpenCode or Kilo. See [OpenCode coverage](HISTORY.md#collection-boundaries). |
| `request` | `url`, `method` (default `GET`), `headers`, `body`, `timeout` in seconds (15), `interval` in minutes between requests (5; three times longer on battery). For APIs that report failures in a successful answer, as GraphQL does, `error` is the path of the error and `errorNotice` the message shown when it is present. |
| `more` | An array of extra requests to run when the main request yields a usage reading. Each entry has a `request` and its own `limits`. An optional `key` names a slot in `keys`: AI Meter uses that slot's saved key if present, otherwise the main credential — unless the slot has `ids`, which is a credential of its own: the main credential is never used for it, and the entry also runs when the main request has no credential or its key was refused, so its rows can show without a main reading. While that entry's own key, or a `{key:slot}` value its request names, is missing, the entry is skipped: the request is not sent, its stale rows are dropped and Settings offers the missing slot. See [OpenRouter](../providers/openrouter.json) for an optional management key and [MiMo](../providers/mimo.json) for two date ranges and a Token Plan read with its own key. An entry may name `unreachableHint`: when its request cannot be reached at all (nothing listening, unreachable, timed out), the card and Settings show that note while the main usage still shows; an HTTP error leaves no note. The note is translatable through `i18n` like the other texts. |
| `keys` | Extra values a request needs besides the main secret, by slot name, such as an account id: `{ "account": { "label", "description", "notice", "env", "beside", "besideKey", "ids", "secret", "pattern", "page", "pageLabel" } }`. Requests use them as `{key:account}`. `"secret": false` marks a value that is not a secret, such as an account ID: it is typed in plain sight. `pattern` is a regular expression, matched ignoring case: wherever a value comes from, only the part that matches it is used, so an ID pasted with the rest of the address it was copied from still works, and Settings does not save a value that does not match; a copied text that matches fills the empty box when you come back to it. `page` is where to find the value, opened by a link labelled `pageLabel`. A value comes from the one saved in Settings, then the first `env` variable set, then the field `beside` of the entry where a coding agent keeps the key (for OpenCode's `auth.json`, `metadata.accountId`), or one of the `env` variables exported in the same home. A slot with `ids` is a credential of its own, like `auth`: where the key itself comes from — the saved value, an `env` variable, or the key the coding agents and shell profiles keep under one of those ids — and it never falls back to the main credential. `besideKey` names the slot whose key a `beside` value is read beside, instead of the main key; it is read only while that key is the one the requests send. While none is found the request is not sent: the card shows `notice` and Settings offers the slot, with `label` and `description`. A slot used only by a `more` request is offered after the service refuses the main key, or when the entry that names it is skipped for a missing value. |
| `plan` | Path of the plan name in the answer, shown as a badge. A leading repeat of `name` is left out of it. |
| `choices` | What the user can choose for this service in Settings → *Services*: `[{ "id", "label", "description"?, "options": [{ "value", "label" }] }]` with `id` and the option `value`s stored as the choice (an empty `value` or a missing entry means nothing chosen). `description` is shown under the label. A limit row that names the choice in `limitSetting` uses the chosen value as its limit and is not shown until the user makes one. Choices are offered for definition-driven services; `limitSetting` is resolved while mapping a definition. |
| `limits` | The bars, see below. |
| `notes` | Extra lines under the bars, see below. |
| `keepLast` | `{ "when", "unless" }`, for a service that leaves its limits out while nothing is being used: when a matching answer has no rows, the last one that had them, for the same credential, is shown as a cached reading of its own time, each row until its reset (rows with a `period` are not kept). |
| `private` | Names of top-level fields of the answer to hide in the saved raw copy, such as a key or an e-mail address the service repeats there. |
| `offPeak` | The weekly hours in which the service charges less, shown in local time on the card once turned on in Settings, see below. |
| `freeModels` | A request (`url`, `headers`, `interval` in minutes, default 360; `{token}` is filled as in `request`) for the service's model list, see below. With a `request`, the list is read only while that request succeeds. Without one, it is read whenever the key it names is available, so a service without a usage endpoint can still list its models. Such a service is a **model catalogue**: it has nothing to show on the taskbar, in the panel or on the widget, so it appears only in Settings, under *Model catalogues*. It stays off until the user turns it on, even when its key is found, and its models reach AI apps through MCP. |
| `i18n` | Translations of your texts: `{ "it": { "English text": "Testo italiano" } }`. Languages: `it`, `es`, `fr`, `de`, `pt`. |

### `auth`

| `type` | Secret |
|---|---|
| `none` | No secret. |
| `key` | An API key the user pastes in Settings (encrypted with Windows data protection). `page` is the address where keys are created. |
| `env` | An environment variable. |
| `file` | A file. With `field` the file is JSON and the token is that field; `expires` is the path of its expiry. |
| `sqlite` | A value read with `query` from the SQLite database at `path` (read only), for apps that keep their sign-in there. |

All types also accept `env`, the variables tried first. With `type: "key"`, `pattern` admits only the keys that match it, wherever a key comes from: Settings refuses the others, and one found in another program or named in the environment is passed over. Use `label` and `about` to describe a sign-in in the service's options in Settings. With `type: "key"`, `ids` lists the names coding agents use for the service (OpenCode, Pi, Crush, or any agent whose definition in `agents/*.json` gives `keys`; default: the definition's `id`). If no key is saved in AI Meter, it uses the one those programs keep, or an `export` of an `env` variable in the shell profile, on Windows and in WSL while it is running. `jwt: true` checks the token's `exp` claim and treats an expired token as missing. `notice` replaces the message shown when the secret is missing. `refusedNotice` overrides that message for HTTP 401 and 403. `keyHint` supplies the Settings text when no API key is saved or discovered.

For JSON definitions, users renew an expired sign-in in the app that issued it.

In `url`, `headers` and `body` you can use `{token}`, `{jwt.claim}` (a claim of the token), `{env:NAME}`, `{key:slot}` (a value of `keys`), `{date:utc}` (today's UTC date as `yyyy-MM-dd`), `{date:utc-week}` and `{date:utc-month}` (the Monday of this UTC week and the first of this UTC month), with the filters `|urlencode` and `|afterLast:X` (the text after the last character `X`).

### `freeModels`

| Field | Meaning |
|---|---|
| `format` | `openrouter` (default): `data[].pricing`, `expiration_date`, `context_length`, `top_provider.max_completion_tokens` and `hugging_face_id` (the model's Hugging Face repository, whose weights give its size for the [order of delegation candidates](MCP.md#order)). Only text models with an explicit zero prompt and completion price are kept; an empty `pricing` means unknown, not free. `openai`: `data[].id` only, as NVIDIA's list. `gemini`: `models[]` with `inputTokenLimit`, `outputTokenLimit` and `supportedGenerationMethods`. In the last two, embedding, ranking, safety, speech and image models are left out by name. `models.dev`: the public [models.dev](https://models.dev) catalogue, of which `provider` names the entry to read; models that answer in text and are not deprecated, with `tool_call`, `reasoning` and `limit`. |
| `free` | For lists without prices: `status` (`unknown` unless the service documents it), `kind`, `reference`, `checked` (date) and a `note` for agents saying why. `paidPlan` names the exceptions of a free tier, the models the service offers only on its paid plan: they are listed as paid and never offered to a task. Its `catalogue` is a request to the service's own model list (`url`, `headers`, `timeout`, filled as `request`) with `items` (path of the list), `id` (path of a model's id in an item) and `paid` (path of its marker, true when the model needs the paid plan); it decides for every model it lists, so the list corrects itself. Its `models` (ids), with `reference`, `checked` and `note`, are what the documentation said on that date: they stand for a model the catalogue does not list, or while it cannot be read. |
| `pool` | Name of the counter the limits draw from, such as `openrouter:free`. `{model}` stands for each model id when every model has its own. |
| `allowance` | For a free tier (`free.kind: "free_tier"`): priced models that are free within a daily allocation, as Cloudflare's 10,000 Neurons. `metric` names the limit that counts it, `unit` its unit, `usdPerUnit` the price of one unit beyond it, and `reserve` the units never offered to a task. A delegated task gets the rest as a budget ([MCP](MCP.md#free-tiers-cloudflare-workers-ai)). |
| `limits` | Rate limits of the free models. Each one has a `metric` (`requests_per_minute`, `requests_per_day`, `tokens_per_minute`, `input_tokens_per_minute`, `tokens_per_day`, `concurrent_requests`), a `scope` (`account`, `project`, `model`), `perModel`, and a `source` (`documented`, `provider_reported` or `unknown`) with `reference`, `checked` and `note`. `limit`, `used` and `remaining` are numbers stated in the file, or paths into the usage answer for `provider_reported`. `period: "day"` with `resetZone` (`UTC` by default, or `America/Los_Angeles`) gives the next reset. `emptyIsZero`, as in usage limits, names a list of the usage answer that, present and empty, means nothing used. A limit that exists but has no known value keeps its metric with `source: "unknown"`: never write a guess. |

### `offPeak`

```json
"offPeak": {
  "discount": "50% off",
  "timezone": "UTC",
  "note": "Optional extra note (e.g. holidays).",
  "windows": [
    { "days": ["mon", "tue", "wed", "thu", "fri"], "start": "00:00", "end": "01:00" },
    { "days": ["sat", "sun"], "start": "00:00", "end": "24:00" }
  ]
}
```

| Field | Meaning |
|---|---|
| `discount` | Optional short English label, translatable in `i18n`. |
| `timezone` | Time zone of the windows: `UTC` (default), an offset such as `+08:00` or `UTC-5`, or a Windows time zone ID such as `China Standard Time`. |
| `note` | Optional English text for what the windows cannot say, such as holidays; translatable in `i18n`. |
| `windows` | The off-peak hours. `days` lists `mon` to `sun` (all seven when omitted or `"all"`); `start` goes from `00:00` to `23:59` and `end` from `00:00` to `24:00`. The start is included and the end is not. An `end` not after `start` (including equal `start` and `end`, which spans all 24 hours) runs past midnight into the next day. |

Off-peak hours are off by default: once *Off-peak hours* is turned on for the service in Settings → Services, the card shows a badge while it is off-peak, lists the week converted to the PC's time zone, at the current offset, and says when the price next changes. A schedule with a time zone, day or time that cannot be read is ignored as a whole. State only hours the service documents.

### Paths

A path picks a value from the JSON answer: `data.usage`, `items[0].name`, `items[-1]` (last), `limits[type=session].used` (first element whose `type` is `session`), `$` (the whole answer).

### `limits`

| Field | Meaning |
|---|---|
| `label` | English text, translatable in `i18n`. |
| `short` | Window kind: `5h`, `7d`, `month` or `1d` for the main window of that length, `m` for a secondary limit, `$` for money. The older codes `7g`, `mese` and `1g` are still accepted. |
| `percent` | Path of the used percentage; `percentScale: 100` if the API returns a fraction. |
| `used`, `limit`, `remaining` | Paths of amounts, or numbers written in the file for a documented limit (`"limit": 10000`): the percentage is computed from two of them. `limitSetting` instead names a choice the user was offered in Settings (see `choices`): the choice is the limit, and the row is not shown until the user makes one. |
| `emptyIsZero` | Path of the list that holds `used`, for services that answer with no rows when nothing was used: only a list that is present and empty counts as zero. Otherwise a missing value is unknown, never zero. |
| `currency`, `currencyPath`, `scale` | With a currency the row shows money left (`scale: 0.01` for cents). A negative `scale` also flips the sign: xAI reports its prepaid balance in `total.val` as a string of cents that is negative while the account is in credit, so its definition uses `"scale": -0.01`. |
| `balance` | A balance without a limit appears as an amount without a bar. Supply a path or an aggregate such as `{ "items": "data", "value": "request_count" }` to sum non-negative counts across a list. |
| `unit` | What a `balance` row without a currency counts, such as `"requests"` or `"tokens"` (translatable in `i18n`). A row with a `unit` is a count: it is never treated as money, neither in History nor in the MCP spend report. Give every amount that is not money or credits a `unit`. A currency takes precedence. |
| `unlimited` | Path that, when true, shows *unlimited*. |
| `starts`, `resets` | Paths of the start and reset time: ISO text, Unix seconds or milliseconds. With both, AI Meter knows the length of the window: it uses it for the forecast, the reset notification and the tip before a reset (`short` values `5h`, `7d`, `month` and `1d` also tell it the length). |
| `period` | `day`, `week` (from Monday) or `month` in UTC: the window's start and reset, for counters whose answer has no reset field. |
| `when`, `unless` | Paths (one or a list): the row is shown only if all `when` are true and no `unless` is. |

### `notes`

`{ "text": "On-demand usage: {0} of {1}", "values": [{ "path": "...", "currency": "USD", "scale": 0.01 }], "when": "..." }`: one line per note. A value without a currency is a number (`decimals` sets the decimals).

## Checklist for a pull request

- The endpoint is documented by the service, or used by its official app, and returns only the user's own usage.
- The definition works with the raw answer saved in `%APPDATA%\AIMeter\<id>-usage-raw.json`.
- Keep secrets out of the definition and sample responses. List sensitive top-level fields in `private` and check the saved files for each request. Add the service to the network list in the README's privacy policy.
- A provider written in C# that runs a command-line tool, or makes any other call that can take seconds, does it through `BackgroundRead` (`src/BackgroundRead.cs`), as `src/ProviderModal.cs` does, never inline in `Collect`: cards are collected one after another, and a slow or hung service must not hold up the others. Its card keeps the last reading until the new one is ready, and sets `Refreshing` from `BackgroundRead.Busy` so that a refresh asked for through MCP waits for the read. A refresh asked for while a read is running joins that read rather than starting another. `Probe.Run` ends the program, and every process it started, when its time runs out.
- If the service ships a CLI or app that keeps local session files, a session reader goes with the definition: extend `src/CodingAgents.cs` for a terminal coding agent, or read them in the provider's own C# file as Claude, Codex and Grok do, and name the agent in the README's *Coding agents* paragraph so its active sessions appear on the card. A pure API service with no local client has nothing to detect.
