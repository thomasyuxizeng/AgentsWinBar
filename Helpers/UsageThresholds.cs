namespace AgentsWinBar.Helpers;

/// <summary>
/// The one place a usage colour is decided, for every bar, chart and number: red from <see cref="Critical"/>, amber from
/// <see cref="Warning"/>, else blue. Charts and numbers also turn amber when the limit comes before the reset; bars have the forecast's marker.
/// </summary>
public static class UsageThresholds
{
    public const double Warning = 75;
    public const double Critical = 90;

    /// <summary>Less than one point left: nothing more can be done until the reset.</summary>
    public static bool IsAtLimit(double percent) => percent > 99;

    /// <summary>0 = normal, 1 = warning (amber), 2 = critical (red). <paramref name="runsOut"/>: at this pace the limit comes before the reset.</summary>
    public static int Level(double percent, bool runsOut = false) => percent >= Critical ? 2 : percent >= Warning || runsOut ? 1 : 0;
}
