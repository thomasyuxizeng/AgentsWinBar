using Microsoft.UI;
using Microsoft.UI.Windowing;

namespace AgentsWinBar.Helpers;

/// <summary>The minimise, maximise and close buttons of a window whose content reaches into its title bar.</summary>
internal static class CaptionButtons
{
    /// <summary>Colours them for the window's own theme: left to itself Windows uses the system's, which can differ (white on white).</summary>
    public static void Colour(AppWindowTitleBar? titleBar, bool light)
    {
        if (titleBar == null) return;
        var ink = light ? Colors.Black : Colors.White;
        titleBar.ButtonForegroundColor = ink;
        titleBar.ButtonHoverForegroundColor = ink;
        titleBar.ButtonPressedForegroundColor = ink;
        titleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(24, ink.R, ink.G, ink.B);
        titleBar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(16, ink.R, ink.G, ink.B);
    }
}
