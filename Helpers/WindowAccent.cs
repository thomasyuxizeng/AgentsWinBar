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

    /// <summary>OpenAI / GPT models: coloured by its state.</summary>
    OpenAi,

    /// <summary>A pool shared by Claude and GPT models (Antigravity's External quota): an orange to teal gradient, whatever is used.</summary>
    ClaudeAndOpenAi,

    /// <summary>Anything else: coloured by its state.</summary>
    Other
}

public static class WindowAccents
{
    private static readonly string[] ClaudeWords = ["claude", "fable", "sonnet", "opus", "haiku", "anthropic"];
    private static readonly string[] OpenAiWords = ["gpt", "openai", "codex"];

    /// <summary>The bar has a colour of its own that no state changes; the chip and the number say the state.</summary>
    public static bool KeepsColour(WindowAccent accent) => accent is WindowAccent.Claude or WindowAccent.ClaudeAndOpenAi;

    /// <summary>
    /// Works out the accent from a window's title ("Fable only", "Claude and GPT weekly", ...).
    /// A null or empty title means a main window.
    /// </summary>
    public static WindowAccent FromTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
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
