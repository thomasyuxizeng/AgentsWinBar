namespace AgentsWinBar.Helpers;

/// <summary>The one place the usage colour thresholds live: amber from <see cref="Warning"/>, red from <see cref="Critical"/>.</summary>
public static class UsageThresholds
{
    public const double Warning = 75;
    public const double Critical = 90;

    /// <summary>Less than one point left: nothing more can be done until the reset.</summary>
    public static bool IsAtLimit(double percent) => percent > 99;

    /// <summary>"Near limit" from <see cref="Warning"/>, "Nearly out" from <see cref="Critical"/>, "At limit" when used up; empty below.</summary>
    public static string Label(double percent) => IsAtLimit(percent) ? "At limit" : Level(percent) switch { 2 => "Nearly out", 1 => "Near limit", _ => string.Empty };

    /// <summary>0 = normal, 1 = warning (amber), 2 = critical (red).</summary>
    public static int Level(double percent) => percent >= Critical ? 2 : percent >= Warning ? 1 : 0;
}
