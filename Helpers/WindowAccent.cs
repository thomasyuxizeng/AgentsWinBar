namespace AgentsWinBar.Helpers;

/// <summary>
/// Which provider's models a usage window belongs to; decides the colour of its bar.
/// </summary>
public enum WindowAccent
{
    /// <summary>A main window (5-hour, weekly): coloured by its state.</summary>
    None,

    /// <summary>Anthropic / Claude models (e.g. "Fable"): Anthropic orange, whatever is used.</summary>
    Claude,

    /// <summary>OpenAI / GPT models: teal, until its state takes over.</summary>
    OpenAi,

    /// <summary>A pool shared by Claude and GPT models (Antigravity's External quota): an orange to teal gradient, whatever is used.</summary>
    ClaudeAndOpenAi,

    /// <summary>Any other extra window: teal, until its state takes over.</summary>
    Other
}

public static class WindowAccents
{
    private static readonly string[] ClaudeWords = ["claude", "fable", "sonnet", "opus", "haiku", "anthropic"];
    private static readonly string[] OpenAiWords = ["gpt", "openai", "codex"];

    /// <summary>The bar has a colour of its own that no state changes; its number says the state.</summary>
    public static bool KeepsColour(WindowAccent accent) => accent is WindowAccent.Claude or WindowAccent.ClaudeAndOpenAi;

    /// <summary>
    /// Works out the accent from a window's title ("Fable only", "Claude and GPT weekly", ...).
    /// No title, or a plain length ("5-hour", "Weekly"), means a main window.
    /// </summary>
    public static WindowAccent FromTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title) || title == WindowTitles.Weekly || title.EndsWith(WindowTitles.Estimated, StringComparison.Ordinal) || title.EndsWith("-hour", StringComparison.Ordinal) && !title.Contains(' '))
        {
            return WindowAccent.None;
        }

        var lower = title.ToLowerInvariant();

        // "External 5-hour" / "External weekly" is Antigravity's shared Claude and GPT pool (see WindowTitles.Short)
        if (lower.StartsWith("external", StringComparison.Ordinal))
        {
            return WindowAccent.ClaudeAndOpenAi;
        }

        var claude = ClaudeWords.Any(lower.Contains);
        var openAi = OpenAiWords.Any(lower.Contains);

        return (claude, openAi) switch
        {
            (true, true) => WindowAccent.ClaudeAndOpenAi,
            (true, false) => WindowAccent.Claude,
            (false, true) => WindowAccent.OpenAi,
            _ => WindowAccent.Other
        };
    }
}
