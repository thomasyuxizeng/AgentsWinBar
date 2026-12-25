namespace AgentsWinBar.Helpers;

/// <summary>How strongly a state is shown: quiet text, text in the primary colour, amber or red text, or a filled chip.</summary>
public enum StateEmphasis { Plain, Strong, Caution, Critical, Chip }

/// <summary>A state in a few words ("Out in 32m", "Signed out") and how strongly it is shown.</summary>
public sealed record StateLabel(StateEmphasis Emphasis, string Text);

/// <summary>
/// The one place that decides what gets a filled chip on the dashboard and in the flyout. A chip says what to do now, and only three do:
/// <list type="bullet">
/// <item>"Use next": the one account to go to (<see cref="AllowanceRanking.CanUseNext"/>).</item>
/// <item>"Out in 32m": a limit that stops the work within <see cref="SoonMinutes"/>.</item>
/// <item>"expires in 32m": a banked reset that is lost unless it is used within <see cref="SoonMinutes"/>.</item>
/// </list>
/// Everything else is text in its own column: red when it has stopped (at a limit, locked by one, signed out, a failed refresh), the primary text
/// colour when it runs out within <see cref="TodayMinutes"/> (the end of its bar shows the time locked out), amber when a banked reset expires in that
/// time or the numbers are old, quiet text otherwise. On the dashboard the chips with a time are in Needs attention only, and the card has the same words as text.
/// </summary>
public static class ChipRule
{
    /// <summary>An hour: about one piece of work. Sooner than that it is cut off before it is done; later there is time to see it on the next look.</summary>
    public const double SoonMinutes = 60;

    /// <summary>Half a day: it runs out before today's work ends. A later forecast will have changed by then.</summary>
    public const double TodayMinutes = 720;

    /// <param name="minutesToLimit">Until the limit at this pace; only read when it comes before the reset.</param>
    public static StateEmphasis For(PaceMark mark, double minutesToLimit) => mark switch
    {
        PaceMark.AtLimit or PaceMark.Locked => StateEmphasis.Critical,
        PaceMark.RunsOut when IsSoon(minutesToLimit) => StateEmphasis.Chip,
        PaceMark.RunsOut when minutesToLimit <= TodayMinutes => StateEmphasis.Strong,
        _ => StateEmphasis.Plain
    };

    /// <summary>For a banked reset that is lost in <paramref name="minutesLeft"/> minutes.</summary>
    public static StateEmphasis ForExpiry(double minutesLeft) =>
        IsSoon(minutesLeft) ? StateEmphasis.Chip : minutesLeft <= TodayMinutes ? StateEmphasis.Caution : StateEmphasis.Plain;

    /// <summary>A window that will not last the piece of work being started.</summary>
    public static bool RunsOutSoon(PaceProjection pace) => pace.Kind == PaceKind.WillRunOut && IsSoon(pace.MinutesToLimit);

    private static bool IsSoon(double minutesToLimit) => minutesToLimit <= SoonMinutes;
}
