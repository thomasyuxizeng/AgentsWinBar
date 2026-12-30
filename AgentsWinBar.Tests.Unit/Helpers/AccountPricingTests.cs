using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class AccountPricingTests
{
    private static DashboardProvider Account(string id, string? plan) => new() { Id = id, DisplayName = id, Plan = plan };

    private static ListedPlan Plan(string provider, string id) => PlanPriceList.For(provider).Single(p => p.Id == id);

    [TestMethod]
    public void Resolve_WhenNothingIsSaved_IsTheReportedPlanAtItsMonthlyListPrice()
    {
        var price = AccountPricing.Resolve("claude", "Claude Team");

        (price.Plan.Id, price.Annual, price.Discount, price.Price, price.IsCustom).Should().Be(("team-standard", false, null, 25m, false));
    }

    [TestMethod]
    public void Prices_TheOwnersAccounts_AreSummedPerAccount()
    {
        DashboardProvider[] accounts =
        [
            Account("claude", "Claude Team"), Account("claude:extra", "Claude Pro"), Account("codex", "Team"),
            Account("gemini", "Google AI Ultra"), Account("gemini:extra", "Google AI Pro")
        ];
        var view = new DashboardViewSettings();

        AccountPricing.Save(accounts[0], view, AccountPricing.For(accounts[0], view).WithPlan(Plan("claude", "team-premium"))
            .WithDiscount(Plan("claude", "team-premium").Discounts[0])).Should().BeTrue();
        AccountPricing.Save(accounts[2], view, AccountPricing.For(accounts[2], view).WithDiscount(Plan("codex", "business-standard").Discounts[0])).Should().BeTrue();

        var prices = AccountPricing.Prices(accounts, view);
        prices.Should().BeEquivalentTo(new Dictionary<string, decimal>
        {
            ["claude"] = 31.25m, ["claude:extra"] = 20, ["codex"] = 10, ["gemini"] = 99.99m, ["gemini:extra"] = 19.99m
        });
        view.AccountPlans.Keys.Should().BeEquivalentTo(["claude", "codex"], "the others are what their provider reports");
        AccountPricing.For(accounts[0], view).Description.Should().Be("Team Premium, monthly, Nonprofit (75% off)");

        accounts[0] = accounts[0] with { Cost = new DashboardCost { RangeCost = 1812.3m, RangeDays = 30 } };
        var value = DashboardInsights.Value(accounts, prices, new DateOnly(2026, 12, 25))!;
        value.MonthlyTotal.Should().Be(181.23m);
        value.Multiple.Should().BeApproximately(10, 1e-9);
    }

    [TestMethod]
    public void Excluded_LeavesTheAccountsPriceAndUseOutOfTheValue()
    {
        DashboardProvider[] accounts =
        [
            Account("claude", "Claude Max") with { Cost = new DashboardCost { RangeCost = 1000, RangeDays = 30 } },
            Account("codex", "Plus") with { Cost = new DashboardCost { RangeCost = 500, RangeDays = 30 } },
            Account("gemini:extra", "Google AI Ultra")
        ];
        var view = new DashboardViewSettings();
        foreach (var account in accounts[1..])
            AccountPricing.Save(account, view, AccountPricing.For(account, view) with { Excluded = true }).Should().BeTrue();

        var value = DashboardInsights.Value(AccountPricing.Counted(accounts, view), AccountPricing.Prices(accounts, view), new DateOnly(2026, 12, 25))!;

        value.MonthlyTotal.Should().Be(100);
        value.Multiple.Should().BeApproximately(10, 1e-9);
    }

    [TestMethod]
    public void Prices_WithADeepSeekRouteWithoutACost_LeaveItOut()
    {
        DashboardProvider[] accounts = [Account("claude", "Claude Pro"), .. Enum.GetValues<DeepSeekRoute>().Select(r => Account(DeepSeekReadings.Key(r), "Free"))];
        var view = new DashboardViewSettings();

        AccountPricing.Priced(accounts).Should().ContainSingle().Which.Id.Should().Be("claude");
        AccountPricing.Counted(accounts, view).Should().ContainSingle().Which.Id.Should().Be("claude");
        AccountPricing.Prices(accounts, view).Keys.Should().Equal("claude");
    }

    [TestMethod]
    public void Prices_WithTheVercelRoute_HaveItsListPriceOrTheOwners()
    {
        var vercel = Account("deepseek:vercel", "Token Pass") with { Cost = new DashboardCost { RangeCost = 3, RangeDays = 30 } };
        var view = new DashboardViewSettings();
        AccountPricing.Prices([vercel], view).Should().Equal(new Dictionary<string, decimal> { ["deepseek:vercel"] = 5 });

        AccountPricing.Save(vercel, view, AccountPricing.For(vercel, view).WithPrice(7)).Should().BeTrue();
        view.Normalize();

        AccountPricing.Prices([vercel], view)["deepseek:vercel"].Should().Be(7);
    }

    [TestMethod]
    public void Excluded_KeepsThePriceAndSurvivesEveryChange()
    {
        var account = Account("codex", "Plus");
        var view = new DashboardViewSettings();
        AccountPricing.Save(account, view, AccountPricing.For(account, view).WithPrice(17.5m) with { Excluded = true });
        view.Normalize();

        var excluded = AccountPricing.For(account, view);
        (excluded.Excluded, excluded.Price).Should().Be((true, 17.5m));
        excluded.WithPlan(Plan("codex", "go")).WithDiscount(null).WithPrice(3).Excluded.Should().BeTrue();

        AccountPricing.Save(account, view, AccountPricing.For(account, view).WithPrice(null) with { Excluded = false }).Should().BeTrue();
        view.AccountPlans.Should().BeEmpty();
    }

    [TestMethod]
    public void WithBilling_KeepsTheDiscountAndUsesItsAnnualPrice()
    {
        var premium = AccountPricing.Resolve("claude", null, new AccountPlan { Plan = "team-premium", Discount = "nonprofit" });

        premium.Price.Should().Be(31.25m);
        premium.WithBilling(true).Price.Should().Be(25);
        AccountPricing.Resolve("claude", "Claude Max").WithBilling(true).Annual.Should().BeFalse("Max has no annual billing");
    }

    [TestMethod]
    public void WithPlan_KeepsBillingAndDiscountOnlyWhereTheNewPlanHasThem()
    {
        var standard = AccountPricing.Resolve("claude", "Claude Team", new AccountPlan { Annual = true, Discount = "nonprofit" });

        var premium = standard.WithPlan(Plan("claude", "team-premium"));
        (premium.Annual, premium.Discount?.Id, premium.Price).Should().Be((true, "nonprofit", 25m));
        var max = standard.WithPlan(Plan("claude", "max"));
        (max.Annual, max.Discount, max.Price).Should().Be((false, null, 100m));
    }

    [TestMethod]
    public void WithPrice_ADifferentNumber_IsCustomAndSurvivesSaving()
    {
        var account = Account("codex", "Plus");
        var view = new DashboardViewSettings();

        AccountPricing.Save(account, view, AccountPricing.For(account, view).WithPrice(17.5m)).Should().BeTrue();

        var custom = AccountPricing.For(account, view);
        (custom.IsCustom, custom.Price, custom.ListPrice, custom.Description).Should().Be((true, 17.5m, 20m, "Plus, custom price"));
    }

    [TestMethod]
    public void WithPrice_TheListPriceOrAnEmptiedBox_IsNotCustom()
    {
        var plus = AccountPricing.Resolve("codex", "Plus").WithPrice(5);

        plus.WithPrice(20).IsCustom.Should().BeFalse();
        (plus.WithPrice(null).IsCustom, plus.WithPrice(null).Price).Should().Be((false, 20m));
        plus.WithPrice(-1).Price.Should().Be(20);
    }

    [TestMethod]
    public void AnyDropdown_PutsACustomPriceBackToTheList()
    {
        var custom = AccountPricing.Resolve("claude", "Claude Team", new AccountPlan { Discount = "nonprofit" }).WithPrice(12);

        custom.WithDiscount(null).Price.Should().Be(25);
        custom.WithDiscount(custom.Discount).Price.Should().Be(8);
        custom.WithBilling(true).Price.Should().Be(8);
        custom.WithPlan(Plan("claude", "pro")).Price.Should().Be(20);
    }

    [TestMethod]
    public void APlanWithoutAFixedTotal_HasOnlyTheOwnersPrice()
    {
        var enterprise = AccountPricing.Resolve("claude", "Claude Enterprise");

        (enterprise.Annual, enterprise.ListPrice, enterprise.Price).Should().Be((true, 20m, null));
        enterprise.WithPrice(150).Price.Should().Be(150);
        enterprise.WithPrice(150).WithPlan(PlanPriceList.Other).Price.Should().Be(150, "there is no list price to go back to");
        AccountPricing.Prices([Account("claude", "Claude Enterprise")], new DashboardViewSettings()).Should().BeEmpty();
    }

    [TestMethod]
    public void Save_BackToTheListPriceOfTheReportedPlan_RemovesTheEntry()
    {
        var account = Account("claude", "Claude Team");
        var view = new DashboardViewSettings { AccountPlans = { ["claude"] = new AccountPlan { Plan = "team-premium" } } };
        var price = AccountPricing.For(account, view);

        AccountPricing.Save(account, view, price).Should().BeFalse("nothing changed");
        AccountPricing.Save(account, view, price.WithPlan(Plan("claude", "team-standard"))).Should().BeTrue();

        view.AccountPlans.Should().BeEmpty();
    }

    [TestMethod]
    public void Resolve_ADiscountWithoutAChosenPlan_FollowsTheReportedPlan()
    {
        var saved = new AccountPlan { Discount = "nonprofit" };

        AccountPricing.Resolve("claude", "Claude Team", saved).Price.Should().Be(8);
        AccountPricing.Resolve("claude", "Claude Max", saved).Price.Should().Be(100);
    }

    [TestMethod]
    public void Resolve_AnUnknownSavedPlan_FallsBackToTheReportedOne() =>
        AccountPricing.Resolve("gemini", "Google AI Pro", new AccountPlan { Plan = "retired", Discount = "gone", Annual = true })
            .Should().Be(AccountPricing.Resolve("gemini", "Google AI Pro"));
}
