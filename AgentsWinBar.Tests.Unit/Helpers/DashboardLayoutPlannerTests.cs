using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class DashboardLayoutPlannerTests
{
    /// <summary>The owner's accounts in the order the app lists them: each provider's main account first.</summary>
    private static readonly string[] Cards = ["claude", "claude:extra", "codex", "gemini", "gemini:extra"];

    private static string[][] Ids(IReadOnlyList<IReadOnlyList<DashboardCardSlot>> columns) =>
        columns.Select(c => c.Select(s => s.Id).ToArray()).ToArray();

    [TestMethod]
    public void Columns_WhenDefault_GivesEachProviderItsOwnColumnClaudeCodexGemini()
    {
        var columns = DashboardLayoutPlanner.Columns(new DashboardViewSettings(), Cards);

        Ids(columns).Should().BeEquivalentTo(new[]
        {
            new[] { "claude", "claude:extra" }, new[] { "codex" }, new[] { "gemini", "gemini:extra" }
        }, o => o.WithStrictOrdering());
        columns.SelectMany(c => c).Should().OnlyContain(s => !s.Hidden);
    }

    [TestMethod]
    public void Columns_WhenProvidersListedOutOfOrder_StillPutsClaudeLeftAndGeminiRight()
    {
        var columns = DashboardLayoutPlanner.Columns(null, ["gemini", "codex", "claude"]);

        Ids(columns).Select(c => c.Single()).Should().Equal("claude", "codex", "gemini");
    }

    [TestMethod]
    public void Columns_WhenAProviderIsOff_UsesOneColumnPerProviderThatIsOn()
    {
        var columns = DashboardLayoutPlanner.Columns(new DashboardViewSettings(), ["claude", "gemini", "gemini:extra"]);

        Ids(columns).Should().HaveCount(2);
        Ids(columns)[1].Should().Equal("gemini", "gemini:extra");
    }

    [TestMethod]
    public void Columns_WhenNoCards_ReturnsOneEmptyColumn()
    {
        DashboardLayoutPlanner.Columns(new DashboardViewSettings(), []).Should().ContainSingle().Which.Should().BeEmpty();
    }

    [TestMethod]
    public void Columns_WhenSavedLayout_KeepsSavedColumnsOrderAndHiddenCards()
    {
        var view = new DashboardViewSettings
        {
            Columns = 2,
            Cards =
            [
                new() { Id = "codex", Column = 0 }, new() { Id = "claude", Column = 0 },
                new() { Id = "gemini", Column = 1 }, new() { Id = "claude:extra", Column = 1, Hidden = true },
                new() { Id = "gemini:extra", Column = 1 }
            ]
        };

        var columns = DashboardLayoutPlanner.Columns(view, Cards);

        Ids(columns).Should().BeEquivalentTo(new[]
        {
            new[] { "codex", "claude" }, new[] { "gemini", "claude:extra", "gemini:extra" }
        }, o => o.WithStrictOrdering());
        columns[1][1].Hidden.Should().BeTrue();
    }

    [TestMethod]
    public void Columns_WhenANewAccountAppears_PutsItUnderItsProvidersLastCard()
    {
        var view = new DashboardViewSettings
        {
            Columns = 2,
            Cards = [new() { Id = "gemini", Column = 0 }, new() { Id = "claude", Column = 0 }, new() { Id = "codex", Column = 1 }]
        };

        var columns = DashboardLayoutPlanner.Columns(view, ["claude", "codex", "gemini", "gemini:new"]);

        Ids(columns)[0].Should().Equal("gemini", "gemini:new", "claude");
    }

    [TestMethod]
    public void Columns_WhenANewAccountsProviderHasNoPlacedCard_PutsItInItsProvidersDefaultColumn()
    {
        var view = new DashboardViewSettings { Columns = 3, Cards = [new() { Id = "codex", Column = 0 }] };

        var columns = DashboardLayoutPlanner.Columns(view, ["codex", "gemini"]);

        // Gemini is the second provider present, so its default column is the second
        Ids(columns)[1].Should().Equal("gemini");
    }

    [TestMethod]
    public void Columns_WhenAnAccountWasRemoved_DropsItsSavedPlace()
    {
        var view = new DashboardViewSettings
        {
            Columns = 1, Cards = [new() { Id = "claude:old", Column = 0 }, new() { Id = "claude", Column = 0 }]
        };

        Ids(DashboardLayoutPlanner.Columns(view, ["claude"]))[0].Should().Equal("claude");
    }

    [TestMethod]
    public void Columns_WhenSavedColumnIsBeyondTheCount_UsesTheLastColumn()
    {
        var view = new DashboardViewSettings { Columns = 2, Cards = [new() { Id = "claude", Column = 3 }] };

        Ids(DashboardLayoutPlanner.Columns(view, ["claude"]))[1].Should().Equal("claude");
    }

    [TestMethod]
    public void Fit_WhenEveryColumnFits_KeepsColumnsAndLeavesOutHiddenAndEmpty()
    {
        IReadOnlyList<IReadOnlyList<DashboardCardSlot>> layout =
        [
            [new("claude", false), new("claude:extra", true)], [], [new("gemini", false)]
        ];

        var drawn = DashboardLayoutPlanner.Fit(layout, 3);

        drawn.Should().HaveCount(2);
        drawn[0].Should().Equal("claude");
        drawn[1].Should().Equal("gemini");
    }

    [TestMethod]
    public void Fit_WhenNarrow_KeepsEachProvidersCardsTogetherInTheShortestColumn()
    {
        var layout = DashboardLayoutPlanner.Columns(null, Cards);
        var heights = new Dictionary<string, double>
        {
            ["claude"] = 700, ["claude:extra"] = 300, ["codex"] = 400, ["gemini"] = 500, ["gemini:extra"] = 300
        };

        var drawn = DashboardLayoutPlanner.Fit(layout, 2, id => heights[id]);

        drawn[0].Should().Equal("claude", "claude:extra");
        drawn[1].Should().Equal("codex", "gemini", "gemini:extra");
    }

    [TestMethod]
    public void Fit_WhenOneColumn_StacksInLayoutOrder()
    {
        DashboardLayoutPlanner.Fit(DashboardLayoutPlanner.Columns(null, Cards), 1).Single()
            .Should().Equal(Cards);
    }

    [TestMethod]
    public void Move_ToAnotherColumn_SavesTheWholeArrangementWithAFixedColumnCount()
    {
        var view = new DashboardViewSettings();

        DashboardLayoutPlanner.Move(view, Cards, "gemini:extra", 1, 0).Should().BeTrue();

        view.Columns.Should().Be(3);
        view.Cards.Select(c => (c.Id, c.Column)).Should().Equal(
            ("claude", 0), ("claude:extra", 0), ("gemini:extra", 1), ("codex", 1), ("gemini", 2));
    }

    [TestMethod]
    public void Move_DownWithinAColumn_CountsTheIndexBeforeTheCardIsTakenOut()
    {
        var view = new DashboardViewSettings();

        // Dropped below "claude:extra" (index 2 in the column as drawn, card still in place)
        DashboardLayoutPlanner.Move(view, Cards, "claude", 0, 2).Should().BeTrue();

        Ids(DashboardLayoutPlanner.Columns(view, Cards))[0].Should().Equal("claude:extra", "claude");
    }

    [TestMethod]
    public void Move_ToWhereItAlreadyIs_ChangesNothing()
    {
        var view = new DashboardViewSettings();

        DashboardLayoutPlanner.Move(view, Cards, "claude", 0, 0).Should().BeFalse();
        DashboardLayoutPlanner.Move(view, Cards, "claude", 0, 1).Should().BeFalse();

        view.IsDefaultLayout.Should().BeTrue();
    }

    [TestMethod]
    public void Move_WhenCardUnknown_ReturnsFalse()
    {
        DashboardLayoutPlanner.Move(new DashboardViewSettings(), Cards, "claude:gone", 0, 0).Should().BeFalse();
    }

    [TestMethod]
    public void MoveBeside_PutsTheCardNextToTheOther_WhereverThatIs()
    {
        var view = new DashboardViewSettings();

        DashboardLayoutPlanner.MoveBeside(view, Cards, "claude:extra", "codex", below: true).Should().BeTrue();
        DashboardLayoutPlanner.MoveBeside(view, Cards, "gemini:extra", "claude", below: false).Should().BeTrue();

        Ids(DashboardLayoutPlanner.Columns(view, Cards)).Should().BeEquivalentTo(new[]
        {
            new[] { "gemini:extra", "claude" }, new[] { "codex", "claude:extra" }, new[] { "gemini" }
        }, o => o.WithStrictOrdering());
    }

    [TestMethod]
    public void MoveBeside_WithAHiddenCardInBetween_LandsRightNextToTheVisibleOne()
    {
        var view = new DashboardViewSettings();
        DashboardLayoutPlanner.SetHidden(view, Cards, "claude:extra", true);

        DashboardLayoutPlanner.MoveBeside(view, Cards, "codex", "claude", below: true).Should().BeTrue();

        Ids(DashboardLayoutPlanner.Columns(view, Cards))[0].Should().Equal("claude", "codex", "claude:extra");
    }

    [TestMethod]
    public void MoveBeside_ItselfItsNeighbourOrAnUnknownCard_ChangesNothing()
    {
        var view = new DashboardViewSettings();

        DashboardLayoutPlanner.MoveBeside(view, Cards, "claude", "claude", below: true).Should().BeFalse();
        DashboardLayoutPlanner.MoveBeside(view, Cards, "claude:extra", "claude", below: true).Should().BeFalse();
        DashboardLayoutPlanner.MoveBeside(view, Cards, "claude", "claude:gone", below: true).Should().BeFalse();
        view.IsDefaultLayout.Should().BeTrue();
    }

    [TestMethod]
    public void SetHidden_KeepsThePlaceSoShowingPutsItBack()
    {
        var view = new DashboardViewSettings();

        DashboardLayoutPlanner.SetHidden(view, Cards, "codex", true).Should().BeTrue();
        DashboardLayoutPlanner.Fit(DashboardLayoutPlanner.Columns(view, Cards), 3).SelectMany(c => c).Should().NotContain("codex");
        DashboardLayoutPlanner.SetHidden(view, Cards, "codex", false).Should().BeTrue();

        Ids(DashboardLayoutPlanner.Columns(view, Cards))[1].Should().Equal("codex");
        DashboardLayoutPlanner.SetHidden(view, Cards, "codex", false).Should().BeFalse();
    }

    [TestMethod]
    public void SetColumnCount_Fewer_MovesCardsOfRemovedColumnsToTheLastInOrder()
    {
        var view = new DashboardViewSettings();

        DashboardLayoutPlanner.SetColumnCount(view, Cards, 1).Should().BeTrue();

        view.Columns.Should().Be(1);
        Ids(DashboardLayoutPlanner.Columns(view, Cards)).Single().Should().Equal(Cards);
    }

    [TestMethod]
    public void SetColumnCount_More_AddsEmptyColumns()
    {
        var view = new DashboardViewSettings();

        DashboardLayoutPlanner.SetColumnCount(view, Cards, 4).Should().BeTrue();

        var columns = DashboardLayoutPlanner.Columns(view, Cards);
        columns.Should().HaveCount(4);
        columns[3].Should().BeEmpty();
    }

    [TestMethod]
    public void Reset_ClearsArrangementButKeepsPeriodSplitAndPrices()
    {
        var view = new DashboardViewSettings
        {
            CostRangeDays = 7, SpendBy = SpendGrouping.Model, AccountPlans = { ["claude"] = new() { CustomPrice = 200 } }, ShowSpend = false, ShowGraphs = false, ShowAllowances = false
        };
        DashboardLayoutPlanner.SetHidden(view, Cards, "codex", true);

        DashboardLayoutPlanner.Reset(view).Should().BeTrue();

        view.IsDefaultLayout.Should().BeTrue();
        (view.ShowAllowances, view.ShowSpend, view.ShowGraphs).Should().Be((true, true, true));
        view.CostRangeDays.Should().Be(7);
        view.SpendBy.Should().Be(SpendGrouping.Model);
        view.AccountPlans.Should().ContainKey("claude");
        DashboardLayoutPlanner.Reset(view).Should().BeFalse();
    }

    [TestMethod]
    public void Save_KeepsSavedCardsThatAreAbsentNow_SoARemovedAccountComesBack()
    {
        var view = new DashboardViewSettings { Columns = 2, Cards = [new() { Id = "gemini:extra", Column = 0 }] };

        DashboardLayoutPlanner.Move(view, ["claude", "gemini"], "gemini", 0, 0);

        view.Cards.Select(c => c.Id).Should().Contain("gemini:extra");
        Ids(DashboardLayoutPlanner.Columns(view, ["claude", "gemini", "gemini:extra"]))[0].Should().Contain("gemini:extra");
    }

    [TestMethod]
    [DataRow("claude", "claude")]
    [DataRow("Gemini:Work", "gemini")]
    [DataRow("codex", "codex")]
    public void BaseProvider_ReturnsTheProviderPart(string id, string expected) =>
        DashboardLayoutPlanner.BaseProvider(id).Should().Be(expected);
}
