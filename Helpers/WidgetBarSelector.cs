using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>One bar on a compact widget: the window it shows and that window's full name ("Weekly", "External 5-hour").</summary>
public sealed record WidgetBar(string Title, UsageWindow Window)
{
    /// <summary>The short name written before the bar: "5h", "Week", "Fable".</summary>
    public string Label => WindowTitles.Mini(Title);
}

/// <summary>
/// The two usage windows a compact widget (the floating overlay, the taskbar strip) has room for: always the 5-hour and the weekly one, so
/// a place on the widget means the same for every provider. Another window only fills in for one the provider does not report.
/// </summary>
public static class WidgetBarSelector
{
    public static IReadOnlyList<WidgetBar> Pick(UsageData data, int count = 2)
    {
        var bars = new List<WidgetBar>();
        if (data.Session != null) bars.Add(new(data.SessionLabel, data.Session));
        if (data.Weekly != null) bars.Add(new(data.WeeklyLabel, data.Weekly));
        if (data.Tertiary != null) bars.Add(new(data.TertiaryLabel, data.Tertiary));
        foreach (var extra in data.ExtraWindows) bars.Add(new(extra.Title, extra.Window));
        return bars.Take(count).ToList();
    }

    /// <summary>
    /// What a bar shows, by the same rules as every other screen. Its tooltip leaves out the time to the reset: the widgets compare lines to
    /// decide whether to redraw, and a countdown would redraw them every minute. The time to the reset itself is dropped for the same reason.
    /// </summary>
    public static WindowLine Line(UsageData data, WidgetBar? bar, DateTime nowUtc) => bar == null
        ? WindowLine.Empty with { Percent = data.IsLoading ? "…" : WindowLine.NoValue }
        : WindowLine.For(bar.Title, bar.Window, nowUtc, countdown: false, oldReadingUtc: UsageStaleness.OldReadingUtc(data)) with
        {
            Reset = string.Empty, AtReset = string.Empty, Elapsed = string.Empty
        };
}
