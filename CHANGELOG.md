# changelog

## unreleased - Google Cloud credits

- API & credits can show a dated Google Cloud Billing CSV balance with amounts
  grouped by expiration date. Replace the export to update spending.

## unreleased - Subscription summaries

- Weekly account bars show the plan name in place of “Weekly”. Model-only limits keep their labels.
- Fleet now reads Claude Code's all-model weekly usage when the line includes week progress such as `day 2 of 7`, keeping Fable separate.

## unreleased - Venice credits

- A **Venice** row in API & credits shows prepaid USD left, plus DIEM and
  bundled credits when available. Fleet estimates today's and this month's USD
  spend from balance drops it sees after setup and treats increases as top-ups.
- The USD balance turns red below $1 and Fleet notifies once until it recovers.
  Fleet reads the key from `VENICE_API_KEY` or a key file. The row shows
  **Waiting for key** or **Key rejected** when it can't read the balance.

## unreleased - ElevenLabs characters

- An **ElevenLabs** card shows the characters used this billing period against
  the plan's limit (rollover included), the percentage and the reset date, from
  `/v1/user/subscription`. One total for the account, whichever project spoke.
  The key comes from `ELEVENLABS_API_KEY` or Credential Manager
  (`Fleet/api/elevenlabs-verity`) and never leaves the request.

## unreleased - Gemini weekly limit while Antigravity is closed

- Antigravity's Gemini weekly limit now shows while the app is closed, not only
  the 5-hour limit. Google sends the Gemini group only to the app's own "hub"
  client, so Fleet now asks the way Antigravity's language server does.
- Antigravity's bar is its Gemini weekly limit, like every other account's;
  the 5-hour limit is in the open section, and warns when it nearly runs out.

## unreleased - Claude's reset credits

- Claude's granted resets now show up, the way Claude Code's usage menu lists
  them: "1 weekly · 1 Fable · usable now" on the Claude row, and each reset by
  kind (Weekly reset, Fable reset, 5-hour reset, Full reset) with its expiry in
  Resets and the open section. Claude lists them only to Claude Code itself, so
  Fleet now asks for usage with Claude Code's user agent and installed version;
  it used to get "No resets available · surface".

## unreleased - RunPod GPU spend

- A **RunPod** row in API & credits shows the credit left, what the account
  burns per hour right now, and today's and this month's spend. While a GPU
  pod runs, the row turns red with the GPU, how long it has run and its cost
  per hour, and moves to the top of the card and the tray tooltip. Opened, it
  lists every pod and when the credit runs out at this rate.
- The balance turns red below $5 or 6 hours of burn. Fleet notifies once when
  it gets low, and once when a pod has run for 2 hours.
- The key is read from `RUNPOD_API_KEY` or a key file and never stored or
  logged. A missing key file reads **Waiting for key**; a refused key reads
  **Key rejected**.

## unreleased - OpenAI API credits at a glance

- The OpenAI API credits included with ChatGPT Pro now have their own compact
  **OpenAI API** row beside Claude API, instead of sitting inside Codex's
  open section. With an admin key it reads like an account: a meter of what
  is left, the exact time the credits renew and a countdown, and a warning if
  the spend is on course to use them up before then. Opened, it adds what has
  been used since the cycle began and today's (UTC) spend. Without a key the
  row says to add one. Alerts name it "OpenAI API credits".

## unreleased - important first, and a quicker open

- The flyout now puts what matters first. Every account is one compact row:
  the limit that stops it first as a meter with how much is left or used (since
  the Gemini weekly entry above: the weekly limit wherever there is one), the
  exact local time it resets and a live countdown. A used-up account reads
  **Limit reached** in red. A second line appears only when something needs
  attention: a model's own limit used up, a limit on course to run out (with
  the clock time it runs out at this pace), a reset token Codex would accept
  now, or a reading that is old. **Resets** follows, in time order with the
  reset tokens, then one card for what your tokens came to at API prices and
  the money accounts (OpenRouter credit, Claude API spend). On a 1080p screen
  the flyout is about 800 px tall instead of filling it.
- Click an account for the whole deal: every limit with how it is pacing and
  when it resets, its reset tokens and API credits, then the plan, the last
  day's activity and the spend sheet. The recent rate of each limit moved into
  the pace column's tooltip. **API value** opens the Dashboard.
- Opening is quicker. When the pointer reaches the tray icon, Fleet draws the
  flyout once where nobody sees it, so the first open after a long idle no
  longer stalls a frame for a tenth of a second or more. The flyout shows its
  first frame before it takes keyboard focus, and the files an open writes no
  longer touch the window's own thread. `panel-perf.log` now also records the
  time from the click (`input_ms`), the warm-up (`warmed_ms`), and the move and
  focus steps.

## unreleased - resets, reset tokens and ChatGPT API credits

- **Resets** lists every limit window across accounts, soonest first, each
  with its exact local time ("Fri 8:00 AM") and a countdown that ticks while
  the flyout is open (with seconds in the last hour). Used-up limits are marked
  in red. Reset-token expiries and API-credit renewals are listed the same way.
  Closed, it shows the reset tokens and the next resets; click it for the rest.
  The Dashboard lists them all and shows the time and a countdown for every
  limit.
- **Reset tokens**, the free usage-limit resets Codex and Claude grant, are
  shown one by one. A pinned line in **Resets** gives each account's count and
  when the next one expires, or "usable now" when Codex would accept one; each
  token's expiry is its own line in the list, so two tokens no longer read as
  expiring on the first one's date. The provider row is now called **Reset
  tokens**, its open section lists every token's exact expiry with a
  countdown, and a used-up limit says "reset token usable now" when Codex could
  clear it. Fleet only reads them; redeem one in Codex (`/usage`) or Claude Code.
- Hovering any countdown shows the exact reset time. Clock times round to the
  nearest minute, so a reset reported as 7:59:59.5 reads 8:00 AM. The open
  section's limits table now says Left or Used to match the setting.
- ChatGPT Pro's monthly OpenAI API credits appear on the Codex card as **API
  credits**: the $100 tier's grant, renewing at the end of the ChatGPT billing
  cycle (read with Codex's sign-in from ChatGPT's own account check). OpenAI
  has no balance endpoint; with an admin key for the linked API organization,
  saved under **Settings → ChatGPT API credits** or set as `OPENAI_ADMIN_KEY`,
  Fleet adds up that organization's spend this cycle from OpenAI's Costs API
  and shows an estimate of what is left, in dollars. **Open billing** opens
  OpenAI Platform billing for the exact balance.

## unreleased - usage-limit resets

- A second Claude sign-in now gets its own card. T3 Code runs extra Claude
  accounts as Claude Agent instances with their own config folder; Fleet reads
  each one's login, named after the instance ("Claude OXO"), with its own
  cache and backoff. One signed in to the same account as `~/.claude` is not
  shown twice. Claude plans now name the Max size ("Max 20x", "Max 5x") so
  two Max accounts can be told apart.
- Codex and Claude now show a **Resets** row when a free usage-limit reset is
  waiting, with how many and when the soonest one expires ("1 available ·
  until Dec 1"). It sits under the provider's meters without opening the
  section. Codex reports the count in every usage reply; the expiry is read
  from its reset-credit list at most every 15 minutes, only while resets
  exist. Claude's resets come from the block its usage endpoint adds when
  asked with `cedar_ember=1`, the same request Claude Code's own usage menu
  makes. Fleet only reads them; redeem a reset in Codex or Claude Code.
- Fixed both Claude API rows showing "Http 400" on the first UTC day of every
  month. Anthropic's cost report holds only finished UTC days and rejects a
  range that starts today, so on the 1st Fleet now asks from yesterday and
  leaves that day out of the month's total.

## unreleased - backup API organization

- added separate main and backup Claude API credentials and spending rows in
  the existing popup. Keys stay in Windows Credential Manager, with separate
  cache identities for each account.
- kept ordinary inference-key connection checks separate from admin-key cost
  reports. Fleet monitors the accounts; it does not route bot inference or
  combine their credit balances.

## unreleased - panel efficiency

- preserved the installed popup's layout, fonts, themes, controls and navigation.
- kept controls intact on timestamp-only refreshes and reused frozen brushes.
- replaced frequent file checks with debounced notifications and a recovery timer.
- paced live-glass handoff to its 60 Hz capture rate while retaining display-rate
  entrance and exit motion; stopped capture workers before reopening.
- bounded panel error logs and closed window-owned timers and capture resources.
- added reproducible, isolated memory, refresh and navigation checks; see
  [performance checks](docs/performance.md). collectors and account behavior are
  unchanged.

## 0.4.1 - 2026-10-26

- changed **Dashboard** to switch pages inside the existing tray popup. removed
  the separate desktop window and its taskbar entry.
- kept Back, Refresh and Settings visible while the dashboard scrolls. page
  navigation resets scroll; fresh data preserves the current dashboard position.
- fitted the summary, charts and token tables to the popup's existing width,
  using the same acrylic, typography and controls as the main usage page.
- kept expanded local history, full reported limits, coverage notes and privacy
  behavior from 0.4.0. stale launch requests no longer reopen the popup later.

## 0.4.0 - 2026-10-26

- added a **Dashboard** button to the native flyout and tray menu. it opens one
  resizable desktop window with provider quota meters, reset times, API account
  spending and clear cached/unavailable states.
- expanded local Claude Code/Codex history with 24-hour and 14-day activity,
  input/output/cache token breakdowns, and up to 20 models and projects from the
  last 7 days. local history remains available while a client is signed out.
- added coverage notes for pending logs, skipped compressed Codex archives,
  estimated model prices and messages without a known price.
- kept the existing Windows typography, theme and control styles. the dashboard
  stays open on focus changes, preserves scroll position during updates, and
  returns to one column in a narrower window.
- the dashboard reads the tray's normalized local model; it adds no network
  collector, credentials or telemetry. API billing remains separate from local
  API-price estimates and subscription limits.

## 0.3.0 - 2026-10-25

- added Claude API setup to the native flyout, with hidden key entry and Windows
  Credential Manager storage. existing environment variables retain precedence.
- regular Claude keys get a free connection check. organization billing keys
  show today's and calendar-month spending in UTC, with decimal-cent conversion,
  complete pagination and real zero-spend readings.
- included Max/Team credits remain separate from subscription limits and local
  API-price estimates. **Open billing** opens the Console balance and expiry;
  no remaining promotional balance is invented from calendar-month spend.
- rebuilt the flyout as a native WPF usage dashboard with slim quota meters,
  acrylic, provider details, reset times and explicit cached-reading states.
- added local Claude Code/Codex token history at API list prices, activity,
  burn rate, cache share and per-model/project details. these are estimates,
  not subscription charges; compressed Codex archives are not yet indexed.
- added tray styles, provider visibility, alerts and settings. kept balance-only
  providers readable in the flyout instead of cycling them through the tray.
- improved tray recovery, panel lifetime, credential renewal through the clients
  themselves, and Antigravity's provider-supplied quota groups.
- prevented rejected keys, replacement keys and old UTC days from reusing
  misleading billing readings; paced failed requests and honored Retry-After.
- added the authenticated local loopback usage bridge for T3 Code. API admin keys
  are not exposed through that bridge.
- bundled the native panel and linked documentation in portable/installable
  packages. CI now builds the native panel; release builds include checksums and
  create drafts for verification before publication.
- the installer's start-at-sign-in option now defaults to enabled; it can be
  unchecked during setup. no separate recovery watchdog is installed.

## 0.2.0 - 2026-08-07

- Rebuilt the flyout around spacious provider cards, full-width quota meters,
  clearer reset metadata, and a calmer blue/amber/coral pressure scale.
- Collapsed repeated zero-use quota windows behind an accessible disclosure and
  gave Antigravity's Gemini and Claude windows distinct labels.
- Replaced tiny tray rings with full-bleed provider tiles and a four-pixel bottom
  usage meter that remains legible at Windows' 16-pixel notification size.
- Kept balance-only providers out of the tray cycle; OpenRouter now prefers the
  account credit balance and falls back to regular-key budget and spend.
- Cleaned up Codex's optional Spark and credit rows, and reduced repeated Grok
  authentication pressure with a short successful-reading cache.
- Made API keys written with `setx` discoverable without restarting Fleet.
- Hardened the solid-window fallback for systems where acrylic is unavailable.
- Bundled the provider identification artwork and its third-party notice in both
  portable and installed releases.

## 0.1.1 - 2026-07-31

- Refreshed expired Antigravity quota tokens from local installation metadata
  while the Antigravity app is closed.

## 0.1.0

First public release.

- Tray icon and compact WPF flyout for Windows 11, showing one row per quota
  window with live/cached freshness, usage bars and reset times.
- Local clients: Claude Code, Codex, Grok, Antigravity, read from the credential
  state already on the machine.
- Antigravity closed-app refresh: expired access tokens can be renewed from local
  OAuth state without opening the IDE; Fleet does not bundle or persist vendor
  OAuth client metadata.
- Public API-key providers with free usage endpoints: OpenRouter, DeepSeek, Kimi
  (Moonshot), MiniMax, Z.AI, LiteLLM, plus organisation cost for OpenAI and
  Anthropic admin keys. A provider switches on when its variable exists.
- Opt-in rate-limit probes for OpenAI, Anthropic, Groq, Mistral, Together,
  Fireworks, Cerebras, DeepInfra, Nebius, xAI and Perplexity, which publish no
  free usage endpoint. Off by default because a probe spends a token.
- Custom entries: any HTTPS JSON endpoint mapped to metrics with dotted paths,
  configured in `providers.json`. Keys stay in environment variables.
- `fleet.py --providers` lists every provider, its variable, and its state.
- One-click Windows delivery: per-user Inno Setup installer with an optional
  startup entry, plus a portable ZIP, both built and published by the release
  workflow on a `v*` tag.
