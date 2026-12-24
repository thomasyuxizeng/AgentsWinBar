using AwesomeAssertions;
using AgentsWinBar.Models;

namespace AgentsWinBar.Tests.Unit.Models;

[TestClass]
public class ProviderConfigTests
{
    [TestMethod]
    public void GetDefaults_ReturnsThreeProviders()
    {
        // Act
        var defaults = ProviderConfig.GetDefaults();

        // Assert
        defaults.Should().NotBeNull();
        defaults.Should().HaveCount(3);
    }

    [TestMethod]
    public void GetDefaults_ProvidersHaveExpectedIdsAndOrder()
    {
        // Act
        var defaults = ProviderConfig.GetDefaults();

        // Assert
        defaults[0].Id.Should().Be("claude");
        defaults[0].DisplayName.Should().Be("Claude");
        defaults[0].Order.Should().Be(0);

        defaults[1].Id.Should().Be("codex");
        defaults[1].DisplayName.Should().Be("Codex");
        defaults[1].Order.Should().Be(1);

        defaults[2].Id.Should().Be("gemini");
        defaults[2].DisplayName.Should().Be("Gemini");
        defaults[2].Order.Should().Be(2);
    }

    [TestMethod]
    public void GetDefaults_AllProvidersAreEnabledByDefault()
    {
        // Act
        var defaults = ProviderConfig.GetDefaults();

        // Assert
        defaults.Should().AllSatisfy(p => p.IsEnabled.Should().BeTrue());
    }

    [TestMethod]
    public void ProviderConfig_PropertiesCanBeModified_PreservesUpdatedValues()
    {
        // Arrange
        var config = new ProviderConfig
        {
            Id = "claude",
            DisplayName = "Claude",
            IconPath = "Assets/claude.png",
            IsEnabled = false,
            Order = 10
        };

        // Act
        config.IsEnabled = true;
        config.Order = 0;

        // Assert
        config.Id.Should().Be("claude");
        config.DisplayName.Should().Be("Claude");
        config.IconPath.Should().Be("Assets/claude.png");
        config.IsEnabled.Should().BeTrue();
        config.Order.Should().Be(0);
    }

    [TestMethod]
    public void ProviderConfig_EqualityAndWithExpression_BehavesAsRecord()
    {
        // Arrange
        var original = new ProviderConfig
        {
            Id = "codex",
            DisplayName = "Codex",
            IsEnabled = true,
            Order = 1
        };

        // Act
        var clone = original with { };
        var modified = original with { Order = 5 };

        // Assert
        clone.Should().Be(original);
        modified.Should().NotBe(original);
        modified.Order.Should().Be(5);
        modified.Id.Should().Be("codex");
    }

    private static readonly ProviderAccount Extra = new("extra", "Extra", @"C:\profiles\extra");

    private static AppSettings Load(string json)
    {
        var settings = System.Text.Json.JsonSerializer.Deserialize(json, AppJsonSerializerContext.Default.AppSettings)!;
        settings.Normalize();
        return settings;
    }

    [TestMethod]
    public void Normalize_OldSettingsWithoutMiniDisplayChoices_ShowsMainAccountOnBoth()
    {
        var config = Load("""{"providers":[{"id":"codex"}]}""").Providers.Single();

        config.GetMiniDisplay(MiniDisplay.Strip).Should().Be(MiniDisplayChoice.Main);
        config.GetMiniDisplay(MiniDisplay.Overlay).Should().Be(MiniDisplayChoice.Main);
    }

    [TestMethod]
    public void Normalize_OldSharedAccountChoice_BecomesStripAndOverlayChoiceAndIsNotWritten()
    {
        var settings = Load("""
            {"providers":[{"id":"claude","compactAccountId":"extra",
              "additionalAccounts":[{"id":"extra","label":"Extra","home":"C:\\profiles\\extra"}]}]}
            """);
        var config = settings.Providers.Single();

        config.GetMiniDisplay(MiniDisplay.Strip).Should().Be(MiniDisplayChoice.Account("extra"));
        config.GetMiniDisplay(MiniDisplay.Overlay).Should().Be(MiniDisplayChoice.Account("extra"));
        config.CompactAccountId.Should().BeNull();
        System.Text.Json.JsonSerializer.Serialize(settings, AppJsonSerializerContext.Default.AppSettings)
            .Should().NotContain("compactAccountId");
    }

    [TestMethod]
    public void Normalize_AfterMigrationTheMainAccountIsChosen_StaysMain()
    {
        var settings = Load("""
            {"providers":[{"id":"gemini","compactAccountId":"extra",
              "additionalAccounts":[{"id":"extra","label":"Extra","home":"C:\\profiles\\extra"}]}]}
            """);
        var config = settings.Providers.Single();

        config.SetMiniDisplay(MiniDisplay.Strip, MiniDisplayChoice.Main);
        settings.Normalize();

        config.GetMiniDisplay(MiniDisplay.Strip).Should().Be(MiniDisplayChoice.Main);
        config.GetMiniDisplay(MiniDisplay.Overlay).Should().Be(MiniDisplayChoice.Account("extra"));
    }

    [TestMethod]
    public void Normalize_ChosenAccountRemoved_FallsBackToMainAccount()
    {
        var config = new ProviderConfig { Id = "claude", AdditionalAccounts = [Extra] };
        config.SetMiniDisplay(MiniDisplay.Strip, MiniDisplayChoice.Account("extra"));
        config.SetMiniDisplay(MiniDisplay.Overlay, MiniDisplayChoice.Account("extra"));

        config.AdditionalAccounts = [];
        config.NormalizeAccounts();

        config.GetMiniDisplay(MiniDisplay.Strip).Should().Be(MiniDisplayChoice.Main);
        config.GetMiniDisplay(MiniDisplay.Overlay).Should().Be(MiniDisplayChoice.Main);
    }

    [TestMethod]
    [DataRow("claude")]
    [DataRow("codex")]
    [DataRow("gemini")]
    public void Normalize_NoneChosen_SurvivesSaveAndLoad(string provider)
    {
        var settings = Load($$"""{"providers":[{"id":"{{provider}}"}]}""");
        settings.Providers.Single().SetMiniDisplay(MiniDisplay.Overlay, MiniDisplayChoice.None);

        var reloaded = Load(System.Text.Json.JsonSerializer.Serialize(settings, AppJsonSerializerContext.Default.AppSettings));

        reloaded.Providers.Single().GetMiniDisplay(MiniDisplay.Overlay).Should().Be(MiniDisplayChoice.None);
        reloaded.Providers.Single().GetMiniDisplay(MiniDisplay.Strip).Should().Be(MiniDisplayChoice.Main);
    }

    [TestMethod]
    public void GetMiniDisplay_HiddenProviderWithAccountId_HasNoAccount()
    {
        var config = new ProviderConfig { Id = "claude", AdditionalAccounts = [Extra], ShowOnStrip = false, StripAccountId = "extra" };

        config.GetMiniDisplay(MiniDisplay.Strip).Should().Be(MiniDisplayChoice.None);
    }
}
