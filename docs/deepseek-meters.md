# DeepSeek meters

Each route is shown as an account of a provider named DeepSeek ("DeepSeek · Vercel", plan "Token Pass"), with the same controls as every other account. `Helpers/DeepSeekReadings` turns the records into one `UsageData` per route, judged against the current time instead of `AsOfUtc`.

`AppSettings.DeepSeek` holds the routes shown in each place, chosen on the DeepSeek card in Settings. By default the dashboard shows Vercel and the other places nothing.

| Place | Notes |
| --- | --- |
| Dashboard | A provider card per route, also in Where to work next, Needs attention and Arrange view. Not in Graphs, as no history is kept of the estimates. |
| Flyout | A provider card per route, headed by the route's name alone, and its detail page without charts. |
| Taskbar strip and overlay | Only dl.new and Vercel (`Models/DeepSeekDisplay.CanShow`), as these displays are only bars. The initial of the route is beside the logo when a display has two. |

`MainViewModel.RefreshDeepSeek` reads the records with each usage refresh and when the dashboard or flyout opens, and only while a place on screen shows a route. A null reading means none yet or developer mode.

- An estimated percentage puts "estimated" on the card's freshness line. The tooltip of each window has the amounts, the counts and whether the reset time is estimated.
- A window without a known allowance (`UsageWindow.NoMeter`) has "—" and no bar, with its requests and tokens under the row.
- During an active recorded block the window is at its limit, and its reset is the end of the block. The record does not name the window: for Vercel a block of up to five hours counts as the five-hour window, a longer one as the month.
- After a reset, hide the expired API reading until the next refresh. Local windows start empty.

## Local readings and fallback estimates

| Route | Measured locally | Estimated or inferred |
| --- | --- | --- |
| Token Harbor Free | Requests and raw tokens in the seven-day window. A reported reset anchors its end. | Without an active reported reset, show recent counts covering at most seven days, limited to activity since any known reset. No percentage. |
| OpenCode Free | Successful requests and raw tokens over the last two hours. Show the latest free-limit hit and any active retry time. | The two hours are an observation period. The provider's actual quota is unknown. No percentage. A missing retry interval gives an estimated 75-minute cooldown. |
| dl.new Free | Requests and raw tokens since Monday 00:00 UTC. The next Monday at that time is the scheduled reset. | Show estimated counted tokens and percent of about 641,000 per week. Fresh input, cache writes and output count fully. Cache reads count 2%. The [10M advertised figure](https://dl.new/free) assumes 95.5% caching under the [counting rules](https://dl.new/terms). |
| Vercel Token Pass | Requests and raw tokens for each period. | Separate five-hour and monthly percentages and list-price USD against $10 and $50. Start each five-hour period with the first observed request after expiry. An idle period has no start or reset. Assume renewal at 00:00 UTC on the 28th. Price per million is $0.15 fresh or written, $0.003 cached and $0.60 output. |

`Measured` holds local counts. `Estimate` holds derived usage, allowance and percentage. `TimingEstimated` flags reconstructed timing. The dl.new schedule is contractual. Last hits are recorded times. `UntilEstimated` distinguishes tracker guesses from reported retry times. A recorded active block takes precedence over a local estimate. Live allowances override the local block. Suppress expired blocks even between reads and retain the last hit. Never infer availability from the absence of a hit.

If a source is unavailable, omit its figures and preserve any independent limit information. Distinguish missing limit data from an empty tracker. Mark partial counts and their estimates as incomplete. Avoid presenting missing values as zero. Show no route when all of them lack both usage and hit records.

## Local sources and limitations

Paths are relative to the user profile. `CODEXBAR_DEEPSEEK_HOME` overrides the whole root. The local reader opens SQLite in read-only mode. The separate allowance client uses only the credential sources listed below.

- `.t3/userdata/statev2.sqlite` maps `orchestration_v2_projection_provider_threads.provider_instance_id` to `payload_json.nativeThreadRef.nativeId`. Match that UUID to `.claude/projects/*/<uuid>.jsonl`. The three instances share the default Claude profile. Use `claudeTokenharbor`, `claudeDlnew` and `claudeVercel` for attribution, then check the model. dl.new and Vercel share a model ID. Skip ambiguous mappings. Keep the last cumulative usage per assistant message ID. Cache counts by file size and modification time and reread changed transcripts.
- `.local/share/opencode/opencode.db` supplies assistant token data and `provider.free-limit` errors in `session_message`. The first read checks seven days for errors. Later reads use the indexed creation time with a two-hour overlap to catch updates. The latest hit and longest retry deadline win.
- `.claude/state/provider-limits.json` supplies the latest recorded hit and retry deadline per route. A newer OpenCode database hit supersedes the tracker entry.

Only mapped, local top-level Claude transcripts and the selected OpenCode model contribute. Missing history, other devices, shared team activity, nested agents and provider-side accounting can change totals. The five-hour anchor uses response timestamps. The exact monthly renewal time is unverified. Cache lifetime is the app process.

## Live allowance readings

The app reads both providers concurrently on DeepSeek refresh and caches each result for up to one minute or until reset. Missing keys, rejected requests and network failures fall back independently to local records. The app never reads T3 credentials. Explicit test profiles disable both calls.

Token Harbor uses the process or user environment variable `TOKENHARBOR_API_KEY` or `TOKEN_HARBOR_API_KEY`. Vercel uses the Windows generic credential `AgentsWinBar:VercelTokenPass` (UTF-16 password) or `AI_GATEWAY_API_KEY`. The app only reads these values.

`DeepSeekWindow.Reported` holds the provider reading. Request and token totals still come from local logs. The standard pass monthly grant is five times the reported five-hour limit. A null balance leaves the monthly percentage unknown. A null pass suppresses both pass meters.

- [Token Harbor](https://tokenharbor.ai/docs/api/allowance) supports `GET https://tokenharbor.ai/api/cli/free-tier` with a Token Harbor API key as bearer token. Use `used_pct`, `exhausted`, `period_started_at` and `reset_at`. Check `free_unavailable` before promising a reset.
- [Vercel AI Gateway](https://vercel.com/docs/ai-gateway/sdks-and-apis/rest-api#check-credit-balance) supports `GET https://ai-gateway.vercel.sh/v1/credits` using an AI Gateway API key or Vercel OIDC token as the bearer credential. Read `token_pass.remaining`, `token_pass.resets_at` and `token_pass.window` separately from the ordinary balance. Preserve nulls.
- [dl.new limits](https://dl.new/docs/limits) points to the [signed-in usage page](https://dl.new/usage). The [API documentation](https://dl.new/docs/openai-compatible) lists inference and model discovery. No documented account allowance endpoint or corresponding API authentication was found.
