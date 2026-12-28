using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class GraphVisibilityTests
{
    [TestMethod]
    public void TrySet_WhenAdditionalAccount_KeepsItOnThatAccount()
    {
        var gemini = new ProviderConfig { Id = "gemini", AdditionalAccounts = [new ProviderAccount("work", "Work", @"C:\work")] };

        GraphVisibility.TrySet([gemini], "gemini:work", false).Should().BeTrue();
        GraphVisibility.TrySet([gemini], "gemini:work", false).Should().BeFalse();

        gemini.AdditionalAccounts.Single().ShowGraphs.Should().BeFalse();
        gemini.ShowGraphs.Should().BeTrue();
        GraphVisibility.HiddenIds([gemini]).Should().Equal("gemini:work");
        GraphVisibility.TrySet([gemini], "gemini:other", false).Should().BeFalse();
    }

    [TestMethod]
    public void TrySet_SameIdOnClaudeAndGemini_OnlyChangesSelectedAccount()
    {
        var work = new ProviderAccount("work", "Work", @"C:\work");
        var providers = new[] { new ProviderConfig { Id = "gemini", AdditionalAccounts = [work] },
            new ProviderConfig { Id = "claude", AdditionalAccounts = [work] } };

        GraphVisibility.TrySet(providers, "claude:work", false).Should().BeTrue();
        GraphVisibility.HiddenIds(providers).Should().Equal("claude:work");
        providers[0].AdditionalAccounts.Single().ShowGraphs.Should().BeTrue();
        providers[1].ShowGraphs.Should().BeTrue();
        GraphVisibility.TrySet(providers, "claude:work", true).Should().BeTrue();
        GraphVisibility.HiddenIds(providers).Should().BeEmpty();
    }

    [TestMethod]
    public void TrySet_WhenDeepSeekRoute_KeepsItWithTheRoutes()
    {
        var settings = new AppSettings();
        GraphVisibility.TrySet(settings, "deepseek:vercel", false).Should().BeTrue();
        GraphVisibility.TrySet(settings, "deepseek:vercel", false).Should().BeFalse();
        GraphVisibility.HiddenIds(settings).Should().Equal("deepseek:vercel");
        settings.DeepSeek.Copy().HiddenGraphs.Should().Equal(DeepSeekRoute.Vercel);
        GraphVisibility.TrySet(settings, "deepseek:vercel", true).Should().BeTrue();
        GraphVisibility.HiddenIds(settings).Should().BeEmpty();
        GraphVisibility.TrySet(settings, "deepseek:other", false).Should().BeFalse();
    }

    private static List<ProviderConfig> Providers() =>
        [new() { Id = "claude" }, new() { Id = "codex", ShowGraphs = false }, new() { Id = "gemini" }];

    [TestMethod]
    public void HiddenIds_WhenSomeSwitchedOff_ReturnsOnlyThose()
    {
        GraphVisibility.HiddenIds(Providers()).Should().Equal("codex");
    }

    [TestMethod]
    public void HiddenIds_WhenNullOrAllOn_ReturnsEmpty()
    {
        GraphVisibility.HiddenIds((List<ProviderConfig>?)null).Should().BeEmpty();
        GraphVisibility.HiddenIds(ProviderConfig.GetDefaults()).Should().BeEmpty();
    }

    [TestMethod]
    public void TrySet_WhenChanged_UpdatesTheProviderAndReturnsTrue()
    {
        var providers = Providers();
        GraphVisibility.TrySet(providers, "CLAUDE", visible: false).Should().BeTrue();
        providers[0].ShowGraphs.Should().BeFalse();
        GraphVisibility.TrySet(providers, "codex", visible: true).Should().BeTrue();
        GraphVisibility.HiddenIds(providers).Should().Equal("claude");
    }

    [TestMethod]
    public void TrySet_WhenUnchangedOrUnknown_ReturnsFalse()
    {
        var providers = Providers();
        GraphVisibility.TrySet(providers, "claude", visible: true).Should().BeFalse();
        GraphVisibility.TrySet(providers, "unknown", visible: false).Should().BeFalse();
        GraphVisibility.TrySet((List<ProviderConfig>?)null, "claude", visible: false).Should().BeFalse();
        GraphVisibility.HiddenIds(providers).Should().Equal("codex");
    }
}
