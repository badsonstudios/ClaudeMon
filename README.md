# ClaudeMon

[![CI](https://github.com/badsonstudios/ClaudeMon/actions/workflows/ci.yml/badge.svg)](https://github.com/badsonstudios/ClaudeMon/actions/workflows/ci.yml)

A Windows system tray application that monitors your Claude AI usage for Claude Max subscribers. It polls the Anthropic API for 5-hour and 7-day rate limit utilization, displays usage as a color-coded tray icon, and sends desktop notifications when approaching limits.

![System Tray](images/system_tray.png)

The usage percentage can also be shown directly on the taskbar:

![Taskbar usage display](images/taskbar.png)

## Features

- **Real-time usage tracking** - Monitors both 5-hour and 7-day usage windows
- **All quota buckets, including per-model weekly caps** - The usage flyout shows one bar for **every** limit the API reports, not just the classic two: Max plans carry a separate weekly cap per model (e.g. "Weekly (Fable)") that can run out **before** the overall weekly, and ClaudeMon now surfaces it with its own percentage, reset countdown, and bar. New bucket types Anthropic adds in the future render automatically with a sensible generic label. The API's own severity judgment tints the bars — a limit flagged *critical* shows red, *warning* at least orange — and also escalates that bucket's alert (severity only ever raises urgency; the tray icon is unchanged). The tray tooltip adds a compact line for the tightest per-model weekly (e.g. `Fable wk: 84% (2d 3h)`)
- **Color-coded tray icon** - Green, yellow, orange, or red based on current utilization
- **Taskbar usage display** - Optional always-visible readout on the taskbar, color-coded to match the tray icon (on by default; toggle in Settings). Choose between two **styles**: the stacked **Numbers** or a compact **Bar + time tick** that shows usage against where "now" sits in the reset window (so you can see at a glance whether you're burning faster than the clock), with a selectable bar width. Compose what it shows with four toggles — **session (5-hour) usage**, **weekly (7-day) usage**, an estimated **time to limit** (e.g. `~1h 23m` at your current burn rate), and a live **time-left-to-reset countdown** (e.g. `1h 23m`, Numbers style; shows `idle` when the 5-hour window has ended and no new one has started). **Middle-click** (or **Ctrl+left-click**) the readout to cycle which of those four it shows without opening Settings — the readout flashes the metric's name, and the choice sticks. An optional **% sign** setting renders the percentages as `42% · 17%` instead of the compact default `42 · 17`. Optionally shows on **every** monitor's taskbar (opt-in, when Windows is set to show the taskbar on all displays), and follows monitors as they're connected or disconnected. A position setting lets you fine-tune the spacing from the clock on secondary monitors. While no usage reading is available yet (just launched, or the API is rate limited before anything was fetched) the readout shows a waiting "…" under the "Claude" label instead of nothing, and switches to real numbers on the next successful poll. As a limit gets dangerous the readout escalates so it can't be missed: **light smoke** at yellow, **thick black smoke** at orange, **fire** (with a crackling sound) at red, and a one-shot **nuclear explosion** (with sound) at 100%. Effects wait until a limit is at least 20% used, so a fast start to a window doesn't set them off. Click the readout to dismiss what's showing until that limit resets — a worse step still appears. Animations and sound are switchable separately in Settings; both on by default.
- **Pace-aware alerts** - Rather than a fixed percentage, the main warning fires when your usage relative to how far through the reset window you are means you're **on track to run out before it resets** — early enough to slow down. A separate **near-the-limit backstop** still fires a critical "almost out" alert near the cap regardless of pace. The **weekly warning** covers *every* weekly bucket — the overall 7-day cap and each per-model cap (e.g. `Fable weekly usage at 84% — resets 2d 3h`), which can run out first — each tracked independently so one alert never masks another, escalating to critical near the cap or when Anthropic itself flags that bucket critical. The pace sensitivity (Early / Balanced / Late) is configurable. When you're deliberately burning quota, **Snooze notifications** in the tray menu quiets the alerts for 30 minutes / 1 hour / 3 hours / until the next 5-hour reset — the tray and taskbar readouts keep updating, the menu shows the remaining snooze time with a **Resume alerts** item, the snooze survives a restart, and an alert whose condition still holds when the snooze ends fires then instead of being lost.
- **Anthropic service status** - Answers "is it me, or is it down?" where you already look. When Anthropic's [status page](https://status.claude.com) reports anything other than operational, the flyout shows a single coloured line in the page's own wording — `⚠ Anthropic: Partial System Outage` — and clicking it opens the status page. A healthy service shows **nothing at all**, so the flyout is unchanged when everything is fine. An optional notification (off by default) announces an incident when it starts, and again only if it gets worse. The check rides along on the usage poll — no extra timer, and it pauses with everything else while the workstation is locked
- **Reset countdown** - Shows time remaining until rate limits reset
- **Smart polling while locked** - Pauses API polling (and the daily update check) while the workstation is locked, then refreshes immediately on unlock so the readout is fresh within seconds of returning — no wasted API calls overnight, no stale numbers when you sit back down
- **Usage trend sparkline** - The flyout draws a compact sparkline of recent 5-hour usage so you can see whether you're climbing fast or leveling off; history is recorded locally and survives restarts
- **Time-to-limit estimate** - When 5-hour usage is rising, the flyout projects how long until you hit 100% at the current rate (e.g. "~35m to limit"). When the projection lands **after** the window resets — you're burning, but not fast enough to run out — the taskbar readout's element says so as good news with a bare `safe` instead of a dash (in the flyout the pace forecast line already carries that news as "on pace · projected NN%"; where it has no window data to forecast from, its 5-hour line shows `safe (resets first)`). A plain "—" now only ever means there's no estimate to give: usage is flat/declining or there isn't enough recent history yet (e.g. right after a restart)
- **Implied window capacity (estimated)** - Anthropic never publishes how many tokens a 5-hour or weekly window actually holds, so ClaudeMon works it out empirically: it correlates how far the official percentages move against how many tokens your local transcripts burned in the same span, and once enough consistent evidence accumulates the flyout shows your estimated position in real tokens — `5-hour: ≈8.1M of ≈61M tokens (est.)` — beneath the official bars. Cache reads are weighted at a tenth of fresh tokens, capacity is reported in a specific model's tokens when your usage makes that meaningful (e.g. `≈310M claude-fable-5 tokens`), and usage from other devices or claude.ai (which moves the percentage with no local tokens) is recognized and excluded rather than folded into the estimate. The lines appear only when confidence is high enough — no estimate is shown rather than a wrong one — and everything is computed locally from the [correlated limit log](#correlated-limit-log)
- **Limit history & throttle-drift detection** - A **Limit history** tab in the Usage & costs window turns the forever-log into evidence: an **implied-capacity-over-time** chart (one series per limit kind, plan changes annotated, low-confidence windows drawn hollow), a **tokens & peak per window** view showing how fast recent windows filled, and a sortable **per-window table** (start/end, kind, peak %, tokens, top model, implied capacity, plan) that pages back through the entire log one month at a time. And the headline: if the implied capacity for your plan **drops materially below its own 30-day norm** — the goalposts moving — ClaudeMon tells you proactively with a **possible-throttling alert** (default: 20% below the norm, threshold configurable, once per drift episode; a plan change you made yourself is never mistaken for throttling). Opening the Limit history tab acknowledges the alert — the evidence is exactly what it shows
- **Local cost & burn-rate estimates** - The flyout shows what today's Claude Code usage would cost at API list prices — `Today: ~$4.20 · 1.8M tokens · ~$1.10/hr (est.)` — computed **entirely on your machine** from Claude Code's own transcript files, with cache reads/writes priced at their separate rates. The `$/hr` figure covers the last 30 minutes, so you can see what a heavy session is burning while it happens. These are estimates for insight, not billing — see [Local cost estimates](#local-cost-estimates-from-claude-code-logs) for the caveats
- **Flat-plan framing for Max/Pro subscribers** - On a flat monthly plan, dollars-per-hour is trivia — the meter that matters is your rate limits. Tell ClaudeMon your plan (or flip **Flyout usage line** in Settings) and the flyout reframes the same local data in limit terms: `Today: 8.1M tokens ≈ 13% of a 5-hour window`, a token burn rate with a projected `window full in ~1h 40m` at the current pace (shown only when the [implied-capacity estimate](#correlated-limit-log) is confident enough to stand behind), and the month's flat-fee counterweight — `This month: ~$312 of API usage`, optionally with `≈3.1× plan` if you enter what you pay per month. The month total reads through the [usage warehouse](#usage-warehouse-history-beyond-30-days), so it stays correct even where transcripts have been purged
- **Usage & costs breakdown window** - A tray-menu item opens per-model and per-project cost/token tables for Today / last 7 days / last 30 days — *where* the usage went, not just how much. Cache tokens are shown separately, dated model variants merge into one row, projects appear by their real folder path, and the whole breakdown exports to **CSV** for a spreadsheet. The window is resizable and maximisable — both tables grow to fill it, so a month of usage doesn't have to be read through a small viewport. Click any column header to sort by it (click again to reverse); each table sorts independently, on the real numbers rather than the abbreviated text, with the Total row pinned to the bottom — and the CSV export writes each table in the order you're looking at. Select a row to drill into it: pick a model and the project table becomes "Projects using claude-fable-5" (pick a project and the model table becomes "Models used in …"), so you can see *which* projects a model's spend came from — the drill-down follows the timeframe, sorts like the main tables, and its Total matches the row you selected; "Show all" (or selecting the Total row) returns to the full picture. Export while drilled and you get the drilled tables — what's on screen, not the breakdown behind it — with the scope named both in the file (a leading `drill-model` / `drill-project` row carrying the selected row's totals) and in the suggested file name, so a narrowed export can't be mistaken for the whole month later. A **Chart** tab plots cost per day over the same timeframe — steady spend and one expensive afternoon add up to the same total but look nothing alike — with dated and dollar axes, and hatched bars on days whose cost is a floor because an unpriced model contributed. Tables stays the default tab, so the window is as compact as it ever was. The window opens centred on the monitor holding whatever you were last working in — like the update window, and never on the mouse cursor's monitor — falling back to the primary monitor when the foreground window can't be identified
- **Budget alerts (estimated cost)** - Optional daily and weekly (Mon–Sun) dollar caps with graduated notifications at 50% / 80% / 95% of the cap. Each threshold alerts once per period (even across restarts), snoozed alerts defer rather than vanish, and the amounts are always labeled as estimates. ClaudeMon only notifies — it never blocks or throttles Claude Code
- **Stays signed in on its own** - When the on-disk access token goes stale (common if you only use the Claude Code VS Code extension), ClaudeMon refreshes it automatically using your saved refresh token, so it keeps showing usage instead of falsely reporting a sign-in problem
- **Sign-in-expired guidance** - When your Claude Code sign-in genuinely can't be refreshed, the tooltip, flyout, and About dialog show a clear "run Claude Code to refresh" message instead of stale usage numbers (the taskbar display shows a neutral "—"); normal display returns automatically after you re-authenticate
- **In-app updates** - Checks GitHub for newer releases (daily and on demand); a small in-app window offers **Get the update**, **Ignore**, or **Skip this version**, with a **View release notes** link so you can see what changed before deciding. **Get the update** downloads the installer in-app, verifies it (SHA-256), and installs it silently — no installer wizard, no SmartScreen popup — then relaunches on the new version. An optional **Install updates automatically** setting does the whole thing hands-free
- **Diagnostic logging** - Writes timestamped diagnostics (poll results, status changes, API/auth/network errors) to a per-day log file, keeping the last 7 days; a **View logs** tray-menu item opens the latest one. Token values are never written
- **Runs at startup** - Starts with Windows by default (the installer's startup option is pre-checked; you can opt out during setup or later in Settings)

## Installation

Download the latest installer from the [Releases](https://github.com/badsonstudios/ClaudeMon/releases/latest) page.

The installer will optionally configure ClaudeMon to start with Windows.

### Requirements

- Windows 10 or later
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
- An active [Claude Max](https://claude.ai) subscription with Claude Code configured

### Credentials

ClaudeMon reads your existing Claude Code OAuth token from `~/.claude/.credentials.json`. No additional setup is needed if you already use Claude Code. When that token expires, ClaudeMon refreshes it for you using the saved refresh token and writes the renewed token back to the same file (so the CLI and VS Code extension benefit too) — you only need to re-authenticate in Claude Code if the refresh token itself has expired.

### Logs

ClaudeMon writes diagnostics to a per-day file, `%LocalAppData%\ClaudeMon\logs\claudemon-YYYY-MM-DD.log`; files older than 7 days (including any logs from versions before daily files) are deleted automatically. Open the latest one any time from the tray menu via **View logs**. The log records poll results, status changes, and API/auth/network errors to help diagnose intermittent issues — **token values are never written**.

### Usage history

Recent usage samples are recorded to `%LocalAppData%\ClaudeMon\history.json` to power the flyout's trend sparkline. The file is a rolling window (pruned by age and count, so it never grows without bound) and survives restarts. It contains only utilization percentages and timestamps — no account or token data.

### Correlated limit log

ClaudeMon also keeps a long-term record that pairs the two halves of "how much do I actually get per window": each successful poll appends the API's utilization percentages *and* the local transcripts' token totals by model to `%LocalAppData%\ClaudeMon\limit-log\` (per-month `samples-*.jsonl` / `windows-*.jsonl` files plus a small `state.json`). When a 5-hour or weekly window ends, a one-line rollup is recorded — window start/end, peak and last percentage, tokens burned by model, and your configured plan, so a plan change is never mistaken for throttling. This log is **deliberately never pruned** (a few MB per month at most): it is the raw material for the empirical capacity estimates (the flyout's `≈N of ≈M tokens` lines, whose working state lives beside it in `capacity.json`), the **Limit history** tab in the Usage & costs window, and the throttle-drift detection (whose small state lives in `drift.json`).

**These features warm up — silence at first is by design.** History can only start when a version that records it first runs: the log begins at that moment and grows from there (it cannot reach back before it). Window records and the Limit history tab's table appear within hours (the first time a 5-hour window rolls over); the flyout's `≈N of ≈M tokens` readout needs roughly a **week** of consistent correlated data before its confidence gate opens; and the throttle-drift alert needs about five confident days of baseline **after that** before it could ever fire. ClaudeMon deliberately shows no estimate rather than an unreliable one, so a fresh install showing nothing in these places is correct, not broken. Windows the app wasn't running to observe fully are recorded flagged as incomplete rather than guessed at. Contents are limited to percentages, timestamps, token counts, model names, and the plan setting — no prompts, no account data, and nothing leaves your machine.

### Anthropic service status

Alongside each usage poll, ClaudeMon reads Anthropic's public status summary at `https://status.claude.com/api/v2/status.json` (the address `status.anthropic.com` redirects to) — the same JSON the status page itself is built from. The request is unauthenticated and sends nothing about you or your account; only the overall indicator and its description are read.

The flyout draws a line only when that indicator is *not* operational, and the optional **Notify on Anthropic service incidents** alert is off until you turn it on. If the status page can't be reached, ClaudeMon stays quiet and keeps showing the last state it saw — a status page you can't load is not worth an alert of its own.

### Local cost estimates (from Claude Code logs)

The flyout's `Today: ~$… · … tokens · ~$…/hr (est.)` line, the **Usage & costs** breakdown window, and the budget alerts are all computed from **Claude Code's own local transcripts** in `~/.claude/projects/**/*.jsonl` — the same source popular tools like ccusage read.

#### Flat-plan framing (Max/Pro)

The `Today: ~$…` line is written for people who think in API prices. On a flat monthly subscription the same data reads better in **limit terms**, so the flyout has a second framing — up to three lines: today's tokens as a share of an estimated 5-hour window (`Today: 8.1M tokens ≈ 13% of a 5-hour window`), the current token burn with a `window full in ~1h 40m` projection, and the month's API-equivalent value (`This month: ~$312 of API usage`, with `≈3.1× plan` if you've entered your plan's monthly price). The **Flyout usage line** setting picks the framing: **Automatic** (the default) follows the **Claude plan** setting — state a plan and you get the flat-plan lines, leave it "Not set" and nothing changes — or force either framing explicitly. The window-share and window-full fragments borrow the [implied-capacity estimate's](#correlated-limit-log) confidence gate: until ClaudeMon has confident evidence of your window's real size, those clauses are simply omitted rather than guessed.

![Usage & costs breakdown window](images/usage_costs.png)

ClaudeMon tails these files incrementally (only new bytes are read on each pass, so even a large history costs almost nothing after the first scan) and keeps small per-day, per-model, per-project totals for the last 30 days in `%LocalAppData%\ClaudeMon\local-usage.json`. Budget periods are your local calendar day and calendar week (Monday–Sunday).

#### Usage warehouse (history beyond 30 days)

Claude Code purges its transcripts after about 30 days, so that live cache can only ever reach back that far. To stop your cost history disappearing with them, ClaudeMon banks each day's totals — per project and model — into its own **usage warehouse** at `%LocalAppData%\ClaudeMon\usage-warehouse\`, one small JSON file per calendar month. A day is written once it's over, amended safely if a later scan finds more, and never re-read from the transcripts afterwards: past the 30-day horizon this is the only copy, so a file ClaudeMon can't read or recognize is left strictly alone rather than overwritten.

The warehouse has **its own format version**, independent of `local-usage.json` — upgrades that rebuild the live cache from the transcripts can never cost you warehoused days. Retention defaults to **unlimited** (the aggregates run to a few hundred KB a year, and this history can't be recovered later); set `"warehouseRetentionDays"` in `%LocalAppData%\ClaudeMon\config.json` to a number of days if you'd rather cap it. The Usage & costs window still shows up to 30 days today — the longer-range views are [issue #68](https://github.com/badsonstudios/ClaudeMon/issues/68) — but the history is being kept from now on, which is the part that can't be done retroactively.

**These numbers are estimates, not billing.** Keep in mind:

- Costs are computed from a **bundled table of Anthropic API list prices** per model (input, output, cache-write, and cache-read rates). On a Max subscription you don't actually pay per token — the figure shows what the usage *would* cost at API rates, a useful intensity gauge.
- The transcripts only record what happens **on this machine in Claude Code**. Usage from claude.ai chats, the mobile apps, or other machines never appears here — so these totals are **not** the same thing as (and won't match) the rate-limit percentages above them, which the API computes server-side.
- A model the bundled table doesn't know yet shows its tokens with cost as `—` (or the known portion as `≥$…`) rather than guessing at a possibly wrong rate.
- When an update changes the price table, the last 30 days are **re-priced automatically** on the next start by re-reading the transcripts (a few seconds). Days older than that — already in the warehouse, their transcripts gone — keep the figure they were recorded with, as does any day whose transcripts were deleted in the meantime.
- Two pricing details aren't modelled: Haiku 5.5's higher rate for prompts over 100K tokens (priced at the base rate), and the fast-mode premium.

**Privacy:** only token counts, model ids, message ids, timestamps, and each session's working-directory path (used as the project name in the breakdown, and cached locally) are ever read into memory — never your prompts or Claude's replies — and nothing leaves your machine. CSV export writes only those same aggregates, to a file you choose. If `~/.claude/projects` doesn't exist, the features simply don't appear.

## Settings

Settings are organized into four tabs: **General**, **Alerts**, **Taskbar**, and **Updates**.

### General

| Setting | Description |
|---------|-------------|
| **Start ClaudeMon when Windows starts** | Launch ClaudeMon at login |
| **Check usage every** | Polling interval (2, 3, 5, or 10 minutes) |
| **Claude plan** | Your subscription plan (Pro, Max 5x, or Ultra — formerly Max 20x; default **Not set**) — recorded into the [correlated limit log](#correlated-limit-log) as context so a plan change is never mistaken for throttling, and (in the Automatic mode below) picks the flyout's usage-line framing. It changes no limits or alerts |
| **Flyout usage line** | How the flyout's local-usage line is framed — **Automatic** (follows the plan above: a stated plan gets the flat-plan lines; default), **Cost ($ estimate)** (the classic `Today: ~$…` line), or **Plan limits & value** (the [flat-plan framing](#flat-plan-framing-maxpro)) |
| **Plan price per month** | Optional, for the flat-plan value line: what you pay monthly, so `This month: ~$312 of API usage` can add `≈3.1× plan`. 0 (the default) just omits the multiple |

### Alerts

![Alerts settings](images/settings.png)

| Setting | Description |
|---------|-------------|
| **Enable desktop notifications** | Master toggle for all alerts |
| **Warn when on track to run out** | The pace early-warning — notifies when your usage vs. time elapsed means you'll run out before the 5-hour window resets (on by default) |
| **Sensitivity** | How aggressively the pace warning fires — **Early** (cautious), **Balanced** (default), or **Late** (only when well over pace) |
| **Critical alert near the limit at** | The near-cap backstop — a critical "almost out" alert once 5-hour usage reaches this percentage, regardless of pace (default 90%) |
| **Warn when implied capacity drops (possible throttling)** | The throttle-drift alert (on by default): a notification when the [implied window capacity](#correlated-limit-log) for a limit falls materially below its own trailing 30-day norm — evidence the goalposts moved. Fires once per drift episode and re-arms after recovery or after you open the Limit history tab; a plan change you made yourself is excluded. It can only fire at all once weeks of confident estimates exist |
| **Drift threshold (% below normal)** | How far below the 30-day norm counts as drift (default 20%) |
| **Weekly (7-day) warning at** | Notification when a weekly bucket crosses this percentage — the overall 7-day cap *and* each per-model weekly cap ("Weekly (Fable)"), each alerting once per window. Escalates to a critical alert past the near-cap percentage above, or when Anthropic flags that bucket critical |
| **Notify when the rate limit resets** | Notify when your 5-hour limit resets to full capacity |
| **Notify on Anthropic service incidents** | Balloon when Anthropic's [status page](https://status.claude.com) starts reporting an incident, and again only if it escalates (minor → major) — never one per poll, and nothing on recovery. Off by default: the flyout already shows the state passively. See [Anthropic service status](#anthropic-service-status) |
| **Push notification topic (ntfy.sh)** | Optional [ntfy](https://ntfy.sh) topic — when set, every alert that shows a desktop balloon (pace warning, near-cap, weekly, reset) also pushes to this topic, so it reaches your phone via the free ntfy Android/iOS app. Blank disables it (the default). Pick a random, unguessable topic name rather than something obvious — unauthenticated ntfy topics are readable by anyone who knows the name. Points at the public `ntfy.sh` server unless a self-hosted server URL is set in the config file (`pushServerUrl`) |

### Taskbar

![Taskbar settings](images/settings2.png)

| Setting | Description |
|---------|-------------|
| **Show usage on the Windows taskbar** | Show the usage percentage on the taskbar, next to the clock (on by default) |
| **Layout** | How the readout is built: **Numbers** (the stacked "Claude" label + numbers, default), **Bars** (compact usage bars with hour/day dividers and a pace-coloured "now" tick), **Bars + numbers** (the bars to the left of the full numbers readout), or **Bar over numbers** (the bars where the "Claude" label would be — the narrowest way to get both). The settings below are grouped into **Bars** and **Numbers** sections, and each section only shows while the layout uses it. A **Preview** at the bottom of the tab draws the readout with your current usage as you change things |
| **Bars → Session (5-hour) bar / Weekly (7-day) bar** | Which bars the bar layouts draw — separate from the number toggles, so you can show, say, a weekly bar beside a weekly % and a reset countdown. Two bars stack. With nothing on (or no data for the chosen bar, like the session bar on Ultra) the readout falls back to whichever bar has data. Existing bar readouts keep their bars on upgrade |
| **Bars → Bar width** | Compact / Standard / Wide / Extra wide. Wider bars give the dividers and time tick more room to read |
| **Size** | Size of the readout as a percentage — any value from 25% to 150% (100% by default, the standard DPI-scaled size; arrow keys step by 5). Handy to shrink the readout on high-scaling displays where it fills the taskbar; enlargement is capped by the taskbar height, so it never clips. Previews live |
| **Position** | Nudge the primary monitor's readout left (−) or right (+) in pixels — e.g. to open more gap from the clock or clear something near the tray; previews live as you change it. 0 (the default) keeps the exact tray anchoring, so nothing moves until you adjust it |
| **Numbers → Session (5-hour) %** | Show the session percentage in the number row (on by default) |
| **Numbers → Weekly (7-day) %** | Also show the weekly percentage, dot-separated (off by default; replaces the old "Also show 7-day usage" toggle — an existing opt-in migrates automatically) |
| **Numbers → Model weekly % (e.g. Fable)** | Also show the tightest per-model weekly cap (such as Fable's), dot-separated after the weekly figure; shows nothing on plans without one (off by default) |
| **Bars → Percentages next to bars** | **Bars** layout only: label each bar with its percentage as a small number to its right. The % sign and percentage colour settings apply (off by default) |
| **Numbers → Time to limit (estimated)** | Add the projected time until the session hits 100% at your current burn rate (e.g. `~1h 23m`) — the same estimate the flyout shows, tilde-marked to distinguish it from the countdown below. Shows `safe` when the projection lands after the window resets (you won't hit the cap this window), and `—` only when there's no estimate yet (flat/declining trend or not enough recent history). Layouts with numbers only; left out on plans with no 5-hour limit, such as Ultra (off by default) |
| **Numbers → Time left to reset** | Add a compact countdown to the 5-hour reset (e.g. `1h 23m`) that ticks down live — or to the weekly reset (e.g. `2d 3h`) on plans with no 5-hour limit, such as Ultra. Layouts with numbers only (off by default) |
| **% sign after percentages** | Render the readout's percentages with an explicit percent sign (`42% · 17%` instead of `42 · 17`). Layouts with numbers, or the Bars layout with percentages next to the bars (off by default, keeping the compact original look) |
| **Taskbar text colors** | Color of the "Claude" label (not shown in **Bar over numbers**, which has no label) and the percentage number. Fixed presets, plus **Auto (match taskbar)** — light text on a dark taskbar, dark on a light one, following theme changes live; the number can also stay **Auto (usage level)** (green/yellow/orange/red) |
| **Show on secondary monitors** | Also show the readout on secondary monitors' taskbars, not just the primary (off by default; needs Windows set to show the taskbar on all displays) |
| **Position** (under *Show on secondary monitors*) | Nudge the readout left (−) or right (+) on secondary monitors to fine-tune the gap from the clock; previews live as you change it (0 by default). Independent of the primary **Position** nudge |
| **Effect animations (smoke, fire, nuke)** | Escalation effects on the readout: light smoke while a limit is yellow, thick black smoke while it's orange, fire while it's red, and a one-shot nuclear explosion when it hits 100% — judged by the usage colour logic (your colour mode plus Anthropic's severity), worse of session and weekly. Click the readout to dismiss what's showing (and anything milder) until that limit resets. Applies when you press OK (on by default) |
| **Effect sounds (fire crackle, explosion)** (under *Effect animations*) | A quiet crackle for the first 15 seconds of a fire and an explosion with the nuke (smoke is silent). Follows the animations — no sound when nothing is on screen (on by default) |

#### Click-to-cycle the readout

**Middle-click** the readout — or **Ctrl+left-click**, for mice without a usable middle button —
to switch which metric it shows, without opening Settings. Plain left-click still opens the
detail flyout. The readout briefly flashes the name of the stop you landed on (`session`,
`weekly`, `to limit`, `resets`, or `custom` for your own multi-element layout) so you can tell at
a glance what changed.

The gesture is a shortcut over the four display toggles above, not a separate setting — cycling
writes those toggles, so Settings always shows what you're looking at, and the choice survives a
restart. That means:

| Behaviour | What happens |
|---|---|
| **Cycle order** | session → weekly → model weekly → to limit → resets → back to session |
| **From a multi-element readout** | Your layout is a stop on the ring in its own right, so cycling focuses one metric temporarily instead of throwing the layout away: `[your layout] → session → weekly → model wk → to limit → resets → [your layout]`. The first click collapses onto the *leftmost* element already on screen rather than skipping past it, each click after that advances by one, and one lap brings back exactly what you had — flashed as `custom`. The lap always covers all five metrics, whichever one your layout leads with |
| **From a single-metric readout** | Nothing to protect, so it's the plain five-stop ring above — a `custom` stop would just be a second, identical-looking copy of one you already have |
| **Settings wins** | Change the display toggles in Settings and they become your layout, replacing whatever the gesture had remembered — the gesture can never restore something you edited away. Saving Settings *without* touching those toggles (to change the poll interval, say) leaves a cycle in progress alone |
| **Bars layout** | The plain Bars layout has no number row, so the gesture cycles which bars are drawn (session ↔ weekly) instead — it flips the **Bars** section's switches; the combined layouts cycle their number row like Numbers does — the time metrics would cycle to an identical-looking readout. Same principle over that shorter ring: both bars at once is a layout of its own (`[both bars] → session → weekly → [both bars]`). The bar style always shows a bar (apart from the brief name flash), and the two time toggles it can't display are left exactly as you set them, so switching back to Numbers restores your composition — including a layout the bar had no way to draw, which simply doesn't get a stop until you switch back |
| **Multiple monitors** | The metric is one setting, so cycling on any taskbar moves every readout together |
| **While Settings is open** | The gesture does nothing — the readouts are that dialog's live preview, so Settings alone drives them until you close it |
| **What it doesn't touch** | The **% sign**, style, size, colours, and position settings are untouched by cycling |

A cycled-to metric shows what it has: land on **to limit** before ClaudeMon has enough samples to
project a burn rate (or while your usage is flat) and the readout shows `—` until an estimate
becomes possible, rather than quietly showing you a different number than the one you picked.

### Updates

| Setting | Description |
|---------|-------------|
| **Check for updates automatically** | Periodically check GitHub for a newer ClaudeMon release and offer it in the update window (on by default). Skipped versions stay quiet until something newer ships; a manual **Check for updates** from the tray menu always asks |
| **Install updates automatically** (under *Check for updates*) | When the automatic check finds a newer release, download and install it silently — no prompts, no wizard — and relaunch on the new version, with a tray notification afterward (off by default). Your **run at Windows startup** choice is always preserved across updates |

The update window opens centred on the monitor holding whatever you were last working in, and
has its own taskbar button and Alt-Tab entry — so if it ends up behind another window you can
switch straight back to it. It never follows the mouse cursor; when the foreground window can't
be identified it opens on the primary monitor.

## Building from Source

```bash
# Clone the repo
git clone https://github.com/badsonstudios/ClaudeMon.git
cd ClaudeMon

# Build
dotnet build

# Run
dotnet run --project src/ClaudeMon

# Run tests
dotnet test
```

### Regenerating the app icon

`src/ClaudeMon/Resources/ClaudeMon.ico` is a committed asset, embedded in the executable via
`<ApplicationIcon>` and reused by the installer. It is **not** built automatically — regenerate
it only when the artwork itself changes:

```bash
powershell -NoProfile -ExecutionPolicy Bypass -File tools/icon/generate-claudemon-icon.ps1
```

(The live tray icon is separate: `UI/IconRenderer` draws it from your current usage at runtime.)

### Building the Installer

Requires [Inno Setup 6](https://jrsoftware.org/isdownload.php).

```bash
# Publish and build installer
bash installer/build.sh
```

The installer will be created in the `dist/` folder.

## License

MIT
