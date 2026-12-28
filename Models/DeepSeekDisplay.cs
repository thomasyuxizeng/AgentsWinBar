namespace AgentsWinBar.Models;

/// <summary>Where a DeepSeek route can be shown.</summary>
public enum DeepSeekPlace { Dashboard, Flyout, Strip, Overlay }

/// <summary>
/// Which DeepSeek routes each place shows, kept in settings.json under "deepSeek". By default the dashboard shows Vercel and the other places nothing.
/// </summary>
public sealed class DeepSeekDisplaySettings
{
    public List<DeepSeekRoute> Dashboard { get; set; } = [DeepSeekRoute.Vercel];
    public List<DeepSeekRoute> Flyout { get; set; } = [];
    public List<DeepSeekRoute> Strip { get; set; } = [];
    public List<DeepSeekRoute> Overlay { get; set; } = [];
    /// <summary>The routes whose graphs are switched off on the dashboard.</summary>
    public List<DeepSeekRoute> HiddenGraphs { get; set; } = [];

    /// <summary>The mini displays are only bars, so they take only the routes whose allowance is known.</summary>
    public static bool CanShow(DeepSeekPlace place, DeepSeekRoute route) =>
        place is DeepSeekPlace.Dashboard or DeepSeekPlace.Flyout || route is DeepSeekRoute.Dlnew or DeepSeekRoute.Vercel;

    public static DeepSeekPlace PlaceOf(MiniDisplay display) => display == MiniDisplay.Strip ? DeepSeekPlace.Strip : DeepSeekPlace.Overlay;

    public IReadOnlyList<DeepSeekRoute> Routes(DeepSeekPlace place) => List(place);

    public void Set(DeepSeekPlace place, DeepSeekRoute route, bool shown)
    {
        var routes = List(place);
        routes.Remove(route);
        if (shown && CanShow(place, route)) routes.Add(route);
        routes.Sort();
    }

    public DeepSeekDisplaySettings Copy() => new() { Dashboard = [.. Dashboard], Flyout = [.. Flyout], Strip = [.. Strip], Overlay = [.. Overlay], HiddenGraphs = [.. HiddenGraphs] };

    /// <summary>Repairs hand-edited values: unknown, repeated and impossible routes are dropped. An empty list stays empty.</summary>
    public void Normalize()
    {
        Dashboard = Clean(Dashboard, DeepSeekPlace.Dashboard);
        Flyout = Clean(Flyout, DeepSeekPlace.Flyout);
        Strip = Clean(Strip, DeepSeekPlace.Strip);
        Overlay = Clean(Overlay, DeepSeekPlace.Overlay);
        HiddenGraphs = Clean(HiddenGraphs, DeepSeekPlace.Dashboard);

        static List<DeepSeekRoute> Clean(List<DeepSeekRoute>? routes, DeepSeekPlace place) =>
            (routes ?? []).Where(r => Enum.IsDefined(r) && CanShow(place, r)).Distinct().Order().ToList();
    }

    private List<DeepSeekRoute> List(DeepSeekPlace place) => place switch
    {
        DeepSeekPlace.Dashboard => Dashboard,
        DeepSeekPlace.Flyout => Flyout,
        DeepSeekPlace.Strip => Strip,
        _ => Overlay
    };
}
