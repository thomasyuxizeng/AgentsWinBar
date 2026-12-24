namespace AgentsWinBar.Helpers;

/// <summary>
/// Display names of the usage windows, the same on every screen: "5-hour", "Weekly", a model ("Fable"), and Antigravity's pool for Claude and
/// GPT models as "External 5-hour" and "External weekly". Under that pool's own heading (<see cref="ExternalGroup"/>) the rows are
/// just "5-hour" and "Weekly" (<see cref="InGroup"/>).
/// </summary>
public static class WindowTitles
{
    public const string FiveHour = "5-hour";
    public const string Weekly = "Weekly";
    /// <summary>The heading over the rows of the External pool.</summary>
    public const string ExternalGroup = "Claude and GPT models";
    private const string External = "External";

    /// <summary>
    /// "Fable only" becomes "Fable"; "Claude and GPT 5-hour" and "Claude and GPT weekly", also in the short forms older readings were
    /// saved with ("External 5h", "External 7d"), become "External 5-hour" and "External weekly". Any other title is returned trimmed and unchanged.
    /// </summary>
    public static string Short(string? title)
    {
        var text = (title ?? string.Empty).Trim();
        if (text.Length == 0) return text;

        text = text.Replace("Claude and GPT", External, StringComparison.OrdinalIgnoreCase);
        if (text.EndsWith(" only", StringComparison.OrdinalIgnoreCase)) text = text[..^5];
        if (text.Equals("External 5h", StringComparison.OrdinalIgnoreCase)) return "External 5-hour";
        return text.Equals("External 7d", StringComparison.OrdinalIgnoreCase) ? "External weekly" : text;
    }

    /// <summary>The External pool's windows, which are listed under their own heading.</summary>
    public static bool IsExternal(string? title) => title?.StartsWith(External, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>The name under its group's heading: "External weekly" is "Weekly" there; any other name is unchanged.</summary>
    public static string InGroup(string title)
    {
        if (!IsExternal(title)) return title;
        var rest = title[External.Length..].Trim();
        return rest.Length == 0 ? title : char.ToUpperInvariant(rest[0]) + rest[1..];
    }

    /// <summary>The name after its provider's: "Claude weekly", "Gemini External weekly", "Claude Fable".</summary>
    public static string AfterProvider(string title) => title == Weekly ? "weekly" : title;

    /// <summary>The label beside a bar on the taskbar strip and the overlay: "5h", "Week", "Fable", "Ext. week".</summary>
    public static string Mini(string title) => IsExternal(title) ? $"Ext. {Unit(InGroup(title)).ToLowerInvariant()}" : Unit(title);

    private static string Unit(string title) => title switch { FiveHour => "5h", Weekly => "Week", _ => title };
}
