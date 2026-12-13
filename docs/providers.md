# providers

Fleet shows two kinds of provider:

- **local clients** — Claude Code, Codex, Grok, Antigravity. Detected automatically
  from the CLI/app state already on the machine. Nothing to configure.
  Codex and Claude also show a **Reset tokens** row while free usage-limit
  resets are waiting: how many, and when the next one expires. Redeem one in
  Codex (`/usage`) or Claude Code; Fleet only reads them. The monthly OpenAI
  **API credits** a ChatGPT plan includes get an **OpenAI API** row of their own
  ([below](#chatgpt-api-credits)), read with Codex's sign-in.
  **Resets** at the top of the flyout pins each account's reset tokens, then
  lists every limit window across accounts, soonest first, with the exact
  local time and a live countdown; each token's expiry and the API-credit
  renewal are listed the same way.
  Another Claude account set up in T3 Code (a Claude Agent instance with its
  own home folder) shows as its own card, under the instance's name.
- **public API keys** — an environment variable, or a key saved through Settings
  or Windows Credential Manager. Each adds its own row to the flyout.

Anything Fleet does not ship can be added as a **custom entry**, which uses the
same engine: one HTTPS GET, and dotted paths that pick the numbers out of the
response.

## quick start

the native **Dashboard** button selects a detail page in the existing flyout.
it keeps cached and unavailable states visible and expands every reported limit,
including rows condensed in the tray flyout. local activity charts, model/project
breakdowns and token counts come only from Claude Code and Codex logs; they are
API-price estimates. organization spending and promotional credits remain separate.

Set the variable for a provider you use, then choose **Refresh now** in Fleet:

```powershell
setx OPENROUTER_API_KEY "sk-or-..."
```

Check what Fleet sees:

```powershell
.\.venv\Scripts\python.exe fleet.py --providers
```

Keys come from environment variables or the Windows Credential Manager entries
listed below. Fleet never puts keys in JSON, caches or logs. Config holds
variable *names*. Environment variables take precedence over saved keys.

### Claude API accounts

**Open billing** in Settings works without saving a key. Use it to check the
included Max/Team credit balance directly in Console.

Open **Settings → Claude API**, choose **Connect** beside **API key** or **Admin
key**, paste the key into the hidden field, and choose **Save key**. **Change**
replaces a saved key; **Remove** removes only Fleet's saved credential. The key
stays in the current Windows user's Credential Manager (`Fleet/api/anthropic`
or `Fleet/api/anthropic-admin`). Fleet refreshes after saving or removing it.

For a second organization, use **Backup API key** and **Backup admin key** on
the same Settings page. These use separate Windows Credential Manager entries,
`Fleet/api/anthropic-backup` and `Fleet/api/anthropic-backup-admin`, and appear
as **Claude API backup** alongside the main account. Their environment-variable
equivalents are `ANTHROPIC_BACKUP_API_KEY` and `ANTHROPIC_BACKUP_ADMIN_KEY`.
Each organization needs its own admin key for its own spending report. Saving
a backup key in Fleet only enables monitoring; application inference failover
must be configured in the application that makes the requests. Credits remain
separate at Anthropic and are not merged by Fleet.
Fleet shows spending, not either organization's remaining included-credit
balance. **Open billing** opens the Console's currently selected organization;
switch organizations there to view the backup balance and expiry.

- A regular key uses a free `GET /v1/models` connection check. **Open billing**
  opens the Claude Console to view prepaid credits. No inference request is sent.
- An organization billing credential shows month-to-date and today's spend, in
  UTC days, for the whole organization. Amounts are converted from decimal cents
  and summed across the complete paginated report. Empty reports show $0.00.
- [Anthropic's cost API](https://platform.claude.com/docs/en/manage-claude/usage-cost-api)
  reports spend, not prepaid credit balance, and excludes Priority Tier costs.
  Reports usually lag by five minutes and can take longer. Fleet polls every five
  minutes, or when you choose **Refresh now**. Individual accounts without Admin
  API access cannot use organization reports.
- The supported billing credential is an admin key, or another credential with
  organization billing access. A workspace inference key cannot read reports.
- These figures do not enter the local **Cost at API prices** band and do not
  replace the Claude Code subscription quota. Fleet does not invent a remaining
  credit balance or infer a budget from spending.
- [Monthly credits included with Max and Team](https://platform.claude.com/docs/en/about-claude/api-credits-for-subscribers)
  appear under **Promotional credits** in Console billing, with their balance and
  expiry. They renew on your plan's billing date, expire without rollover, and
  are shared across keys in the linked organization. They are separate from both
  Claude Code limits and the calendar-month spend report. Fleet does not subtract
  calendar-month spending from a plan's allowance to claim a remaining balance.

Existing `ANTHROPIC_API_KEY` and `ANTHROPIC_ADMIN_KEY` environment variables also
work. If both are present, Fleet shows the admin billing report instead of a
duplicate regular-key connection row. An explicitly enabled paid probe remains
separate and opt-in.

### ChatGPT API credits

ChatGPT Pro and Business include monthly
[OpenAI API credits](https://developers.openai.com/api/docs/guides/chatgpt-api-credits)
for the API organization you link from ChatGPT or API Platform billing. They
expire at the end of each ChatGPT billing cycle without rollover, are spent
before purchased credits, and do not raise ChatGPT or Codex usage limits.

- An **OpenAI API** row beside the other API accounts shows the credits, only
  for plans Fleet can match to OpenAI's table. So far that is the $100 Pro tier
  (ChatGPT reports it as `prolite`): $100 a month. Other tiers stay hidden
  until verified. With an admin key the row is a meter of what is left, with
  the exact renewal time, a countdown and a warning when the spend would use
  the credits up before they renew; opened, it shows the amount used since the
  cycle began and today's (UTC) bucket of the cost report.
- The renewal is the end of the ChatGPT billing cycle, read with Codex's
  existing sign-in from the same account check the ChatGPT web app makes, at
  most every six hours. It appears in **Resets** with the limits.
- OpenAI has no endpoint for the remaining balance. With an admin key for the
  linked API organization, Fleet adds up that organization's spend since the
  cycle began from the documented Costs API (`GET /v1/organization/costs`, at
  most every 15 minutes) and shows what is left of the grant. This is an
  estimate: a prorated first month, other credit grants, or daily cost buckets
  that do not line up with the cycle's start can make it differ from OpenAI
  billing. Without an admin key the row shows the grant and its renewal only.
- Save the key in **Settings → ChatGPT API credits** (Windows Credential
  Manager, `Fleet/api/openai-admin`) or set `OPENAI_ADMIN_KEY`. A saved key
  feeds only this row; the environment variable also turns on the separate
  **OpenAI org** cost row, as before.
- **Open billing** opens OpenAI Platform billing, the only place with the exact
  balance. Fleet only reads; it never claims, links or spends the credits.

### Vast.ai GPU instances

Fleet reads [the current user](https://docs.vast.ai/api-reference/accounts/show-user)
for available credit and the [v1 instance list](https://docs.vast.ai/api-reference/instances/show-instances)
for the running count and combined hourly price. Running spend is an estimate
based on the listed instance rates. Stopped storage and separate charges are
outside that estimate. The key needs access to both endpoints.

Set `VAST_API_KEY` with `setx VAST_API_KEY "your-key"`, then choose **Refresh now**
from Fleet's tray menu. Alternatively, open **Credential Manager → Windows
Credentials → Add a generic credential**. Use `Fleet/api/vast` as the address,
`Fleet` as the username, and the key as the password. Fleet has no Settings
field for this key.

The row shows credit left, followed by the running instance count and the
estimated hourly spend (`N running · $X/h`).

### Venice API credits

Fleet reads USD, DIEM, and bundled credits from
[Rate Limits and Balances](https://docs.venice.ai/api-reference/endpoint/api_keys/rate_limits).
The daily and monthly USD spend figures estimate usage from observed balance
drops.

Set `VENICE_API_KEY` with `setx VENICE_API_KEY "your-key"`, or set
`VENICE_API_KEY_FILE` to the path of a text file with the key on its first line.
Then choose **Refresh now** from Fleet's tray menu. Alternatively, open
**Credential Manager → Windows Credentials → Add a generic credential**. Use
`Fleet/api/venice` as the address, `Fleet` as the username, and the key as the
password. Fleet has no Settings field for this key.

The row shows USD left, estimated spend today and this month, and any remaining
DIEM and bundled credits. The USD balance turns red below $1.

### RunPod GPU pods

RunPod bills a GPU pod by the second while it runs, so Fleet shows it as money
leaving now rather than as a limit. The **RunPod** row in API & credits reads
one GraphQL request a minute (`https://api.runpod.io/graphql`):

- the credit balance (`clientBalance`) and the current burn per hour
  (`currentSpendPerHr`), and how long the credit lasts at that rate;
- every pod with its GPU, price per hour and status. While a pod runs, the row
  turns red with the GPU's name and how long it has run, and leads the money
  card and the tray tooltip;
- this month's and today's spend (UTC days) from the daily billing summary,
  read every ten minutes. If that read fails, the rest still shows. A day
  RunPod has not billed yet is left out rather than shown as $0.

The balance turns red below $5, or below 6 hours at the current burn. Fleet
notifies once when the balance gets low and once when a pod has run for 2 hours,
the pod a forgotten stop leaves running. **Open pods** opens the RunPod console.

The key comes from `RUNPOD_API_KEY`, or from a one-line key file named by
`RUNPOD_API_KEY_FILE`; without either, Fleet looks for the file at `KEY_FILE` in
`runpod.py`. Fleet only reads the file and never
copies, logs or shows the key. Without a key file the row reads **Waiting for
key**, and a key RunPod refuses reads **Key rejected**. Neither falls back to an
old reading; a network failure shows the last reading for up to an hour.

### ElevenLabs characters

ElevenLabs bills text-to-speech by the character against a monthly allowance.
The **ElevenLabs** card reads `https://api.elevenlabs.io/v1/user/subscription`
every five minutes and shows `character_count` against `character_limit` (which
includes rollover) as a monthly limit with the reset date
(`next_character_count_reset_unix`), the character count, and the plan
(`tier`). Every project using the key adds to the same account total.

The key comes from `ELEVENLABS_API_KEY` (process or user environment), else the
Credential Manager entry `Fleet/api/elevenlabs-verity`. It needs the `user_read`
permission: a scoped key without it reads **Key lacks user_read**, a refused key
**Key rejected**. A network failure shows the last reading for up to a day.

### Antigravity when closed

Fleet first asks a running Antigravity language server for quota. When the app is
closed, Fleet reads the existing local OAuth state and calls Google's Code Assist
quota service directly, identifying itself the way the app's language server
does (`antigravity/hub/<installed version>`); Google includes the Gemini group,
with its weekly and 5-hour limits, only for that client. If the access token has expired, Fleet discovers OAuth
client metadata from an installed Antigravity executable, refreshes the token
through Google's token endpoint, and keeps only the refreshed access token in
Fleet's cache. Client metadata is not copied into the repository or persisted by
Fleet. If Antigravity is not installed, its refresh metadata is unavailable, or
Google revokes the refresh token, Fleet shows the last cached reading and explains
that reconnecting Antigravity is required.

## built in

Free usage endpoints — enabled as soon as the variable exists:

| id | variable | shows |
| --- | --- | --- |
| `openrouter` | `OPENROUTER_API_KEY` | account credit balance with a management key; key budget/spend fallback with a regular key |
| `deepseek` | `DEEPSEEK_API_KEY` | account balance |
| `moonshot` | `MOONSHOT_API_KEY` or `KIMI_API_KEY` | available balance |
| `minimax` | `MINIMAX_API_KEY` | coding-plan prompts used, window reset |
| `zai` | `ZAI_API_KEY`, `ZHIPUAI_API_KEY` or `GLM_API_KEY` | token quota and call quota |
| `litellm` | `LITELLM_API_KEY` + `LITELLM_BASE_URL` | key spend against its budget |
| `openai-admin` | `OPENAI_ADMIN_KEY` | organization cost, last 24h |
| `anthropic` | `ANTHROPIC_API_KEY` or saved key | free connection check and console billing link |
| `anthropic-admin` | `ANTHROPIC_ADMIN_KEY` or saved key | organization spend this month and today (UTC) |
| `elevenlabs` | `ELEVENLABS_API_KEY` or saved `Fleet/api/elevenlabs-verity` | characters used this period, limit, reset date |
| `runpod` | `RUNPOD_API_KEY` or a key file (see RunPod GPU pods) | credit, burn per hour, running pods, spend this month and today |
| `vast` | `VAST_API_KEY` or Credential Manager `Fleet/api/vast` | credit, running instance count, estimated hourly running spend |
| `venice` | `VENICE_API_KEY`, `VENICE_API_KEY_FILE`, or Credential Manager `Fleet/api/venice` | USD, DIEM, bundled credits, estimated USD spend |

Admin entries need organization billing access; workspace inference keys cannot
read billing reports. Use the Admin key field for Claude billing credentials.

`zai` uses a console endpoint that is not in Z.AI's public API reference. It can
change without notice; Fleet falls back to the last cached reading when it does.

## rate-limit probes (opt-in, costs a token)

The remaining providers publish no free usage endpoint. The only way to see their
quota is to send a real request and read the rate-limit headers on the response.
Fleet will not do that unless asked, because it spends money on your account and
shows up in that provider's logs.

Providers: `openai`, `anthropic`, `groq`, `mistral`, `together`, `fireworks`,
`cerebras`, `deepinfra`, `nebius`, `xai`, `perplexity`
(variables `OPENAI_API_KEY`, `ANTHROPIC_API_KEY`, `GROQ_API_KEY`, and so on).

Enable one in `providers.json`:

```json
{
  "providers": {
    "groq": { "probe": true },
    "openai": { "probe": true, "model": "gpt-4o-mini" }
  }
}
```

Each poll sends one `max_tokens: 1` request — a fraction of a cent at current
prices. Automatic polling is paced per provider; Claude API checks use five minutes.
`model` overrides the model
Fleet asks for; use it when the default has been retired on your account.

## config file

| build | location |
| --- | --- |
| installer or portable | `%LOCALAPPDATA%\Fleet\providers.json` |
| source checkout | `providers.json` next to `fleet.py` |

The file is optional. A syntax error disables the file and leaves local providers
working; `fleet.py --providers` prints the reason.

```json
{
  "providers": {
    "openrouter": { "enabled": false },
    "deepseek": { "env": "WORK_DEEPSEEK_KEY" },
    "groq": { "probe": true }
  },
  "custom": []
}
```

- `enabled: false` hides a provider whose variable is set.
- `env` points a provider at a different variable name.
- `probe: true` opts into a paid rate-limit probe.
- `base_url` overrides the endpoint host for self-hosted deployments.

## custom entries

A custom entry is one GET request plus a mapping. Example — an OpenAI-compatible
gateway that reports spend at `/usage`:

```json
{
  "custom": [
    {
      "id": "gateway",
      "label": "Gateway",
      "url": "https://gateway.example.com/usage",
      "env": "GATEWAY_API_KEY",
      "auth": "bearer",
      "metrics": [
        { "label": "Budget", "kind": "pct", "used": "spend.month", "limit": "budget.month",
          "resets": "budget.renews_at" },
        { "label": "Balance", "kind": "money", "value": "credits.remaining",
          "currency_literal": "USD" }
      ]
    }
  ]
}
```

Entry fields:

| field | meaning |
| --- | --- |
| `id` | stable identifier, used for the cache file |
| `label` | name shown in the flyout (keep it short) |
| `url` | full HTTPS URL, requested with GET |
| `env` | variable holding the key; omit with `"auth": "none"` |
| `auth` | `bearer` (default), `x-api-key`, or `none` |
| `headers` | extra static headers, e.g. an API version |
| `plan` | path to a plan/tier string shown next to the name |
| `metrics` | one or more mappings, below |
| `allow_http_loopback` | allow `http://127.0.0.1:…` for a proxy you run yourself |

Metric kinds:

```json
{ "label": "Usage",   "kind": "pct",   "pct": "quota.used_percent", "resets": "quota.reset_at" }
{ "label": "Budget",  "kind": "pct",   "used": "spend", "limit": "budget" }
{ "label": "Left",    "kind": "pct",   "remaining": "quota.left", "limit": "quota.total" }
{ "label": "Prompts", "kind": "count", "used": "calls.used", "limit": "calls.total" }
{ "label": "Balance", "kind": "money", "value": "credits", "currency": "currency" }
```

- `pct` values are clamped to 0–100. Add `"pct_scale": 100` for a 0–1 fraction,
  or `"pct_is_remaining": true` when the number counts down instead of up.
- `money` takes `currency` (a path) or `currency_literal` (a fixed code).
- `resets` accepts RFC 3339 strings or epoch seconds/milliseconds.
- A mapping that finds nothing is dropped rather than displayed as zero.

Path syntax is deliberately small:

| form | meaning |
| --- | --- |
| `a.b.c` | nested objects |
| `items[0].value` | list index |
| `data[type=TOKENS_LIMIT].percentage` | first list item whose `type` equals `TOKENS_LIMIT` |

## what Fleet refuses to do

- Send a key anywhere except the URL you configured for it.
- Call a custom entry over plain HTTP, unless it is loopback and the entry sets
  `allow_http_loopback`.
- Read a response larger than 1 MB, or follow a usage endpoint that returns
  something other than JSON.
- Print a key, an `Authorization` header, or a response body — `--debug` prints
  status codes and exception types only.

## what is not supported

- **Google Gemini API keys**: no usage or quota endpoint, and no rate-limit
  headers to read. Antigravity covers Google usage on a local install.
- **Console-only dashboards** (Groq, Mistral, Grok web): their usage pages need a
  browser session cookie rather than an API key. Fleet does not scrape logged-in
  sessions.
