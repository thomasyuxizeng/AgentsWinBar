using AwesomeAssertions;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Models;

[TestClass]
public class PlanPriceListTests
{
    private static ListedPlan Plan(string provider, string id) => PlanPriceList.For(provider).Single(p => p.Id == id);

    private static double? D(decimal? price) => (double?)price;

    [TestMethod]
    [DataRow("claude", "pro", 20d, 17d)]
    [DataRow("claude", "max", 100d, null)]
    [DataRow("claude", "ultra", 200d, null)]
    [DataRow("claude", "team-standard", 25d, 20d)]
    [DataRow("claude", "team-premium", 125d, 100d)]
    [DataRow("claude", "enterprise", null, 20d)]
    [DataRow("codex", "go", 8d, null)]
    [DataRow("codex", "plus", 20d, null)]
    [DataRow("codex", "pro-100", 100d, null)]
    [DataRow("codex", "pro-200", 200d, null)]
    [DataRow("codex", "business-standard", 25d, 20d)]
    [DataRow("codex", "business-premium", 125d, 100d)]
    [DataRow("gemini", "plus", 7.99, null)]
    [DataRow("gemini", "pro", 19.99, null)]
    [DataRow("gemini", "ultra", 99.99, null)]
    [DataRow("gemini", "ultra-top", 199.99, null)]
    [DataRow("deepseek:vercel", "token-pass", 5d, null)]
    [DataRow("deepseek:vercel", "token-pass-plus", 20d, null)]
    public void For_EveryPlan_HasItsListPrices(string provider, string id, double? monthly, double? annual)
    {
        var plan = Plan(provider, id);

        (D(plan.Monthly), D(plan.Annual)).Should().Be((monthly, annual));
        plan.Offers(annual: false).Should().Be(monthly != null);
        plan.Offers(annual: true).Should().Be(annual != null);
    }

    [TestMethod]
    [DataRow("claude", "team-standard", "nonprofit", 8d, 8d)]
    [DataRow("claude", "team-standard", "nonprofit-access", 3d, 3d)]
    [DataRow("claude", "team-premium", "nonprofit", 31.25, 25d)]
    [DataRow("codex", "business-standard", "nonprofit", 10d, 8d)]
    public void Discounts_GiveThePriceForEachBilling(string provider, string id, string discount, double monthly, double annual)
    {
        var plan = Plan(provider, id);
        var found = plan.Discounts.Single(d => d.Id == discount);

        (D(found.Apply(plan.Monthly!.Value, false)), D(found.Apply(plan.Annual!.Value, true))).Should().Be((monthly, annual));
    }

    [TestMethod]
    [DataRow("deepseek:vercel", "Token Pass", "token-pass")]
    [DataRow("deepseek:vercel", "Token Pass Plus", "token-pass-plus")]
    [DataRow("deepseek:dlnew", "Free", "other")]
    public void Detect_ADeepSeekRoute(string route, string reported, string id) => PlanPriceList.Detect(route, reported).Id.Should().Be(id);

    [TestMethod]
    public void Discounts_AreOnlyOnTheThreeTeamSeats() =>
        new[] { "claude", "codex", "gemini" }.SelectMany(p => PlanPriceList.For(p).Where(l => l.Discounts.Count > 0).Select(l => $"{p} {l.Id}"))
            .Should().Equal("claude team-standard", "claude team-premium", "codex business-standard");

    [TestMethod]
    [DataRow("claude")]
    [DataRow("codex")]
    [DataRow("gemini")]
    public void For_EveryProvider_HasUniqueIdsAndNamesAndEndsWithOther(string provider)
    {
        var plans = PlanPriceList.For(provider);

        plans.Select(p => p.Id).Should().OnlyHaveUniqueItems();
        plans.Select(p => p.Name).Should().OnlyHaveUniqueItems();
        plans.Should().OnlyContain(p => p.Id == p.Id.ToLowerInvariant());
        plans[^1].Should().Be(PlanPriceList.Other);
        // A discount that costs more than the list, or none at all, is a typing mistake in the table
        foreach (var plan in plans)
            foreach (var discount in plan.Discounts)
                foreach (var annual in new[] { false, true })
                    discount.Apply(plan.ListPrice(annual)!.Value, annual).Should().BeLessThan(plan.ListPrice(annual)!.Value).And.BePositive();
    }

    [TestMethod]
    public void For_AnAccount_IsItsProvidersList() =>
        PlanPriceList.For("claude:work").Select(p => p.Id).Should().Equal(PlanPriceList.For("claude").Select(p => p.Id));

    [TestMethod]
    [DataRow("claude", "Claude Pro", "pro")]
    [DataRow("claude", "Claude Max", "max")]
    [DataRow("claude", "Claude Max 5x", "max")]
    [DataRow("claude", "Claude Max 20x", "ultra")]
    [DataRow("claude", "Claude Ultra", "ultra")]
    [DataRow("claude", "Claude Team", "team-standard")]
    [DataRow("claude", "Claude Team Premium", "team-premium")]
    [DataRow("claude", "Claude Enterprise", "enterprise")]
    [DataRow("claude:work", "Claude Pro", "pro")]
    [DataRow("codex", "Team", "business-standard")]
    [DataRow("codex", "self_serve_business_usage_based", "business-standard")]
    [DataRow("codex", "pro", "pro-100")]
    [DataRow("codex", "Plus", "plus")]
    [DataRow("codex", "Free Workspace", "free")]
    [DataRow("codex", "edu", "other")]
    [DataRow("gemini", "Google AI Plus", "plus")]
    [DataRow("gemini", "Google AI Pro", "pro")]
    [DataRow("gemini", "Google AI Ultra", "ultra")]
    [DataRow("gemini:extra", "Paid", "other")]
    [DataRow("gemini", null, "other")]
    public void Detect_FindsTheReportedPlan_OrTheCheaperOfTwo(string provider, string? reported, string expected) =>
        PlanPriceList.Detect(provider, reported).Id.Should().Be(expected);
}
