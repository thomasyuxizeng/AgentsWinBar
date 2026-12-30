using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>
/// What one account pays a month and how that comes about: the plan, its billing, a discount, and the owner's own number when that differs from what
/// the list says. A change to the plan, the billing or the discount goes back to the list price.
/// </summary>
public sealed record AccountPrice(ListedPlan Plan, bool Annual, PlanDiscount? Discount = null, decimal? Custom = null)
{
    /// <summary>Neither the price nor the use counts towards the plans' value; the price is kept for when it does again.</summary>
    public bool Excluded { get; init; }

    /// <summary>The seat's price before any discount; null when the list has none.</summary>
    public decimal? ListPrice => Plan.ListPrice(Annual);

    /// <summary>What the list says this account pays; null for a plan without a fixed total.</summary>
    public decimal? Expected => Plan.PlusUsage || ListPrice is not { } price ? null
        : Discount == null ? price : Discount.Apply(price, Annual) is { } less ? Math.Round(less, 2, MidpointRounding.AwayFromZero) : price;

    public bool IsCustom => Custom != null && Custom != Expected;

    /// <summary>What the account pays a month; null while it is not known.</summary>
    public decimal? Price => Custom ?? Expected;

    /// <summary>The billing and the discount stay when the new plan has them too.</summary>
    public AccountPrice WithPlan(ListedPlan plan) => Back(this with
    {
        Plan = plan, Annual = plan.Offers(Annual) ? Annual : !plan.Offers(false) && plan.Offers(true), Discount = AccountPricing.DiscountOf(plan, Discount?.Id)
    });

    public AccountPrice WithBilling(bool annual) => Plan.Offers(annual) ? Back(this with { Annual = annual }) : this;

    public AccountPrice WithDiscount(PlanDiscount? discount) => Back(this with { Discount = AccountPricing.DiscountOf(Plan, discount?.Id) });

    /// <summary>The owner's own number; an emptied box (null) and the list's own price are no custom price.</summary>
    public AccountPrice WithPrice(decimal? price) =>
        this with { Custom = price is >= 0 and <= DashboardViewSettings.MaxPlanPrice && price != Expected ? price : null };

    /// <summary>To the list price, unless the list has none for this plan: then the owner's number is all there is.</summary>
    private static AccountPrice Back(AccountPrice price) => price.Expected != null ? price with { Custom = null } : price;

    /// <summary>"Team Premium, monthly, Nonprofit (75% off)" or "Pro, custom price".</summary>
    public string Description => string.Join(", ", new[]
    {
        Plan.Name, IsCustom ? "custom price" : Plan.Offers(true) ? Annual ? "annual" : "monthly" : null, IsCustom ? null : Discount?.Name
    }.Where(part => part != null));
}

/// <summary>Turns the plan a provider reports and the owner's saved choices into a price per account, and back. No WinUI types, so it is unit tested.</summary>
public static class AccountPricing
{
    /// <summary>
    /// The saved choice, with what it leaves open filled in from the reported plan: its cheapest match in the list, billed monthly where that is
    /// offered, without a discount.
    /// </summary>
    public static AccountPrice Resolve(string providerId, string? reportedPlan, AccountPlan? saved = null)
    {
        var plan = PlanPriceList.For(providerId).FirstOrDefault(p => p.Id == saved?.Plan) ?? PlanPriceList.Detect(providerId, reportedPlan);
        var annual = saved?.Annual == true ? plan.Offers(true) : !plan.Offers(false) && plan.Offers(true);
        return new AccountPrice(plan, annual, DiscountOf(plan, saved?.Discount)) { Excluded = saved?.Excluded == true }.WithPrice(saved?.CustomPrice);
    }

    /// <summary>
    /// What to keep in the settings: only what differs from the reported plan at its list price, so an untouched account follows its plan and the
    /// list. Null when nothing does.
    /// </summary>
    public static AccountPlan? ToSave(string providerId, string? reportedPlan, AccountPrice price)
    {
        var standard = Resolve(providerId, reportedPlan);
        if (price == standard) return null;
        return new AccountPlan
        {
            Plan = price.Plan.Id == standard.Plan.Id ? null : price.Plan.Id,
            Annual = price.Annual && price.Plan.Offers(false),
            Discount = price.Discount?.Id,
            CustomPrice = price.IsCustom ? price.Custom : null,
            Excluded = price.Excluded
        };
    }

    /// <summary>The accounts that can have a plan price: all but the DeepSeek routes without a known cost, which have nothing to compare it with.</summary>
    public static IReadOnlyList<DashboardProvider> Priced(IReadOnlyList<DashboardProvider> providers) =>
        providers.Where(p => p.Cost != null || !DeepSeekReadings.IsDeepSeek(p.Id)).ToList();

    /// <summary>The accounts that count towards the plans' value: all that can have a price but those the owner left out.</summary>
    public static IReadOnlyList<DashboardProvider> Counted(IReadOnlyList<DashboardProvider> providers, DashboardViewSettings view) =>
        Priced(providers).Where(p => !For(p, view).Excluded).ToList();

    /// <summary>Every counted account whose price is known, by card key.</summary>
    public static IReadOnlyDictionary<string, decimal> Prices(IReadOnlyList<DashboardProvider> providers, DashboardViewSettings view)
    {
        var prices = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in Counted(providers, view))
            if (For(provider, view).Price is { } price) prices[provider.Id] = price;
        return prices;
    }

    public static AccountPrice For(DashboardProvider provider, DashboardViewSettings view) =>
        Resolve(provider.Id, provider.Plan, view.AccountPlans.GetValueOrDefault(provider.Id));

    /// <summary>Saves one account's price; false when that changes nothing.</summary>
    public static bool Save(DashboardProvider provider, DashboardViewSettings view, AccountPrice price)
    {
        var saved = ToSave(provider.Id, provider.Plan, price);
        if (saved == view.AccountPlans.GetValueOrDefault(provider.Id)) return false;
        if (saved == null) view.AccountPlans.Remove(provider.Id); else view.AccountPlans[provider.Id] = saved;
        return true;
    }

    internal static PlanDiscount? DiscountOf(ListedPlan plan, string? id) => id == null ? null : plan.Discounts.FirstOrDefault(d => d.Id == id);
}
