namespace AgentsWinBar.Helpers;

/// <summary>
/// Plot geometry for the usage-history chart (no WinUI types, so it can be tested): where a percentage sits in the plot.
/// </summary>
public static class BurndownGeometry
{
    /// <summary>The top of the plot: a window's limit.</summary>
    public const double Ceiling = 100;

    /// <summary>
    /// The y of <paramref name="percent"/> in a plot <paramref name="height"/> tall that keeps <paramref name="inset"/>
    /// free at the top and bottom, so a line at 0% or 100% is drawn whole instead of half outside the plot.
    /// Values outside 0-100% are drawn on the nearest edge line.
    /// </summary>
    public static double Y(double percent, double height, double inset)
    {
        if (double.IsNaN(percent)) percent = 0;
        inset = Math.Clamp(inset, 0, Math.Max(0, height) / 2);
        var usable = Math.Max(0, height - 2 * inset);
        return inset + usable * (1 - Math.Clamp(percent, 0, Ceiling) / Ceiling);
    }
}
