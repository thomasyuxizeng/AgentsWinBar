using AwesomeAssertions;
using AgentsWinBar.Helpers;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Helpers;

[TestClass]
public class WidgetSignatureTests
{
    private static readonly DateTime Now = new(2026, 11, 25, 10, 0, 0, DateTimeKind.Utc);

    private static UsageData ProviderWithTwoBars(bool isLoading) => new()
    {
        Provider = "claude",
        IsLoading = isLoading,
        Session = new UsageWindow { ReportedPercent = 25, WindowMinutes = 300, ResetAt = Now.AddHours(2) },
        Weekly = new UsageWindow { ReportedPercent = 40, WindowMinutes = 10080, ResetAt = Now.AddDays(3) }
    };

    private static UsageData ProviderWithMissingBar(bool isLoading) => new()
    {
        Provider = "claude",
        IsLoading = isLoading,
        Session = new UsageWindow { ReportedPercent = 25, WindowMinutes = 300, ResetAt = Now.AddHours(2) }
    };

    [TestMethod]
    public void Compute_WhenBothBarsPresent_IgnoresIsLoadingTransitions()
    {
        var idle = WidgetSignature.Compute([ProviderWithTwoBars(false)], isLight: false, Now);
        var loading = WidgetSignature.Compute([ProviderWithTwoBars(true)], isLight: false, Now);

        loading.Should().Be(idle);
    }

    [TestMethod]
    public void Compute_WhenBarMissing_ReflectsIsLoading()
    {
        var idle = WidgetSignature.Compute([ProviderWithMissingBar(false)], isLight: false, Now);
        var loading = WidgetSignature.Compute([ProviderWithMissingBar(true)], isLight: false, Now);

        loading.Should().NotBe(idle);
    }

    [TestMethod]
    public void Compute_WhenUsageBecomesOld_Changes()
    {
        var fresh = WidgetSignature.Compute([ProviderWithTwoBars(false)], isLight: false, Now);
        var old = WidgetSignature.Compute([ProviderWithTwoBars(false) with { UsageIsStale = true }], isLight: false, Now);
        old.Should().NotBe(fresh);
    }

    [TestMethod]
    public void Compute_WhenOldReadingGetsOlder_Changes()
    {
        var data = ProviderWithTwoBars(false) with { UsageIsStale = true, LastSuccessfulFetch = Now.AddHours(-2) };
        var before = WidgetSignature.Compute([data], isLight: false, Now);
        var after = WidgetSignature.Compute([data], isLight: false, Now.AddHours(1));
        after.Should().NotBe(before);
    }

    [TestMethod]
    public void Signatures_WhenAnAccountIsRenamed_Change()
    {
        var before = ProviderWithTwoBars(false) with { AccountLabel = "Uni" };
        var after = before with { AccountLabel = "Work" };

        WidgetSignature.Compute([after], false, Now).Should().NotBe(WidgetSignature.Compute([before], false, Now));
    }

    [TestMethod]
    public void Compute_WhenOnlyMinutesPass_StaysTheSame()
    {
        // Slow use: the forecast's whole percent does not move in a minute
        var data = ProviderWithTwoBars(false);
        WidgetSignature.Compute([data], false, Now.AddSeconds(30)).Should().Be(WidgetSignature.Compute([data], false, Now));
    }

    [TestMethod]
    public void Compute_WhenTheForecastMoves_Changes()
    {
        var data = ProviderWithTwoBars(false);
        WidgetSignature.Compute([data], false, Now.AddMinutes(30)).Should().NotBe(WidgetSignature.Compute([data], false, Now));
    }
}
