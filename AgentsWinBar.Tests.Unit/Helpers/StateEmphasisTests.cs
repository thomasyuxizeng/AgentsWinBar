using AgentsWinBar.Helpers;
using AgentsWinBar.Models;
using AwesomeAssertions;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class StateEmphasisTests
{
    [TestMethod]
    [DataRow(PaceMark.RunsOut, 0, StateEmphasis.Chip)]
    [DataRow(PaceMark.RunsOut, 60, StateEmphasis.Chip)]
    [DataRow(PaceMark.RunsOut, 60.1, StateEmphasis.Caution)]
    [DataRow(PaceMark.RunsOut, 720, StateEmphasis.Caution)]
    [DataRow(PaceMark.RunsOut, 720.1, StateEmphasis.Plain)]
    [DataRow(PaceMark.RunsOut, 5 * 1440, StateEmphasis.Plain)]
    [DataRow(PaceMark.AtLimit, 0, StateEmphasis.Critical)]
    [DataRow(PaceMark.Forecast, 0, StateEmphasis.Plain)]
    [DataRow(PaceMark.None, 0, StateEmphasis.Plain)]
    public void For_FillsAChipOnlyForALimitWithinTheHour(PaceMark mark, double minutesToLimit, StateEmphasis expected) =>
        ChipRule.For(mark, minutesToLimit).Should().Be(expected);

    [TestMethod]
    [DataRow(PaceKind.WillRunOut, 60, true)]
    [DataRow(PaceKind.WillRunOut, 61, false)]
    [DataRow(PaceKind.OnTrack, 0, false)]
    [DataRow(PaceKind.LimitReached, 0, false)]
    public void RunsOutSoon_NeedsAForecastThatRunsOut(PaceKind kind, double minutesToLimit, bool expected) =>
        ChipRule.RunsOutSoon(new PaceProjection(kind, MinutesToLimit: minutesToLimit)).Should().Be(expected);

    [TestMethod]
    public void WindowLine_OnTheOwnersBusyDay_HasOneChip()
    {
        var now = new DateTime(2026, 12, 25, 4, 0, 0, DateTimeKind.Utc);
        // Percent used, window length and minutes to the limit, as seen on the dashboard
        (double Used, int Window, double OutIn)[] seen =
            [(89, 300, 32), (21, 10080, 19 * 60), (12, 10080, 38 * 60), (93, 10080, 511), (69, 10080, 22 * 60), (27, 10080, 119 * 60)];

        var shown = seen.Select(s =>
        {
            var elapsed = s.OutIn * s.Used / (100 - s.Used);
            return WindowLine.For("Weekly", new UsageWindow { ReportedPercent = s.Used, WindowMinutes = s.Window, ResetAt = now.AddMinutes(s.Window - elapsed) }, now).Emphasis;
        });

        shown.Should().Equal(StateEmphasis.Chip, StateEmphasis.Plain, StateEmphasis.Plain, StateEmphasis.Caution, StateEmphasis.Plain, StateEmphasis.Plain);
    }
}
