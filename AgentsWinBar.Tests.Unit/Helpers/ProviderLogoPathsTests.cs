using AwesomeAssertions;
using AgentsWinBar.Helpers;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class ProviderLogoPathsTests
{
    [TestMethod]
    public void Get_WhenClassicChosen_ReturnsTheClassicCodexAndGeminiMarks()
    {
        ProviderLogoPaths.Get("codex", classic: true).Should().NotBe(ProviderLogoPaths.Get("codex", classic: false));
        ProviderLogoPaths.Get("gemini", classic: true).Should().NotBe(ProviderLogoPaths.Get("gemini", classic: false));
        ProviderLogoPaths.Get("claude", classic: true).Should().Be(ProviderLogoPaths.Get("claude", classic: false));
    }

    [TestMethod]
    public void Get_WhenDeepSeek_IsTheSameMarkInBothSets() =>
        ProviderLogoPaths.Get("deepseek", classic: true).Should().Be(ProviderLogoPaths.Get("deepseek", classic: false)).And.NotBe(ProviderLogoPaths.Default);

    [TestMethod]
    public void Get_WhenUnknownProvider_ReturnsCircle()
    {
        ProviderLogoPaths.Get("other", classic: false).Should().Be(ProviderLogoPaths.Default);
        ProviderLogoPaths.Get(null, classic: true).Should().Be(ProviderLogoPaths.Default);
    }

    [TestMethod]
    public void Get_CurrentMarks_HaveNoPackedArcFlags()
    {
        // The XAML path parser needs arc flags written out ("0 1 3.046", not "013.046")
        foreach (var id in new[] { "codex", "gemini", "deepseek" })
            ProviderLogoPaths.Get(id, classic: false).Should().NotMatchRegex(@"[aA][^a-zA-Z]*\s[01][01]\d");
    }

    [TestMethod]
    public void Get_CurrentCodexMark_StartsAtZero()
    {
        // Absolute points only, so every number is a coordinate; a negative one would be drawn outside the icon's box
        var path = ProviderLogoPaths.Get("codex", classic: false);
        path.Should().NotMatchRegex("[a-y]").And.NotContain("-");
    }
}
