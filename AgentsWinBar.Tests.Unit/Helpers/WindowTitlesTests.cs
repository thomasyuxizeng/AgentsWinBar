using AwesomeAssertions;
using AgentsWinBar.Helpers;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class WindowTitlesTests
{
    [TestMethod]
    [DataRow("Fable only", "Fable")]
    [DataRow("  Fable only  ", "Fable")]
    [DataRow("Claude and GPT 5-hour", "External 5-hour")]
    [DataRow("Claude and GPT weekly", "External weekly")]
    [DataRow("Claude and GPT", "External")]
    // Readings saved by older versions
    [DataRow("External 5h", "External 5-hour")]
    [DataRow("External 7d", "External weekly")]
    [DataRow("Opus only", "Opus")]
    [DataRow("Fable", "Fable")]
    [DataRow("Some other window", "Some other window")]
    public void Short_KnownTitles_AreShortened(string title, string expected) =>
        WindowTitles.Short(title).Should().Be(expected);

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    public void Short_NullOrBlank_ReturnsEmpty(string? title) =>
        WindowTitles.Short(title).Should().BeEmpty();

    [TestMethod]
    [DataRow("Fable")]
    [DataRow("External 5-hour")]
    [DataRow("External weekly")]
    public void Short_AlreadyShort_IsUnchanged(string title) =>
        WindowTitles.Short(title).Should().Be(title);

    [TestMethod]
    [DataRow("Fable only", WindowAccent.Claude)]
    [DataRow("Claude and GPT weekly", WindowAccent.ClaudeAndOpenAi)]
    [DataRow("Claude and GPT 5-hour", WindowAccent.ClaudeAndOpenAi)]
    public void Short_KeepsTheProviderAccent(string title, WindowAccent expected) =>
        WindowAccents.FromTitle(WindowTitles.Short(title)).Should().Be(expected);

    [TestMethod]
    [DataRow("5-hour", "5-hour", "5-hour", "5h")]
    [DataRow("Weekly", "Weekly", "weekly", "Week")]
    [DataRow("Fable", "Fable", "Fable", "Fable")]
    [DataRow("External 5-hour", "5-hour", "External 5-hour", "Ext. 5h")]
    [DataRow("External weekly", "Weekly", "External weekly", "Ext. week")]
    public void Titles_FitWhereTheyStand(string title, string underItsHeading, string afterAProvider, string onTheStrip)
    {
        WindowTitles.InGroup(title).Should().Be(underItsHeading);
        WindowTitles.AfterProvider(title).Should().Be(afterAProvider);
        WindowTitles.Mini(title).Should().Be(onTheStrip);
    }
}
