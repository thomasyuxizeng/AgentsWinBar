using AwesomeAssertions;
using AgentsWinBar.Helpers;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class WindowAccentTests
{
    [TestMethod]
    [DataRow(null, WindowAccent.None)]
    [DataRow("", WindowAccent.None)]
    [DataRow("   ", WindowAccent.None)]
    [DataRow("5-hour", WindowAccent.None)]
    [DataRow("3-hour", WindowAccent.None)]
    [DataRow("Weekly", WindowAccent.None)]
    [DataRow("External 5-hour", WindowAccent.ClaudeAndOpenAi)]
    [DataRow("Fable only", WindowAccent.Claude)]
    [DataRow("Current week (Sonnet)", WindowAccent.Claude)]
    [DataRow("Opus weekly", WindowAccent.Claude)]
    [DataRow("Claude only", WindowAccent.Claude)]
    [DataRow("GPT-5 weekly", WindowAccent.OpenAi)]
    [DataRow("Codex spark", WindowAccent.OpenAi)]
    [DataRow("Claude and GPT 5-hour", WindowAccent.ClaudeAndOpenAi)]
    [DataRow("Claude/GPT weekly", WindowAccent.ClaudeAndOpenAi)]
    [DataRow("External 5h", WindowAccent.ClaudeAndOpenAi)]
    [DataRow("External 7d", WindowAccent.ClaudeAndOpenAi)]
    [DataRow("Additional", WindowAccent.Other)]
    [DataRow("Monthly (estimated)", WindowAccent.None)]
    [DataRow("Gemini Pro", WindowAccent.Other)]
    public void FromTitle_ClassifiesByTheModelsNamed(string? title, WindowAccent expected)
    {
        WindowAccents.FromTitle(title).Should().Be(expected);
    }

    [TestMethod]
    public void FromTitle_IsCaseInsensitive()
    {
        WindowAccents.FromTitle("FABLE ONLY").Should().Be(WindowAccent.Claude);
        WindowAccents.FromTitle("claude AND gpt weekly").Should().Be(WindowAccent.ClaudeAndOpenAi);
    }

    [TestMethod]
    [DataRow(WindowAccent.None, false)]
    [DataRow(WindowAccent.Claude, true)]
    [DataRow(WindowAccent.ClaudeAndOpenAi, true)]
    [DataRow(WindowAccent.OpenAi, false)]
    [DataRow(WindowAccent.Other, false)]
    public void KeepsColour_ForFableAndTheExternalPoolOnly(WindowAccent accent, bool expected) =>
        WindowAccents.KeepsColour(accent).Should().Be(expected);
}
