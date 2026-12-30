# DeepSeek meters

Each route is shown as an account of a provider named DeepSeek ("DeepSeek · Vercel", plan "Token Pass"), with the same controls as every other account. `Helpers/DeepSeekReadings` turns the records into one `UsageData` per route, judged against the current time instead of `AsOfUtc`.

`AppSettings.DeepSeek` holds the routes shown in each place, chosen on the DeepSeek card in Settings. By default the dashboard shows Vercel and the other places nothing.

| Place | Notes |
| --- | --- |
| Dashboard | A provider card per route, also in Where to work next, Needs attention and Arrange view. In Graphs when a window has a percentage. |
| Flyout | A provider card per route, headed by the route's name alone, and its detail page. |
| Taskbar strip and overlay | Only dl.new and Vercel (`Models/DeepSeekDisplay.CanShow`), as these displays are only bars. The initial of the route is beside the logo when a display has two. |

`MainViewModel.RefreshDeepSeek` reads the routes with each usage refresh and when the dashboard or flyout opens, while a place on screen shows one. Otherwise it reads them for the graphs, if the dashboard or flyout has a route and any use is on record: every ten minutes while a tool is in use, and with the adaptive back-off (`ProviderRefreshPlanner.DeepSeekDelay`) when none is and the figures stay the same. Nothing is read while the PC is locked. A null reading means none yet or developer mode.

- An estimated percentage puts "estimated" on the card's freshness line. The tooltip of each window has the amounts, the counts and whether the reset time is estimated.
- A window without a known allowance (`UsageWindow.NoMeter`) has "—", no bar and no chart, with its requests and tokens under the row. The detail page's Source row says "remote" for a provider's own figures and "records on this PC" otherwise.
- During an active recorded block the window is at its limit, and its reset is the end of the block. The record does not name the window: for Vercel a block of up to five hours counts as the five-hour window, a longer one as the month. This applies only without a live reading, which says itself what is exhausted.
- After a reset, hide the expired API reading until the next refresh. Local windows start empty.

## History and graphs

`DashboardService.RefreshDeepSeekAsync` records all four routes in `usage-history.json`, shown or not, under `deepseek:<route>` and the window keys of every account (`session`, `weekly`, `extra:monthly`).

- **Two sources, two series.** Live figures and local estimates differ by a few points and by reset time. Estimates and recorded blocks go under the window key with `@local` appended (`UsageWindow.HistorySource`). A chart draws only the series of the reading it stands beside, so a change of source never looks like use.
- **Estimates are filled in.** `DeepSeekWindow.Course` replays the timestamped requests. The store asks for the points newer than its last one, so the charts start complete and close gaps left while the app was off. Vercel gets every five-hour window since the month began.
- **Live figures are not filled in.** The APIs report only the present, so a chart starts with the first two readings, up to ten minutes apart.
- **A month is kept whole.** Samples are kept for 14 days, or until their window resets when it is at most 32 days long.
- During a local block that ends at another time than the estimated window, the chart starts again at the block, as its reset time is a different one.
- The Graphs checkbox of a route is kept in `AppSettings.DeepSeek.HiddenGraphs`.

## Costs at list prices

Routes with published prices (`DeepSeekUsageCalculator.Rates`) report a cost in `DeepSeekMeter.Spend`. Today that is only Vercel. The dashboard attaches this value to the route's reading as `Cost`, like other providers' log scans, so the route appears in the **At list prices** spend card, Plan prices, and its own dashboard card and graphs. The flyout shows no cost for DeepSeek routes. Routes without published prices (Token Harbor, OpenCode and dl.new) have no cost and do not appear in the spend card.

- **Prices:** List prices come from the [Token Pass page](https://vercel.com/docs/ai-gateway/token-pass), using the same rates as the allowance estimate. Cache writes count as fresh input. The standard Token Pass is $5 a month and Plus is $20 (`Models/PlanPriceList`), alongside a custom price option. Because the API does not report the tier, Plus has to be selected manually.
- **Period:** Totals are grouped by local calendar day. Sessions used in the last 30 days are read, including ones from before the current billing month; usage from before the billing month has no part in the allowance windows. `DashboardService` saves each day in `cost-ledger.json` under the route's key, covering longer periods and transcripts that have since been deleted.
- **Days without records:** T3 Code lists every session with its last-used timestamp. If the first day on record is on or before the earliest session's last-used time, the app assumes nothing was used earlier: days before then count as zero, the comparison with the previous period stays intact and the plan price counts from first use (`DashboardCost.RangeFirstUse`). Otherwise, the period shows the date it counts from, as with other providers.
- **Counted once:** Scanning `.claude/projects` also picks up these requests under Claude, without a price. On the dashboard only, `Helpers/SpendOverlap` subtracts each priced route's daily usage for a model from Claude's figures for that same day and model. The cost ledger and the flyout keep Claude's own scan unchanged. Usage through routes without published prices stays under Claude.
- **Model view:** The route's largest model gets its own row so it is not always grouped with the other models.
- **Unreadable session list:** If the T3 Code session list cannot be read, the last known costs stay shown and are marked as old.

## Local readings and fallback estimates

| Route | Measured locally | Estimated or inferred |
| --- | --- | --- |
| Token Harbor Free | Requests and raw tokens in the seven-day window. A reported reset anchors its end. | Without an active reported reset, show recent counts covering at most seven days, limited to activity since any known reset. No percentage. |
| OpenCode Free | Successful requests and raw tokens over the last two hours. Show the latest free-limit hit and any active retry time. | The two hours are an observation period. The provider's actual quota is unknown. No percentage. A missing retry interval gives an estimated 75-minute cooldown. |
| dl.new Free | Requests and raw tokens since Monday 00:00 UTC. The next Monday at that time is the scheduled reset. | Show estimated counted tokens and percent of about 641,000 per week. Fresh input, cache writes and output count fully. Cache reads count 2%. The [10M advertised figure](https://dl.new/free) assumes 95.5% caching under the [counting rules](https://dl.new/terms). |
| Vercel Token Pass | Requests and raw tokens for each period. | Separate five-hour and monthly percentages and list-price USD against $10 and $50. Start each five-hour period with the first observed request after expiry. An idle period has no start or reset. Assume renewal at 08:00 UTC on the 28th, which the API reports. Price per million is $0.15 fresh or written, $0.003 cached and $0.60 output. |

`Measured` holds local counts. `Estimate` holds derived usage, allowance and percentage. `TimingEstimated` flags reconstructed timing. The dl.new schedule is contractual. Last hits are recorded times. `UntilEstimated` distinguishes tracker guesses from reported retry times. A recorded active block takes precedence over a local estimate. Live allowances override the local block. Suppress expired blocks even between reads and retain the last hit. Never infer availability from the absence of a hit.

If a source is unavailable, omit its figures and preserve any independent limit information. Distinguish missing limit data from an empty tracker. Mark partial counts and their estimates as incomplete. Avoid presenting missing values as zero. Show no route when all of them lack both usage and hit records.

## Local sources and limitations

Paths are relative to the user profile. `CODEXBAR_DEEPSEEK_HOME` overrides the whole root. The local reader opens SQLite in read-only mode. The separate allowance client uses only the credential sources listed below.

- `.t3/userdata/statev2.sqlite` maps `orchestration_v2_projection_provider_threads.provider_instance_id` to `payload_json.nativeThreadRef.nativeId`. Match that UUID to `.claude/projects/*/<uuid>.jsonl`. The three instances share the default Claude profile. Use `claudeTokenharbor`, `claudeDlnew` and `claudeVercel` for attribution, then check the model. dl.new and Vercel share a model ID. Skip ambiguous mappings. Keep the last cumulative usage per assistant message ID.
- `.local/share/opencode/opencode.db` supplies assistant token data and `provider.free-limit` errors in `session_message`. The first read checks seven days for errors. Later reads use the indexed creation time with a two-hour overlap to catch updates. The latest hit and longest retry deadline win.
- `.claude/state/provider-limits.json` supplies the latest recorded hit and retry deadline per route. A newer OpenCode database hit supersedes the tracker entry.

Only mapped, local top-level Claude transcripts and the selected OpenCode model contribute. Missing history, other devices, shared team activity, nested agents and provider-side accounting can change totals. The five-hour anchor uses response timestamps.

### What is read again

- **Transcripts** (`Services/DeepSeekTranscript`): one with the same size and modification time is not opened. One that grew is read from where the last read stopped, if the 256 bytes before that place are the same. One that shrank, was replaced or ends within a line is read from its start. An edit further up in a file that also grew is not noticed, as Claude Code only appends.
- **Databases:** not opened while the size and modification time of the file and its `-wal` are the same and at least a second old, as two writes within 16 ms can get the same time. The time limits still move on, on the rows already read.
- **App start:** `deepseek-requests.bin` in the app's data folder keeps what was read from the transcripts: session IDs, hashed message IDs, times and token counts, no text or paths. It is written after 16 MB of new transcript text, so a start reads at most about that much again. A damaged file or one of another version is ignored. Raise `IndexVersion` when its layout or what counts as a request changes. A test profile has none.

## Live allowance readings

The app reads both providers concurrently on DeepSeek refresh and caches each result for up to one minute or until reset. Missing keys, rejected requests and network failures fall back independently to local records. The app never reads T3 credentials. Explicit test profiles disable both calls.

Token Harbor uses the process or user environment variable `TOKENHARBOR_API_KEY` or `TOKEN_HARBOR_API_KEY`. Vercel uses the Windows generic credential `AgentsWinBar:VercelTokenPass` (UTF-16 password) or `AI_GATEWAY_API_KEY`. The app only reads these values.

`DeepSeekWindow.Reported` holds the provider reading. Request and token totals still come from local logs. The month is measured against `token_pass.granted`. Without that field the grant is five times the five-hour limit, as on the standard pass. A null balance leaves the monthly percentage unknown. A null pass suppresses both pass meters.

- [Token Harbor](https://tokenharbor.ai/docs/api/allowance) supports `GET https://tokenharbor.ai/api/cli/free-tier` with a Token Harbor API key as bearer token. Use `used_pct`, `exhausted`, `period_started_at` and `reset_at`. Check `free_unavailable` before promising a reset.
- [Vercel AI Gateway](https://vercel.com/docs/ai-gateway/sdks-and-apis/rest-api#check-credit-balance) supports `GET https://ai-gateway.vercel.sh/v1/credits` using an AI Gateway API key or Vercel OIDC token as the bearer credential. Read `token_pass.granted`, `token_pass.remaining`, `token_pass.resets_at` and `token_pass.window` separately from the ordinary balance. Preserve nulls.
- [dl.new limits](https://dl.new/docs/limits) points to the [signed-in usage page](https://dl.new/usage). The [API documentation](https://dl.new/docs/openai-compatible) lists inference and model discovery. No documented account allowance endpoint or corresponding API authentication was found.
