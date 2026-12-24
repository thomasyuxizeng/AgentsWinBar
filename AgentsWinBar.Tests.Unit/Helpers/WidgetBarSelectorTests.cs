using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class WidgetBarSelectorTests
{
    private static readonly DateTime Now = new(2026, 10, 3, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>A window with the given usage and time left; defaults to a comfortable, unchanged one.</summary>
    private static UsageWindow Win(double used, int windowMinutes = 10080, double timeElapsedPercent = 50, DateTime? changedAt = null) => new()
    {
        Used = (int)used,
        Limit = 100,
        WindowMinutes = windowMinutes,
        ResetAt = Now.AddMinutes(windowMinutes * (1 - timeElapsedPercent / 100)),
        LastChangedAt = changedAt
    };

    private static ExtraUsageWindow Extra(string title, UsageWindow window) => new() { Title = title, Window = window };

    private static UsageData Claude(UsageWindow? session, UsageWindow? weekly, params ExtraUsageWindow[] extras) => new()
    {
        Provider = "claude",
        Session = session,
        Weekly = weekly,
        ExtraWindows = extras
    };

    private static string[] Labels(UsageData data) => WidgetBarSelector.Pick(data).Select(b => b.Label).ToArray();

    [TestMethod]
    public void Pick_AlwaysShowsTheFiveHourAndTheWeeklyWindow()
    {
        var data = Claude(Win(100, 300), Win(95), Extra("Fable", Win(60, timeElapsedPercent: 20, changedAt: Now)));

        WidgetBarSelector.Pick(data).Select(b => b.Window).Should().Equal(data.Session!, data.Weekly!);
        Labels(data).Should().Equal("5h", "Week");
    }

    [TestMethod]
    public void Pick_WhenAMainWindowIsMissing_AnotherFillsItsPlace()
    {
        Labels(Claude(null, Win(20), Extra("Fable", Win(5)))).Should().Equal("Week", "Fable");
        Labels(Claude(Win(10, 300), null)).Should().Equal("5h");
        Labels(Claude(null, null, Extra("A", Win(10)), Extra("B", Win(20)), Extra("C", Win(30)))).Should().HaveCount(2);
        WidgetBarSelector.Pick(new UsageData { Provider = "claude" }).Should().BeEmpty();
    }

    [TestMethod]
    public void Line_LeavesOutWhatChangesEveryMinute()
    {
        var data = Claude(Win(62, 300, 70), Win(20));
        var bar = WidgetBarSelector.Pick(data)[0];

        var line = WidgetBarSelector.Line(data, bar, Now);

        line.Percent.Should().Be("62%");
        line.ForecastPercent.Should().Be(89);
        (line.Reset + line.AtReset + line.Elapsed).Should().BeEmpty();
        line.Tip.Should().NotContain("in 1h");
    }

    [TestMethod]
    public void Line_WithoutAWindow_IsADashOrDotsWhileLoading()
    {
        WidgetBarSelector.Line(Claude(null, null), null, Now).Percent.Should().Be("—");
        WidgetBarSelector.Line(new UsageData { Provider = "claude", IsLoading = true }, null, Now).Percent.Should().Be("…");
    }

    [TestMethod]
    public void Line_KeepsTheColourOfAWindowThatHasOne()
    {
        var data = Claude(null, Win(20), Extra("Fable", Win(95)));
        var bars = WidgetBarSelector.Pick(data);

        WindowAccents.KeepsColour(WidgetBarSelector.Line(data, bars[0], Now).Accent).Should().BeFalse();
        WidgetBarSelector.Line(data, bars[1], Now).Accent.Should().Be(WindowAccent.Claude);
    }
}
