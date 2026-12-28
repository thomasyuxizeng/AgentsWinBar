using System.Text.Json;
using AgentsWinBar.Models;
using AwesomeAssertions;

namespace AgentsWinBar.Tests.Unit.Models;

[TestClass]
public class DeepSeekDisplayTests
{
    [TestMethod]
    [DataRow("{}")]
    [DataRow("""{ "deepSeek": null }""")]
    public void Normalize_WhenNeverSet_ShowsOnlyVercelAndOnlyOnTheDashboard(string json)
    {
        var shown = Load(json).DeepSeek;

        shown.Dashboard.Should().Equal(DeepSeekRoute.Vercel);
        shown.Flyout.Should().BeEmpty();
        shown.Strip.Should().BeEmpty();
        shown.Overlay.Should().BeEmpty();
    }

    [TestMethod]
    public void Normalize_WhenEveryRouteIsOff_KeepsItOff() =>
        Load("""{ "deepSeek": { "dashboard": [] } }""").DeepSeek.Dashboard.Should().BeEmpty();

    [TestMethod]
    public void Normalize_WhenEditedByHand_DropsWhatCannotBeShown()
    {
        var shown = Load("""{ "deepSeek": { "dashboard": [3, 0, 3, 9], "strip": [0, 1, 2], "overlay": null } }""").DeepSeek;

        shown.Dashboard.Should().Equal(DeepSeekRoute.TokenHarbor, DeepSeekRoute.Vercel);
        shown.Strip.Should().Equal(DeepSeekRoute.Dlnew);
        shown.Overlay.Should().BeEmpty();
    }

    [TestMethod]
    public void Set_WhenSavedAndLoaded_KeepsEveryPlace()
    {
        var settings = new AppSettings();
        settings.DeepSeek.Set(DeepSeekPlace.Dashboard, DeepSeekRoute.Vercel, false);
        settings.DeepSeek.Set(DeepSeekPlace.Flyout, DeepSeekRoute.Vercel, true);
        settings.DeepSeek.Set(DeepSeekPlace.Flyout, DeepSeekRoute.OpenCode, true);
        settings.DeepSeek.Set(DeepSeekPlace.Overlay, DeepSeekRoute.Dlnew, true);

        var loaded = Load(JsonSerializer.Serialize(settings, AppJsonSerializerContext.Default.AppSettings)).DeepSeek;

        loaded.Dashboard.Should().BeEmpty();
        loaded.Flyout.Should().Equal(DeepSeekRoute.OpenCode, DeepSeekRoute.Vercel);
        loaded.Strip.Should().BeEmpty();
        loaded.Overlay.Should().Equal(DeepSeekRoute.Dlnew);
    }

    [TestMethod]
    public void Set_WhenRouteHasNoMeter_KeepsItOffTheMiniDisplays()
    {
        var settings = new DeepSeekDisplaySettings();
        settings.Set(DeepSeekPlace.Strip, DeepSeekRoute.TokenHarbor, true);
        settings.Set(DeepSeekPlace.Overlay, DeepSeekRoute.OpenCode, true);
        settings.Strip.Should().BeEmpty();
        settings.Overlay.Should().BeEmpty();
    }

    [TestMethod]
    public void Copy_WhenEdited_LeavesTheOriginal()
    {
        var settings = new DeepSeekDisplaySettings();
        settings.Copy().Set(DeepSeekPlace.Dashboard, DeepSeekRoute.Dlnew, true);
        settings.Dashboard.Should().Equal(DeepSeekRoute.Vercel);
    }

    private static AppSettings Load(string json)
    {
        var settings = JsonSerializer.Deserialize(json, AppJsonSerializerContext.Default.AppSettings)!;
        settings.Normalize();
        return settings;
    }
}
