using System.Text.Json;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AgentsWinBar.Services;
using AwesomeAssertions;
using Microsoft.Data.Sqlite;

namespace AgentsWinBar.Tests.Unit.Services;

[TestClass]
public class DeepSeekUsageServiceTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly Clock _clock = new();
    private readonly string _home = Directory.CreateTempSubdirectory().FullName;
    private const string Model = "deepseek/deepseek-v4.1-flash-1214";

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_home, recursive: true);

    private string Local(string path)
    {
        var file = Path.Combine(_home, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        return file;
    }

    private void Execute(string path, string sql)
    {
        using var db = new SqliteConnection($"Data Source={Local(path)};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private string Session(string provider, string used = "2026-12-28T11:00:00Z")
    {
        var id = Guid.NewGuid();
        Execute(".t3/userdata/statev2.sqlite", $$"""
            CREATE TABLE IF NOT EXISTS orchestration_v2_projection_provider_threads
                (provider_instance_id TEXT, payload_json TEXT, updated_at TEXT);
            INSERT INTO orchestration_v2_projection_provider_threads VALUES
                ('{{provider}}','{"nativeThreadRef":{"nativeId":"{{id}}" } }','{{used}}');
            """);
        return Local($".claude/projects/project/{id}.jsonl");
    }

    private string Message(string id, int input, string model = Model) => JsonSerializer.Serialize(new
    {
        type = "assistant", timestamp = _clock.Now.AddMinutes(-1),
        message = new { id, model, usage = new { input_tokens = input, cache_read_input_tokens = 100,
            cache_creation_input_tokens = 10, output_tokens = 5 } }
    });

    [TestMethod]
    public async Task GetAsync_SharedModel_UsesNativeSessionAndLastMessageUsage()
    {
        var dl = Session("claudeDlnew");
        File.WriteAllLines(dl, [Message("a", 99), Message("a", 20), Message("b", 90, "other")]);
        File.WriteAllLines(Session("claudeVercel"), [Message("a", 100)]);
        File.WriteAllLines(Session("claudeTokenharbor"), [Message("c", 4, "deepseek-v4.1-flash:free")]);
        var service = new DeepSeekUsageService(_home, _clock);
        var routes = (await service.GetAsync(default)).Routes;
        routes.Select(r => r.Route).Should().Equal(Enum.GetValues<DeepSeekRoute>());
        routes[0].Windows.Single().Measured!.Input.Should().Be(4);
        var week = routes[2].Windows.Single();
        week.Measured!.Requests.Should().Be(1);
        week.Estimate!.Used.Should().Be(37);
        week.Estimate.Allowance.Should().Be(641000);
        week.ResetUtc.Should().Be(_clock.Now.AddHours(-12).AddDays(7));
        routes[3].Windows[0].Estimate!.Used.Should().Be(.0000198m);
        File.AppendAllLines(dl, [Message("new", 10)]);
        (await service.GetAsync(default)).Routes[2].Windows.Single().Measured!.Requests.Should().Be(2);
        File.Delete(dl);
        (await service.GetAsync(default)).Routes[2].Windows.Single().Measured.Should().BeNull();
    }

    [TestMethod]
    public async Task GetAsync_Vercel_CostsEveryDayAlsoOfSessionsBeforeTheBillingMonth()
    {
        var now = _clock.Now;
        File.WriteAllLines(Session("claudeDlnew"), [Message("d", 9)]);
        File.WriteAllLines(Session("claudeVercel"), [Message("a", 1_000_000), Message("b", 1_000_000)]);
        _clock.Now = now.AddDays(-10);
        File.WriteAllLines(Session("claudeVercel", "2026-12-18T12:00:00Z"), [Message("old", 2_000_000)]);
        Session("claudeVercel", "2026-11-02T12:00:00Z");
        _clock.Now = now;
        static DateOnly Local(DateTimeOffset at) => DateOnly.FromDateTime(at.ToLocalTime().DateTime);

        var routes = (await new DeepSeekUsageService(_home, _clock).GetAsync(default)).Routes;

        var spend = routes[3].Spend!;
        // 10 written at the input's price, 100 cached and 5 of output with each message
        const decimal rest = (10 * .15m + 100 * .003m + 5 * .60m) / 1_000_000;
        spend.Days.Select(d => (d.Date, d.TotalCost, d.TotalTokens)).Should().Equal(
            (Local(now.AddDays(-10).AddMinutes(-1)), .30m + rest, 2_000_115L), (Local(now.AddMinutes(-1)), .30m + 2 * rest, 2_000_230L));
        spend.Days[0].ModelBreakdowns.Single().ModelName.Should().Be(Model);
        (spend.FirstSession, spend.Requests, spend.IsStale).Should().Be((Local(new(2026, 11, 2, 12, 0, 0, TimeSpan.Zero)), 3, false));
        // The older sessions have no part in the allowance, nor does the missing transcript of one
        (routes[3].Windows[1].Measured!.Requests, routes[3].UsageState).Should().Be((2, DeepSeekSourceState.Available));
        routes.Take(3).Should().OnlyContain(r => r.Spend == null, "their price is not known");
    }

    [TestMethod]
    public async Task GetAsync_WhenTheSessionsCannotBeRead_KeepsTheCostAsOld()
    {
        File.WriteAllLines(Session("claudeVercel"), [Message("a", 1_000_000)]);
        var service = new DeepSeekUsageService(_home, _clock);
        var known = (await service.GetAsync(default)).Routes[3].Spend!;
        File.WriteAllText(Local(".t3/userdata/statev2.sqlite"), "invalid");
        _clock.Now = _clock.Now.AddMinutes(5);

        (await service.GetAsync(default)).Routes[3].Spend.Should().Be(known with { IsStale = true });
    }

    [TestMethod]
    public async Task GetAsync_OpenCode_ExcludesOtherModelsAndErrorsAndRetainsLatestHit()
    {
        var ms = _clock.Now.ToUnixTimeMilliseconds();
        Execute(".local/share/opencode/opencode.db", $$$$"""
            CREATE TABLE session_message (type TEXT, time_created INTEGER, data TEXT);
            INSERT INTO session_message VALUES
            ('assistant',{{{{ms}}}},'{"model":{"id":"deepseek-v4.1-flash-free"},"tokens":{"input":2,"output":3,"reasoning":4,"cache":{"read":5,"write":6}}}'),
            ('assistant',{{{{ms}}}},'{"model":{"id":"other"},"tokens":{"input":77}}'),
            ('assistant',{{{{ms-7200001}}}},'{"model":{"id":"deepseek-v4.1-flash-free"},"tokens":{"input":22}}'),
            ('assistant',{{{{ms}}}},'{"model":{"id":"deepseek-v4.1-flash-free"},"error":{"type":"provider.free-limit","retryAfterMs":60000}}');
            """);
        var service = new DeepSeekUsageService(_home, _clock);
        var meter = (await service.GetAsync(default)).Routes[1];
        meter.Windows.Single().Measured.Should().Be(new DeepSeekCounts(1, 2, 5, 6, 3, 4));
        meter.BlockedUntilUtc.Should().Be(_clock.Now.AddMinutes(1));
        _clock.Now = _clock.Now.AddHours(3);
        meter = (await service.GetAsync(default)).Routes[1];
        meter.LastLimit!.HitUtc.Should().Be(_clock.Now.AddHours(-3));
        meter.BlockedUntilUtc.Should().BeNull();
        meter.Windows.Single().Measured!.Requests.Should().Be(0);
    }

    [TestMethod]
    public async Task GetAsync_NoLogs_StillReportsTrackerWithoutInventingUsage()
    {
        File.WriteAllText(Local(".claude/state/provider-limits.json"), """
            {"tokenharbor":{"at":"2026-12-28T10:00:00Z","until":"2026-12-29T10:00:00Z","reported":true},
             "vercel":{"at":"2026-12-28T11:00:00Z","until":"2026-12-28T16:00:00Z","reported":false}}
            """);
        var usage = await new DeepSeekUsageService(_home, _clock).GetAsync(default);
        usage.Routes.Should().OnlyContain(r => r.UsageState == DeepSeekSourceState.Unavailable);
        usage.Routes[0].LastLimit!.UntilEstimated.Should().BeFalse();
        usage.Routes[3].LastLimit!.UntilEstimated.Should().BeTrue();
        usage.Routes[3].Windows[1].Estimate.Should().BeNull();
    }

    [TestMethod]
    public void Build_Vercel_AnchorsWindowsAtFirstRequestAndExpiresAtBoundary()
    {
        var now = _clock.Now;
        DeepSeekRequest[] requests = new[] { -13, -9, -5, -3, -1 }.Select(h =>
            new DeepSeekRequest(now.AddHours(h), 1_000_000, 0, 0, 0)).ToArray();
        var windows = DeepSeekUsageCalculator.Build(DeepSeekRoute.Vercel, now, requests,
            DeepSeekSourceState.Available, false, null).Windows;
        windows[0].StartUtc.Should().Be(now.AddHours(-3));
        windows[0].ResetUtc.Should().Be(now.AddHours(2));
        windows[0].Estimate!.Percent.Should().Be(3);
        windows[1].Estimate!.Percent.Should().Be(.6m);
        windows[1].ResetUtc.Should().Be(now.AddHours(-4).AddMonths(1));
        windows[0].Course!(null).Select(p => (p.At, p.Percent, p.ResetUtc)).Should().Equal(
            (now.AddHours(-3), 1.5m, now.AddHours(2)), (now.AddHours(-1), 3m, now.AddHours(2)));
        windows[1].Course!(null).Select(p => (p.At, p.Percent)).Should().Equal(
            (now.AddHours(-4), 0m), (now.AddHours(-3), .3m), (now.AddHours(-1), .6m));
        DeepSeekUsageCalculator.Build(DeepSeekRoute.Vercel, now.AddHours(2), requests,
            DeepSeekSourceState.Available, false, null).Windows[0].ResetUtc.Should().BeNull();
    }

    [TestMethod]
    public void Build_Vercel_CourseHasEveryFiveHourWindowOfTheMonth()
    {
        var now = _clock.Now.AddDays(1);
        DeepSeekRequest[] requests = new[] { -26, -25, -20, -1 }.Select(h => new DeepSeekRequest(now.AddHours(h), 1_000_000, 0, 0, 0)).ToArray();
        var course = DeepSeekUsageCalculator.Build(DeepSeekRoute.Vercel, now, requests, DeepSeekSourceState.Available, false, null).Windows[0].Course!(null);
        course.Select(p => (p.Percent, p.ResetUtc)).Should().Equal(
            (1.5m, now.AddHours(-21)), (3m, now.AddHours(-21)), (1.5m, now.AddHours(-15)), (1.5m, now.AddHours(4)));
    }

    [TestMethod]
    [DataRow(DeepSeekRoute.Dlnew)]
    [DataRow(DeepSeekRoute.Vercel)]
    public void Build_CourseAfterATime_IsTheRestOfTheWholeCourse(DeepSeekRoute route)
    {
        var now = _clock.Now.AddDays(1);
        DeepSeekRequest[] requests = new[] { -30, -26, -25, -20, -1 }.Select(h => new DeepSeekRequest(now.AddHours(h), 1_000, 0, 0, 0)).ToArray();
        foreach (var course in DeepSeekUsageCalculator.Build(route, now, requests, DeepSeekSourceState.Available, false, null).Windows.Select(w => w.Course!))
        {
            var whole = course(null).ToList();
            whole.Should().HaveCountGreaterThan(3);
            foreach (var after in whole.Select(p => p.At).Append(now.AddDays(-9)))
                course(after).Should().Equal(whole.Where(p => p.At > after));
        }
    }

    [TestMethod]
    public async Task GetAsync_TranscriptChanges_ReadsTheSameAsTheFirstTime()
    {
        var path = Session("claudeDlnew");
        var service = new DeepSeekUsageService(_home, _clock);
        File.WriteAllLines(path, [Message("a", 1), Message("b", 2)]);
        await Reads(2, 3);
        File.AppendAllText(path, Message("c", 4)[..^20]);
        await Reads(2, 3, DeepSeekSourceState.Partial);
        File.AppendAllText(path, Message("c", 4)[^20..]);
        await Reads(3, 7);
        File.AppendAllText(path, "\n" + Message("a", 11) + "\n");
        await Reads(3, 17);
        File.WriteAllLines(path, Enumerable.Range(0, 9).Select(i => Message("new" + i, 1)));
        await Reads(9, 9);
        File.WriteAllLines(path, [Message("a", 1)]);
        await Reads(1, 1);

        async Task Reads(long requests, long input, DeepSeekSourceState state = DeepSeekSourceState.Available)
        {
            foreach (var reader in new[] { service, new DeepSeekUsageService(_home, _clock) })
            {
                var meter = (await reader.GetAsync(default)).Routes[2];
                (meter.Windows.Single().Measured!.Requests, meter.Windows.Single().Measured!.Input, meter.UsageState).Should().Be((requests, input, state));
            }
        }
    }

    [TestMethod]
    public async Task GetAsync_LineLongerThanABlock_IsReadWhole()
    {
        var path = Session("claudeDlnew");
        File.WriteAllLines(path, [Message("a", 1), new string('x', 300_000) + Model, Message("b", 2)]);
        var service = new DeepSeekUsageService(_home, _clock);
        (await service.GetAsync(default)).Routes[2].UsageState.Should().Be(DeepSeekSourceState.Partial);
        File.AppendAllLines(path, [Message("c", 4).Replace("\"type\"", $"\"text\":\"{new string('x', 300_000)}\",\"type\"")]);
        (await service.GetAsync(default)).Routes[2].Windows.Single().Measured!.Input.Should().Be(7);
    }

    [TestMethod]
    public async Task GetAsync_AfterARestart_KnowsUnchangedTranscriptsFromTheIndex()
    {
        var path = Session("claudeDlnew");
        var index = Local("data/index.bin");
        File.WriteAllLines(path, [Message("a", 10), Message("b", 20)]);
        (await Input()).Should().Be(30);
        // Same size and time: only a whole read could tell
        var written = File.GetLastWriteTimeUtc(path);
        File.WriteAllLines(path, [Message("a", 10), Message("b", 50)]);
        File.SetLastWriteTimeUtc(path, written);
        (await Input()).Should().Be(30);
        File.AppendAllLines(path, [Message("c", 5)]);
        (await Input()).Should().Be(65, "the end of what was known is not the same any more");
        (await Input()).Should().Be(65);

        File.WriteAllBytes(index, File.ReadAllBytes(index)[..^1]);
        (await Input()).Should().Be(65);
        File.WriteAllText(index, "damaged, and long enough to be one");
        (await Input()).Should().Be(65);

        async Task<long> Input() => (await new DeepSeekUsageService(_home, _clock, null, index) { SaveAfterBytes = 0 }.GetAsync(default))
            .Routes[2].Windows.Single().Measured!.Input;
    }

    [TestMethod]
    public async Task GetAsync_LittleNewText_LeavesTheIndex()
    {
        File.WriteAllLines(Session("claudeDlnew"), [Message("a", 10)]);
        var index = Local("data/index.bin");
        await new DeepSeekUsageService(_home, _clock, null, index).GetAsync(default);
        File.Exists(index).Should().BeFalse();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task GetAsync_DatabasesWrittenToOrTimePassed_FollowsThem(bool writtenLongAgo)
    {
        string[] databases = [Local(".t3/userdata/statev2.sqlite"), Local(".local/share/opencode/opencode.db")];
        File.WriteAllLines(Session("claudeDlnew"), [Message("a", 1)]);
        Execute(".local/share/opencode/opencode.db", "CREATE TABLE session_message (type TEXT, time_created INTEGER, data TEXT);");
        if (writtenLongAgo) foreach (var path in databases) File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-1));
        var service = new DeepSeekUsageService(_home, _clock);
        await Reads(0, 1);
        if (writtenLongAgo)
        {
            // Not opened again, so a lock does not matter
            var locks = databases.Select(path => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)).ToList();
            await Reads(0, 1);
            locks.ForEach(l => l.Dispose());
        }
        File.WriteAllLines(Session("claudeDlnew"), [Message("b", 1)]);
        Execute(".local/share/opencode/opencode.db", $$$"""
            INSERT INTO session_message VALUES
            ('assistant',{{{_clock.Now.ToUnixTimeMilliseconds()}}},'{"model":{"id":"deepseek-v4.1-flash-free"},"tokens":{"input":2}}');
            """);
        await Reads(1, 2);
        _clock.Now = _clock.Now.AddHours(3);
        await Reads(0, 2);
        // The sessions were last used more than a week ago
        _clock.Now = _clock.Now.AddDays(8);
        await Reads(0, null);

        async Task Reads(long openCode, long? dlnew)
        {
            var routes = (await service.GetAsync(default)).Routes;
            routes[1].Windows.Single().Measured!.Requests.Should().Be(openCode);
            routes[2].Windows.Single().Measured?.Requests.Should().Be(dlnew);
            routes[2].UsageState.Should().Be(dlnew == null ? DeepSeekSourceState.Unavailable : DeepSeekSourceState.Available);
        }
    }

    [TestMethod]
    public async Task GetAsync_BrokenInputs_IsolatesFailuresAndMarksPartialCounts()
    {
        File.WriteAllLines(Session("claudeDlnew"), [Message("ok", 2), "{\"" + Model]);
        File.WriteAllText(Local(".claude/state/provider-limits.json"), "{");
        File.WriteAllText(Local(".local/share/opencode/opencode.db"), "invalid");
        var usage = await new DeepSeekUsageService(_home, _clock).GetAsync(default);
        usage.Routes[1].UsageState.Should().Be(DeepSeekSourceState.Unavailable);
        usage.Routes[2].UsageState.Should().Be(DeepSeekSourceState.Partial);
        usage.Routes[2].LimitSourceAvailable.Should().BeFalse();
        usage.Routes[2].Windows.Single().Measured!.Requests.Should().Be(1);
    }

    [TestMethod]
    public async Task GetAsync_OpenCodeMissingRetry_UsesEstimatedCooldown()
    {
        Execute(".local/share/opencode/opencode.db", $$$"""
            CREATE TABLE session_message (type TEXT, time_created INTEGER, data TEXT);
            INSERT INTO session_message VALUES
            ('assistant',{{{_clock.Now.ToUnixTimeMilliseconds()}}},'{"model":{"id":"deepseek-v4.1-flash-free"},"error":{"type":"provider.free-limit"}}');
            """);
        var meter = (await new DeepSeekUsageService(_home, _clock).GetAsync(default)).Routes[1];
        meter.LastLimit!.UntilEstimated.Should().BeTrue();
        meter.BlockedUntilUtc.Should().Be(_clock.Now.AddMinutes(75));
    }

    [TestMethod]
    public void Build_TokenHarbor_AlignsCountsToReportedReset()
    {
        var now = _clock.Now;
        var hit = new DeepSeekLimit(now.AddHours(-1), now.AddDays(2), false);
        DeepSeekRequest[] rows = [new(now.AddDays(-6), 10, 0, 0, 0), new(now.AddDays(-5), 20, 0, 0, 0)];
        var window = DeepSeekUsageCalculator.Build(DeepSeekRoute.TokenHarbor, now, rows,
            DeepSeekSourceState.Available, true, hit).Windows.Single();
        window.StartUtc.Should().Be(now.AddDays(-5));
        window.Measured!.Input.Should().Be(20);
        window.Estimate.Should().BeNull();
    }
}
