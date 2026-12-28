using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class MiniDisplaySelectionTests
{
    private sealed record Reading(string Provider, string? AccountId);

    // Main reading first in each provider's group, as MainViewModel lists them
    private static readonly Reading[] Readings =
        [new("claude", null), new("claude", "extra"), new("codex", null), new("gemini", null), new("gemini", "work")];

    private static List<ProviderConfig> Configs() =>
    [
        new() { Id = "claude", AdditionalAccounts = [new("extra", "Extra", @"C:\profiles\extra")] },
        new() { Id = "codex" },
        new() { Id = "gemini", AdditionalAccounts = [new("work", "Work", @"C:\profiles\work")] }
    ];

    private static IReadOnlyList<Reading> Pick(IEnumerable<ProviderConfig> configs, MiniDisplay display) =>
        MiniDisplaySelection.Pick(Readings, r => r.Provider, r => r.AccountId, configs, display);

    [TestMethod]
    public void Pick_WhenNothingIsChosen_ShowsEachMainAccountInOrder()
    {
        Pick(Configs(), MiniDisplay.Strip).Should().Equal(Readings[0], Readings[2], Readings[3]);
    }

    [TestMethod]
    public void Pick_WhenAnAccountIsChosenForOneDisplay_ShowsItOnlyThere()
    {
        var configs = Configs();
        configs[0].SetMiniDisplay(MiniDisplay.Overlay, MiniDisplayChoice.Account("extra"));

        Pick(configs, MiniDisplay.Overlay).Should().Equal(Readings[1], Readings[2], Readings[3]);
        Pick(configs, MiniDisplay.Strip).Should().Equal(Readings[0], Readings[2], Readings[3]);
    }

    [TestMethod]
    public void Pick_WhenAProviderIsSetToNone_LeavesItOff()
    {
        var configs = Configs();
        configs[1].SetMiniDisplay(MiniDisplay.Strip, MiniDisplayChoice.None);
        configs[2].SetMiniDisplay(MiniDisplay.Strip, MiniDisplayChoice.Account("work"));

        Pick(configs, MiniDisplay.Strip).Should().Equal(Readings[0], Readings[4]);
    }

    [TestMethod]
    public void Pick_WhenTheChosenAccountHasNoReading_ShowsTheMainAccount()
    {
        var configs = Configs();
        configs[0].SetMiniDisplay(MiniDisplay.Strip, MiniDisplayChoice.Account("gone"));

        Pick(configs, MiniDisplay.Strip)[0].Should().Be(Readings[0]);
    }

    [TestMethod]
    public void Pick_WhenAProviderHasNoSettings_ShowsTheMainAccount()
    {
        Pick([], MiniDisplay.Overlay).Should().Equal(Readings[0], Readings[2], Readings[3]);
    }

    [TestMethod]
    public void Pick_WhenEveryProviderIsSetToNone_ShowsNothing()
    {
        var configs = Configs();
        foreach (var config in configs) config.SetMiniDisplay(MiniDisplay.Overlay, MiniDisplayChoice.None);

        Pick(configs, MiniDisplay.Overlay).Should().BeEmpty();
        Pick(configs, MiniDisplay.Strip).Should().HaveCount(3);
    }

    [TestMethod]
    [DataRow("Uni,Uno", "Ui,Uo")]
    [DataRow("Work,Home", "W,H")]
    [DataRow("Work,work 2", "W1,W2")]
    [DataRow("Uni 1,Uni 2,Uni 3", "U1,U2,U3")]
    [DataRow("Same,Same", "S1,S2")]
    public void AccountMarks_WhenAccountsShareAnInitial_SetsThemApart(string labels, string expected)
    {
        var marks = MiniDisplaySelection.AccountMarks(labels.Split(',').Select((label, i) => ($"{i}", label)));

        string.Join(',', marks.OrderBy(m => m.Key).Select(m => m.Value)).Should().Be(expected);
        marks.Values.Should().OnlyHaveUniqueItems();
    }

    [TestMethod]
    [DataRow(null, "")]
    [DataRow("  ", "")]
    [DataRow("Extra", "E")]
    [DataRow(" work", "W")]
    [DataRow("🎓 Uni", "🎓")]
    public void AccountMarks_ForOneAccount_IsTheLabelsInitial(string? label, string expected)
    {
        MiniDisplaySelection.AccountMarks([("a", label!)])["a"].Should().Be(expected);
    }

    [TestMethod]
    [DataRow("", false)]
    [DataRow("W", false)]
    [DataRow("🎓", false)]
    [DataRow("Ui", true)]
    public void IsLongMark_CountsVisibleCharacters(string mark, bool expected) =>
        MiniDisplaySelection.IsLongMark(mark).Should().Be(expected);

    [TestMethod]
    public void HasContent_WhenOnlyDisabledProvidersAreShown_IsFalse()
    {
        var settings = new AppSettings { Providers = Configs() };
        MiniDisplaySelection.HasContent(settings, MiniDisplay.Strip).Should().BeTrue();

        settings.Providers[0].SetMiniDisplay(MiniDisplay.Strip, MiniDisplayChoice.None);
        settings.Providers[1].SetMiniDisplay(MiniDisplay.Strip, MiniDisplayChoice.None);
        settings.Providers[2].IsEnabled = false;

        MiniDisplaySelection.HasContent(settings, MiniDisplay.Strip).Should().BeFalse();
        settings.DeepSeek.Set(DeepSeekPlace.Strip, DeepSeekRoute.Vercel, true);
        MiniDisplaySelection.HasContent(settings, MiniDisplay.Strip).Should().BeTrue();
        MiniDisplaySelection.HasContent(settings, MiniDisplay.Overlay).Should().BeTrue();
    }
}
