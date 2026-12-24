namespace AgentsWinBar.Helpers;

/// <summary>Sizes of the app's small fixed-size windows, in physical pixels (the unit AppWindow sizes and moves in).</summary>
public static class WindowPixels
{
    /// <summary>The highest display scale the pixel sizes leave enough room at.</summary>
    private const double RoomyUpTo = 1.5;

    /// <summary>
    /// <paramref name="pixels"/> unchanged up to 150% scale; beyond it, grown with the scale so the content keeps the room it has at
    /// 150% (at 200% a 400 pixel flyout would be only 200 DIP wide). An unusable scale changes nothing.
    /// </summary>
    public static int For(int pixels, double scale) =>
        double.IsFinite(scale) && scale > RoomyUpTo ? (int)Math.Round(pixels * scale / RoomyUpTo) : pixels;
}
