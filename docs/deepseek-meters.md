# DeepSeek meters

The routes can be shown in four places, each with its own choice of routes (`AppSettings.DeepSeek`, the DeepSeek card in Settings). By default the dashboard shows Vercel and the other places nothing.

| Place | Shows |
| --- | --- |
| Dashboard | `Controls/DeepSeekCard`, full width between the top cards and the provider cards, independent of which providers are signed in. |
| Flyout | `Controls/DeepSeekFlyoutCard`, under the provider cards. It opens the dashboard. |
| Taskbar strip and overlay | A reading per route (`Helpers/DeepSeekMini`), drawn like any provider's. Only dl.new and Vercel, as these displays are only bars. The initial of the route is beside the logo when a display has two. |

`MainViewModel.RefreshDeepSeek` reads the records with each usage refresh and when the dashboard or flyout opens, and only while a place on screen shows a route. A null reading means none yet or developer mode.

`Helpers/DeepSeekLine` turns the snapshot into the card's rows, one per window, judged against the current time instead of `AsOfUtc`. The route's name and block are on its first row only.

| Column | Shows |
| --- | --- |
| Bar and Used | The estimated percentage. "At limit" and a full bar during an active recorded block, for a route with one window. No bar when the allowance is unknown, also at the limit. |
| Of allowance | The estimated use of the allowance. |
| Counted on this PC: Requests, Tokens | Measured counts. |
| Resets in | Time to the window's reset. |
| Blocked until | Local time in red, "—" with no active block on record, "Unknown" when the block records could not be read. |

`~` comes before every estimated figure or time, and `+` after a count from incomplete records. Unknown values are "—". A window whose reset has passed since the reading drops its numbers. Tooltips have every fact in full. A narrower card leaves out Of allowance and Requests, then Tokens and the bars.

## Rows in display order

| Route | Measured locally | Estimated or inferred |
| --- | --- | --- |
| Token Harbor Free | Requests and raw tokens in the seven-day window. A reported reset anchors its end. | Without an active reported reset, show recent counts covering at most seven days, limited to activity since any known reset. No percentage. |
| OpenCode Free | Successful requests and raw tokens over the last two hours. Show the latest free-limit hit and any active retry time. | The two hours are an observation period. The provider's actual quota is unknown. No percentage. A missing retry interval gives an estimated 75-minute cooldown. |
| dl.new Free | Requests and raw tokens since Monday 00:00 UTC. The next Monday at that time is the scheduled reset. | Show estimated counted tokens and percent of about 641,000 per week. Fresh input, cache writes and output count fully. Cache reads count 2%. The [10M advertised figure](https://dl.new/free) assumes 95.5% caching under the [counting rules](https://dl.new/terms). |
| Vercel Token Pass | Requests and raw tokens for each period. | Separate five-hour and monthly percentages and list-price USD against $10 and $50. Start each five-hour period with the first observed request after expiry. An idle period has no start or reset. Assume renewal at 00:00 UTC on the 28th. Price per million is $0.15 fresh or written, $0.003 cached and $0.60 output. |

`Measured` holds local counts. `Estimate` holds derived usage, allowance and percentage. `TimingEstimated` flags reconstructed timing. The dl.new schedule is contractual. Last hits are recorded times. `UntilEstimated` distinguishes tracker guesses from reported retry times. A recorded active block takes precedence over any percentage. Suppress expired blocks even between reads and retain the last hit. Never infer availability from the absence of a hit.

If a source is unavailable, omit its figures and preserve any independent limit information. Distinguish missing limit data from an empty tracker. Mark partial counts and their estimates as incomplete. Avoid presenting missing values as zero. Hide the card when all routes lack both usage and hit records.

## Local sources and limitations

Paths are relative to the user profile. `CODEXBAR_DEEPSEEK_HOME` overrides the whole root. The reader opens SQLite in read-only mode, never reads credentials and makes no network requests.

- `.t3/userdata/statev2.sqlite` maps `orchestration_v2_projection_provider_threads.provider_instance_id` to `payload_json.nativeThreadRef.nativeId`. Match that UUID to `.claude/projects/*/<uuid>.jsonl`. The three instances share the default Claude profile. Use `claudeTokenharbor`, `claudeDlnew` and `claudeVercel` for attribution, then check the model. dl.new and Vercel share a model ID. Skip ambiguous mappings. Keep the last cumulative usage per assistant message ID. Cache counts by file size and modification time and reread changed transcripts.
- `.local/share/opencode/opencode.db` supplies assistant token data and `provider.free-limit` errors in `session_message`. The first read checks seven days for errors. Later reads use the indexed creation time with a two-hour overlap to catch updates. The latest hit and longest retry deadline win.
- `.claude/state/provider-limits.json` supplies the latest recorded hit and retry deadline per route. A newer OpenCode database hit supersedes the tracker entry.

Only mapped, local top-level Claude transcripts and the selected OpenCode model contribute. Missing history, other devices, shared team activity, nested agents and provider-side accounting can change totals. The five-hour anchor uses response timestamps. The exact monthly renewal time is unverified. Cache lifetime is the app process.

## Optional authoritative sources

No authenticated calls were made. A future opt-in integration could use these documented endpoints.

- [Token Harbor](https://tokenharbor.ai/docs/api/allowance) supports `GET https://tokenharbor.ai/api/cli/free-tier` with a Token Harbor API key as bearer token. Use `used_pct`, `exhausted`, `period_started_at` and `reset_at`. Check `free_unavailable` before promising a reset.
- [Vercel AI Gateway](https://vercel.com/docs/ai-gateway/sdks-and-apis/rest-api#check-credit-balance) supports `GET https://ai-gateway.vercel.sh/v1/credits` using an AI Gateway API key or Vercel OIDC token as the bearer credential. Read `token_pass.remaining`, `token_pass.resets_at` and `token_pass.window` separately from the ordinary balance. Preserve nulls. Verify scoped key access and credit units before replacing the estimates.
- [dl.new limits](https://dl.new/docs/limits) points to the [signed-in usage page](https://dl.new/usage). The [API documentation](https://dl.new/docs/openai-compatible) lists inference and model discovery. No documented account allowance endpoint or corresponding API authentication was found.
