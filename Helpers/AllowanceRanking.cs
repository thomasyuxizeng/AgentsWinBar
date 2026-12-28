using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>Whether an allowance can be worked on right now.</summary>
public enum AllowanceState
{
    /// <summary>Every window has room.</summary>
    Open,
    /// <summary>A window is at 90% or more, or runs out soon (<see cref="ChipRule.RunsOutSoon"/>): what is left will not carry much work.</summary>
    NearlyOut,
    /// <summary>A window is used up: nothing until it resets.</summary>
    AtLimit
}

/// <summary>
/// One allowance work can be sent to: an account's own windows, or Gemini's separate External pool (Claude and GPT models).
/// The longest window (the week) is the budget: <paramref name="Line"/> is that window as its card shows it and
/// <paramref name="LeftPercent"/> what remains of it. <paramref name="PerDay"/> is the use a day that finishes it exactly at the
/// reset (null with less than a day to go). <paramref name="Holding"/> is the window that holds the account back when it is not open.
/// <paramref name="OldReadingUtc"/> is when the numbers were read, when they could not be refreshed since.
/// </summary>
public sealed record Allowance(string ProviderId, string Name, AllowanceState State, WindowLine Line, double LeftPercent,
    double? PerDay, PaceProjection Projection, DashboardWindow? Holding, bool HoldingIsBudget, DateTime? OldReadingUtc)
{
    /// <summary>Points an hour that would use the budget up by its reset: the higher, the more is lost by not using it.</summary>
    public double? PerHour { get; init; }

    /// <summary>The account's 5-hour window, which can stop the work long before the week does; null without one.</summary>
    public WindowLine? Session { get; init; }
}

/// <summary>
/// "Where to work next": every allowance in the order it is best used. Quota does not carry over a reset, so among
/// allowances with room now the first is the one that must be used fastest to be used at all (what is left over the time left);
/// allowances that are nearly out or at a limit follow in the order they come back, and those with old numbers come last. A percentage is
/// always of that account's own plan: providers do not state sizes, so accounts are never compared in absolute amounts. No WinUI types, so
/// it is unit tested.
/// </summary>
public static class AllowanceRanking
{
    private const int WeekMinutes = 7 * 1440;
    private const int SessionMinutes = 300;

    public static IReadOnlyList<Allowance> Rank(IEnumerable<DashboardProvider>? providers, DateTime nowUtc)
    {
        var now = DashboardValues.Utc(nowUtc);
        var allowances = new List<Allowance>();
        foreach (var provider in providers ?? [])
        {
            if (provider == null || provider.AuthRequired) continue;
            var known = provider.Windows.Where(w => w.UsedPercentKnown).ToList();
            var external = known.Where(IsExternal).ToList();
            // A window for one model ("Fable only") limits that model, not the account: it counts only when nothing else is known
            var own = known.Where(w => w.Kind is DashboardWindowKind.Session or DashboardWindowKind.Weekly || w.Title == WindowTitles.Monthly).ToList();
            if (own.Count == 0) own = known.Where(w => !IsExternal(w)).ToList();
            var oldReading = DashboardGlance.OldReadingUtc(provider);
            if (own.Count > 0) allowances.Add(Build(provider.Id, provider.DisplayName, own, now, oldReading));
            if (external.Count > 0) allowances.Add(Build(provider.Id, $"{provider.DisplayName} External", external, now, oldReading));
        }
        // OrderBy is stable: equals stay in dashboard order
        return allowances.OrderBy(a => a.OldReadingUtc != null).ThenBy(a => a.State)
            .ThenBy(a => a.State == AllowanceState.Open ? DateTime.MinValue : a.Holding?.ResetsAtUtc ?? DateTime.MaxValue)
            .ThenByDescending(a => a.PerHour ?? -1).ThenByDescending(a => a.LeftPercent).ToList();
    }

    /// <summary>Gemini's shared Claude and GPT pool: a separate allowance with its own windows.</summary>
    public static bool IsExternal(DashboardWindow window) =>
        window.Kind == DashboardWindowKind.Extra && window.Accent == WindowAccent.ClaudeAndOpenAi;

    private static Allowance Build(string id, string name, IReadOnlyList<DashboardWindow> windows, DateTime now, DateTime? oldReading)
    {
        var budget = windows.OrderByDescending(w => w.WindowMinutes).ThenByDescending(w => w.UsedPercent).First();
        var left = Math.Clamp(100 - budget.UsedPercent, 0, 100);
        // Of several windows out at once, the last to reset is the one that decides when work can go on
        var holding = windows.Where(w => UsageThresholds.IsAtLimit(w.UsedPercent)).OrderByDescending(w => w.ResetsAtUtc ?? DateTime.MaxValue).FirstOrDefault();
        var state = holding != null ? AllowanceState.AtLimit : AllowanceState.Open;
        if (holding == null)
        {
            holding = windows.Where(w => w.UsedPercent >= UsageThresholds.Critical || ChipRule.RunsOutSoon(w.Pace)).OrderByDescending(w => w.ResetsAtUtc ?? DateTime.MaxValue).FirstOrDefault();
            if (holding != null) state = AllowanceState.NearlyOut;
        }

        double? hours = budget.ResetsAtUtc is { } reset && DashboardValues.Utc(reset) > now ? (DashboardValues.Utc(reset) - now).TotalHours : null;
        // The column is headed "Weekly used": another window says which it is
        if (budget.Kind != DashboardWindowKind.Weekly && budget.WindowMinutes != WeekMinutes) name = $"{name} {WindowTitles.AfterProvider(WindowTitles.InGroup(budget.Title))}";
        var line = WindowLine.For(budget, now, oldReading);
        var session = windows.FirstOrDefault(w => w.WindowMinutes == SessionMinutes);
        return new Allowance(id, name, state, line, left, hours >= 24 ? left / (hours.Value / 24) : null,
            budget.Pace, holding, ReferenceEquals(holding, budget), oldReading)
        {
            PerHour = hours is { } h ? left / Math.Max(h, 0.25) : null,
            Session = session == null ? null : ReferenceEquals(session, budget) ? line : WindowLine.For(session, now, oldReading)
        };
    }

    /// <summary>Can be pointed at as the one to use next: open, with something left, and known to be so.</summary>
    public static bool CanUseNext(Allowance allowance) =>
        allowance is { State: AllowanceState.Open, OldReadingUtc: null, LeftPercent: >= 1 };

    /// <summary>"36%" (rounded down, so room is never overstated), what is left on the last day, a dash when the reset is unknown or the reading is old.</summary>
    public static string LeftPerDay(Allowance allowance) => allowance.OldReadingUtc != null || allowance.PerHour == null ? WindowLine.NoValue
        : (allowance.PerDay ?? allowance.LeftPercent) is var share && share > 0 && share < 1 ? "<1%" : $"{Math.Floor(share):0}%";

    /// <summary>"33%": what would be left over at the reset at this pace; a dash without a forecast.</summary>
    public static string Unused(Allowance allowance) => allowance.Line.Mark switch
    {
        PaceMark.AtLimit or PaceMark.RunsOut => "0%",
        PaceMark.Forecast => $"{Math.Max(0, 100 - Math.Round(allowance.Projection.ProjectedUsedAtReset)):0}%",
        _ => WindowLine.NoValue
    };

    /// <summary>The 5-hour column: "62%", "Locked" while the week is used up, a dash without a session.</summary>
    public static string SessionUsed(Allowance allowance) => allowance.Session is not { } session ? WindowLine.NoValue
        : session.Mark == PaceMark.Locked ? session.AtReset : session.Percent;

    /// <summary>"5-hour: 100% used, back in 2h 30m": the session in words, with what it does to the account; null without one.</summary>
    private static string? SessionTip(Allowance allowance)
    {
        if (allowance.Session is not { } session) return null;
        if (session.Mark == PaceMark.Locked) return $"{WindowTitles.InGroup(session.Title)}: locked, weekly limit used up";
        if (session.Percent == WindowLine.NoValue) return null;
        var use = $"{WindowTitles.InGroup(session.Title)}: {session.Percent} used";
        return session.Mark switch
        {
            PaceMark.AtLimit => $"{use}, {(session.Reset == WindowLine.NoValue ? "at limit" : $"back in {session.Reset}")}",
            PaceMark.RunsOut => $"{use}, {char.ToLowerInvariant(session.AtReset[0])}{session.AtReset[1..]}",
            _ => use
        };
    }

    /// <summary>The row in full for its tooltip, one labelled fact a line.</summary>
    public static string Tip(Allowance allowance)
    {
        var perDay = LeftPerDay(allowance);
        var unused = Unused(allowance);
        return string.Join('\n', new[]
        {
            $"{allowance.Name}: {allowance.Line.Tip}",
            perDay == WindowLine.NoValue ? null : $"Left per day until the reset: {perDay}",
            unused == WindowLine.NoValue ? null : $"Unused at the reset at this pace: {unused}",
            ReferenceEquals(allowance.Session, allowance.Line) ? null : SessionTip(allowance)
        }.Where(line => !string.IsNullOrEmpty(line)));
    }
}
