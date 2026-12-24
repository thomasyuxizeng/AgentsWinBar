using System.Text.Json;
using AwesomeAssertions;
using AgentsWinBar.Models;
using AgentsWinBar.Services.Native;
using static AgentsWinBar.Tests.Unit.Services.Native.NativeTestSupport;

namespace AgentsWinBar.Tests.Unit.Services.Native;

[TestClass]
public class NativeLimitParserTests
{
    private static readonly DateTime Soon = Now.AddDays(3).UtcDateTime;
    private static readonly DateTime Later = Now.AddDays(20).UtcDateTime;

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();
    private static string Iso(DateTime time) => time.ToString("yyyy-MM-ddTHH:mm:ssZ");

    private static string Grant(string id, int left, string more, DateTime? ends = null, string usable = "true") =>
        $$"""{"id": "{{id}}", "resets_left": {{left}}, "ends_at": {{(ends is { } at ? $"\"{Iso(at)}\"" : "null")}}, "usable_now": {{usable}}, {{more}} }""";

    private static string Ember(string next, params string[] grants) =>
        $$"""{"eligible": true, "next_grant_id": "{{next}}", "grants": [{{string.Join(',', grants)}}]}""";

    private static BankedResets? Claude(string json) => NativeLimitParser.ClaudeResets(Parse(json), Now, out _);

    [TestMethod]
    public void ClaudeResets_WhenGrantsAreUsable_KeepsEachWithItsKindCountAndExpiry()
    {
        var resets = Claude(Ember("a",
            Grant("a", 1, """ "type": "full", "clears": ["five_hour", "seven_day"], "paused": false, "gives_back_weekly": false """, Soon),
            Grant("b", 2, """ "type": "session" """, Later),
            Grant("c", 1, """ "type": "weekly" """),
            Grant("d", 3, """ "type": "weekly", "gives_back_weekly": true """, Soon)));

        resets!.Items.Should().Equal(new(BankedResetKind.Full, 1, Soon), new(BankedResetKind.Session, 2, Later),
            new(BankedResetKind.Weekly, 1), new(BankedResetKind.Fable, 3, Soon));
    }

    [TestMethod]
    [DataRow(""" "clears": ["five_hour"] """, BankedResetKind.Session)]
    [DataRow(""" "clears": ["seven_day"] """, BankedResetKind.Weekly)]
    [DataRow(""" "type": "brand_new", "clears": ["five_hour", "seven_day"] """, BankedResetKind.Full)]
    [DataRow(""" "clears": [] """, BankedResetKind.Full)]
    [DataRow(""" "type": 5, "clears": "five_hour" """, BankedResetKind.Full)]
    [DataRow(""" "type": "full", "clears": ["five_hour"] """, BankedResetKind.Full)]
    public void ClaudeResets_WhenTypeIsUnknown_TakesTheKindFromWhatItClears(string more, BankedResetKind expected) =>
        Claude(Ember("a", Grant("a", 1, more)))!.Items.Single().Kind.Should().Be(expected);

    [TestMethod]
    public void ClaudeResets_WhenGrantsCannotBeUsed_LeavesThemOut()
    {
        var resets = Claude(Ember("ok",
            Grant("ok", 1, """ "type": "full" """, Soon),
            Grant("expired", 1, """ "type": "full" """, Now.AddMinutes(-1).UtcDateTime),
            Grant("paused", 1, """ "paused": true """),
            Grant("odd-pause", 1, """ "paused": "no" """),
            Grant("not-now", 1, """ "type": "full" """, usable: "false"),
            Grant("null-now", 1, """ "type": "full" """, usable: "null"),
            Grant("NOT VALID", 1, """ "type": "full" """),
            Grant("negative", -1, """ "type": "full" """),
            Grant("used", 0, """ "type": "full" """),
            """{"id": "odd-time", "resets_left": 1, "usable_now": true, "ends_at": "tomorrow"}""",
            """{"id": "no-count", "usable_now": true}""",
            """{"id": "text-count", "usable_now": true, "resets_left": "one"}""",
            "null", "7", "[]"));

        resets!.Items.Should().Equal(new BankedReset(BankedResetKind.Full, 1, Soon));
    }

    [TestMethod]
    [DataRow("other")]
    [DataRow("expired")]
    public void ClaudeResets_WhenTheNextGrantIsNotUsable_IsAKnownZero(string next)
    {
        var resets = Claude(Ember(next, Grant("a", 2, """ "type": "full" """), Grant("expired", 1, """ "type": "full" """, Now.AddDays(-1).UtcDateTime)));

        resets.Should().Be(new BankedResets());
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("[]")]
    [DataRow("\"soon\"")]
    [DataRow("{}")]
    [DataRow("""{"eligible": false, "next_grant_id": null, "grants": []}""")]
    [DataRow("""{"eligible": "true", "grants": []}""")]
    [DataRow("""{"eligible": true}""")]
    [DataRow("""{"eligible": true, "grants": {"id": "a"}}""")]
    public void ClaudeResets_WhenNotEligibleOrMalformed_IsUnknown(string json) => Claude(json).Should().BeNull();

    [TestMethod]
    public void ClaudeResets_WhenFieldIsMissing_IsUnknown() => NativeLimitParser.ClaudeResets(default, Now, out _).Should().BeNull();

    private static SpendLimit? Spend(string spend, string extra, out string source) => NativeLimitParser.ClaudeSpend(Parse(spend), Parse(extra), out source);

    [TestMethod]
    public void ClaudeSpend_WhenSpendHasAmounts_KeepsThemInTheirCurrency()
    {
        var limit = Spend("""
            {"enabled": true, "used": {"amount_minor": 4210, "currency": "USD", "exponent": 2}, "limit": {"amount_minor": 10000, "currency": "USD", "exponent": 2}}
            """, """{"is_enabled": true, "utilization": 99}""", out var source);

        limit.Should().Be(new SpendLimit { Kind = SpendLimitKind.MonthlySpend, UsedPercent = 42.1, Used = 42.1m, Limit = 100m, Currency = "USD" });
        source.Should().Be("spend");
    }

    [TestMethod]
    [DataRow("null")]
    [DataRow("[1]")]
    [DataRow("""{"enabled": false, "used": {"amount_minor": 1, "currency": "USD", "exponent": 2}, "limit": {"amount_minor": 2, "currency": "USD", "exponent": 2}}""")]
    [DataRow("""{"enabled": true, "used": {"amount_minor": 1, "currency": "USD", "exponent": 2}, "limit": {"amount_minor": 2, "currency": "EUR", "exponent": 2}}""")]
    [DataRow("""{"enabled": true, "used": {"amount_minor": 1, "currency": "USD", "exponent": 2}, "limit": {"amount_minor": 2, "currency": "USD", "exponent": 0}}""")]
    [DataRow("""{"enabled": true, "used": {"amount_minor": 1, "currency": "USD", "exponent": 2}, "limit": null}""")]
    [DataRow("""{"enabled": true, "used": {"amount_minor": 1, "currency": "USD", "exponent": 2}, "limit": {"amount_minor": 0, "currency": "USD", "exponent": 2}}""")]
    public void ClaudeSpend_WhenSpendIsUnusable_FallsBackToExtraUsageWithoutAmounts(string spend)
    {
        var limit = Spend(spend, """{"is_enabled": true, "monthly_limit": 5000, "used_credits": 1250, "utilization": 99}""", out var source);

        limit.Should().Be(new SpendLimit { Kind = SpendLimitKind.MonthlySpend, UsedPercent = 25 });
        source.Should().Be("extra_usage");
    }

    [TestMethod]
    [DataRow("""{"is_enabled": true, "monthly_limit": null, "used_credits": null, "utilization": 31.5}""", 31.5)]
    [DataRow("""{"is_enabled": true, "monthly_limit": 0, "used_credits": 0, "utilization": 0}""", 0)]
    [DataRow("""{"is_enabled": true, "monthly_limit": 200, "used_credits": 0}""", 0)]
    public void ClaudeSpend_WhenOnlyExtraUsageIsKnown_KeepsARealZero(string extra, double expected) =>
        Spend("null", extra, out _)!.UsedPercent.Should().Be(expected);

    [TestMethod]
    [DataRow("null")]
    [DataRow("\"off\"")]
    [DataRow("""{"is_enabled": false, "monthly_limit": 100, "used_credits": 50, "utilization": 50}""")]
    [DataRow("""{"is_enabled": true, "monthly_limit": null, "used_credits": null, "utilization": null}""")]
    [DataRow("""{"is_enabled": true, "utilization": -4}""")]
    [DataRow("""{"is_enabled": "yes", "utilization": 5}""")]
    public void ClaudeSpend_WhenNothingIsKnown_IsUnknown(string extra)
    {
        Spend("null", extra, out var source).Should().BeNull();
        source.Should().Be("none");
    }

    private static SpendLimit? CreditLimit(string json) =>
        NativeLimitParser.CodexCreditLimit(JsonSerializer.Deserialize(json, NativeJsonContext.Default.CodexUsageResponse)!);

    [TestMethod]
    public void CodexCreditLimit_WhenUnderSpendControl_KeepsShareAmountsAndReset() =>
        CreditLimit($$"""
            {"spend_control": {"reached": false, "individual_limit": {"source": "member", "unit": "credits", "limit": "5000", "used": "1240",
             "remaining": "3760", "used_percent": 24, "remaining_percent": 76, "reset_after_seconds": 5, "reset_at": {{Now.AddDays(3).ToUnixTimeSeconds()}} } } }
            """).Should().Be(new SpendLimit { Kind = SpendLimitKind.MonthlyCredits, UsedPercent = 24, Used = 1240, Limit = 5000, ResetsAtUtc = Soon });

    [TestMethod]
    [DataRow("""{"individual_limit": {"remaining_percent": 40}}""", 60)]
    [DataRow("""{"individualLimit": {"remainingPercent": 40, "resetsAt": 1}}""", 60)]
    [DataRow("""{"spend_control": {"individualLimit": {"used_percent": 12.5}}}""", 12.5)]
    [DataRow("""{"spend_control": {"individual_limit": {"used": 1, "limit": 4}}}""", 25)]
    [DataRow("""{"spend_control": {"individual_limit": {"remaining_percent": 120}}}""", 0)]
    [DataRow("""{"spend_control": {"individual_limit": {"remaining_percent": null, "used": 0, "limit": 4}}}""", 0)]
    public void CodexCreditLimit_UnderEveryKnownName_ReadsTheShare(string json, double expected) => CreditLimit(json)!.UsedPercent.Should().Be(expected);

    [TestMethod]
    public void CodexCreditLimit_WhenCountedInDollars_KeepsTheCurrency() =>
        CreditLimit("""{"spend_control": {"individual_limit": {"unit": "usd", "used": 5, "limit": 20}}}""")!.Currency.Should().Be("USD");

    [TestMethod]
    [DataRow("{}")]
    [DataRow("""{"spend_control": null, "individual_limit": null}""")]
    [DataRow("""{"spend_control": "none"}""")]
    [DataRow("""{"spend_control": {"reached": false, "individual_limit": null}}""")]
    [DataRow("""{"spend_control": {"individual_limit": {}}}""")]
    [DataRow("""{"spend_control": {"individual_limit": {"remaining_percent": "lots", "used": 1, "limit": 0}}}""")]
    public void CodexCreditLimit_WhenMissingOrMalformed_IsUnknown(string json) => CreditLimit(json).Should().BeNull();

    private static string Credit(string status = "available", string type = "codex_rate_limits", string expires = "null") =>
        $$"""{"id": "synthetic", "status": "{{status}}", "reset_type": "{{type}}", "expires_at": {{expires}} }""";

    [TestMethod]
    public void CodexResetRows_KeepsOnlyUsableRows() =>
        NativeLimitParser.CodexResetRows(Parse($"[{Credit(expires: $"\"{Iso(Soon)}\"")}, {Credit()}, {Credit("redeemed")}, {Credit("redeeming")}, {Credit(type: "unknown")}, " +
            $"{Credit(expires: "\"2026-11-01T00:00:00Z\"")}, {Credit(expires: "\"whenever\"")}, null, 3, {{}}]"), Now)
            .Should().Equal(new BankedReset(BankedResetKind.Any, 1, Soon), new BankedReset(BankedResetKind.Any, 1));

    [TestMethod]
    [DataRow("null")]
    [DataRow("{}")]
    [DataRow("4")]
    public void CodexResetRows_WhenThereIsNoList_IsUnknown(string json) => NativeLimitParser.CodexResetRows(Parse(json), Now).Should().BeNull();

    [TestMethod]
    public void CodexResets_CombinesTheCountWithTheList()
    {
        BankedReset dated = new(BankedResetKind.Any, 1, Soon);

        NativeLimitParser.CodexResets(null, null).Should().BeNull();
        NativeLimitParser.CodexResets(null, [])!.Items.Should().BeEmpty();
        NativeLimitParser.CodexResets(0, null)!.Items.Should().BeEmpty();
        NativeLimitParser.CodexResets(null, [dated])!.Items.Should().Equal(dated);
        NativeLimitParser.CodexResets(1, [dated])!.Items.Should().Equal(dated);
        NativeLimitParser.CodexResets(3, [dated])!.Items.Should().Equal(dated, new BankedReset(BankedResetKind.Any, 2));
        NativeLimitParser.CodexResets(2, null)!.Items.Should().Equal(new BankedReset(BankedResetKind.Any, 2));
        NativeLimitParser.CodexResets(1, [dated, dated])!.Items.Should().Equal(new List<BankedReset> { new(BankedResetKind.Any, 1) }, "the list is older than the count");
    }

    [TestMethod]
    public void BankedResets_ComparesByContent()
    {
        BankedResets Make(int count) => new() { Items = [new(BankedResetKind.Full, count, Soon)] };

        Make(1).Should().Be(Make(1));
        Make(1).GetHashCode().Should().Be(Make(1).GetHashCode());
        Make(1).Should().NotBe(Make(2));
    }
}
