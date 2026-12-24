using System.Text.Json;
using AwesomeAssertions;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Models;

[TestClass]
public class DashboardViewSettingsTests
{
    [TestMethod]
    public void Load_WhenSettingsFileHasNoDashboard_UsesProviderColumnsAndThirtyDays()
    {
        const string json = """{ "version": 1, "refreshIntervalSeconds": 120, "providers": [ { "id": "claude", "displayName": "Claude" } ] }""";

        var settings = JsonSerializer.Deserialize(json, AppJsonSerializerContext.Default.AppSettings)!;
        settings.Normalize();

        settings.Dashboard.Should().NotBeNull();
        settings.Dashboard.IsDefaultLayout.Should().BeTrue();
        settings.Dashboard.CostRangeDays.Should().Be(DashboardViewSettings.DefaultRangeDays);
    }

    [TestMethod]
    public void Load_WhenDashboardIsNull_RepairsIt()
    {
        var settings = JsonSerializer.Deserialize("""{ "dashboard": null }""", AppJsonSerializerContext.Default.AppSettings)!;
        settings.Normalize();

        settings.Dashboard.IsDefaultLayout.Should().BeTrue();
    }

    [TestMethod]
    public void SaveAndLoad_KeepsColumnsCardsHiddenAndRange()
    {
        var settings = AppSettings.GetDefaults();
        settings.Dashboard = new DashboardViewSettings
        {
            Columns = 2, CostRangeDays = 7,
            Cards = [new() { Id = "codex", Column = 0 }, new() { Id = "claude:extra", Column = 1, Hidden = true }]
        };

        var json = JsonSerializer.Serialize(settings, AppJsonSerializerContext.Default.AppSettings);
        var loaded = JsonSerializer.Deserialize(json, AppJsonSerializerContext.Default.AppSettings)!;
        loaded.Normalize();

        loaded.Dashboard.Columns.Should().Be(2);
        loaded.Dashboard.CostRangeDays.Should().Be(7);
        loaded.Dashboard.Cards.Select(c => (c.Id, c.Column, c.Hidden)).Should().Equal(("codex", 0, false), ("claude:extra", 1, true));
    }

    [TestMethod]
    public void Load_WhenTheDashboardWasSavedBeforeTheseChoicesExisted_KeepsItsCardsAndShowsEverySection()
    {
        var settings = JsonSerializer.Deserialize(
            """{ "dashboard": { "columns": 2, "costRangeDays": 7, "cards": [ { "id": "codex", "column": 1 } ] } }""", AppJsonSerializerContext.Default.AppSettings)!;
        settings.Normalize();

        settings.Dashboard.Cards.Should().ContainSingle().Which.Id.Should().Be("codex");
        (settings.Dashboard.ShowAllowances, settings.Dashboard.ShowSpend, settings.Dashboard.ShowGraphs).Should().Be((true, true, true));
        settings.Dashboard.SpendBy.Should().Be(SpendGrouping.Provider);
        settings.Dashboard.GraphsByDay.Should().BeFalse();
        settings.Dashboard.PlanPrices.Should().BeEmpty();
    }

    [TestMethod]
    public void SaveAndLoad_KeepsSectionsSplitGraphModeAndPlanPrices()
    {
        var settings = AppSettings.GetDefaults();
        settings.Dashboard = new DashboardViewSettings
        {
            ShowSpend = false, ShowGraphs = false, GraphsByDay = true, SpendBy = SpendGrouping.Day,
            PlanPrices = new() { ["claude"] = 200m, ["claude:extra"] = 19.99m }
        };

        var json = JsonSerializer.Serialize(settings, AppJsonSerializerContext.Default.AppSettings);
        var loaded = JsonSerializer.Deserialize(json, AppJsonSerializerContext.Default.AppSettings)!;
        loaded.Normalize();

        (loaded.Dashboard.ShowAllowances, loaded.Dashboard.ShowSpend, loaded.Dashboard.ShowGraphs).Should().Be((true, false, false));
        loaded.Dashboard.GraphsByDay.Should().BeTrue();
        loaded.Dashboard.SpendBy.Should().Be(SpendGrouping.Day);
        loaded.Dashboard.PlanPrices.Should().BeEquivalentTo(new Dictionary<string, decimal> { ["claude"] = 200m, ["claude:extra"] = 19.99m });
        loaded.Dashboard.IsDefaultLayout.Should().BeFalse("two sections are hidden");
    }

    [TestMethod]
    public void Normalize_KeepsOnlyUsablePlanPrices()
    {
        var view = new DashboardViewSettings
        {
            SpendBy = (SpendGrouping)9,
            PlanPrices = new() { ["Claude"] = 200, ["codex"] = 0, ["gemini"] = -5, ["openai"] = 20, ["gemini:work"] = 5_000_000 }
        };

        view.Normalize();

        view.SpendBy.Should().Be(SpendGrouping.Provider);
        view.PlanPrices.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, decimal>("claude", 200));
    }

    [TestMethod]
    public void Normalize_WhenPlanPricesAreNull_RepairsThem()
    {
        var settings = JsonSerializer.Deserialize("""{ "dashboard": { "planPrices": null, "cards": null } }""", AppJsonSerializerContext.Default.AppSettings)!;
        settings.Normalize();

        settings.Dashboard.PlanPrices.Should().BeEmpty();
        settings.Dashboard.Cards.Should().BeEmpty();
    }

    [TestMethod]
    public void Normalize_DropsUnknownAndRepeatedCardsAndLowersCase()
    {
        var view = new DashboardViewSettings
        {
            Cards =
            [
                new() { Id = "Claude" }, new() { Id = "claude", Column = 2 }, new() { Id = "openai" },
                new() { Id = "codex:extra" }, new() { Id = "" }, null!, new() { Id = "gemini:Work" }
            ]
        };

        view.Normalize();

        view.Cards.Select(c => c.Id).Should().Equal("claude", "gemini:work");
        view.Cards[0].Column.Should().Be(0);
    }

    [TestMethod]
    [DataRow(-1, 0)]
    [DataRow(0, 0)]
    [DataRow(3, 3)]
    [DataRow(4, 4)]
    [DataRow(9, 0)]
    public void Normalize_ColumnsOutsideTheRange_FallBackToProviderColumns(int columns, int expected)
    {
        var view = new DashboardViewSettings { Columns = columns };
        view.Normalize();
        view.Columns.Should().Be(expected);
    }

    [TestMethod]
    [DataRow(1, 1)]
    [DataRow(7, 7)]
    [DataRow(90, 90)]
    [DataRow(14, 30)]
    [DataRow(0, 30)]
    public void Normalize_UnknownRange_FallsBackToThirtyDays(int days, int expected)
    {
        var view = new DashboardViewSettings { CostRangeDays = days };
        view.Normalize();
        view.CostRangeDays.Should().Be(expected);
    }

    [TestMethod]
    public void Normalize_ClampsCardColumns()
    {
        var view = new DashboardViewSettings { Cards = [new() { Id = "codex", Column = 12 }, new() { Id = "claude", Column = -3 }] };
        view.Normalize();
        view.Cards.Select(c => c.Column).Should().Equal(DashboardViewSettings.MaxColumns - 1, 0);
    }
}
