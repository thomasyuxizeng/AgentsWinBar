using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>Whether an allowance can be worked on right now.</summary>
public enum AllowanceState
{
    /// <summary>Every window has room.</summary>
    Open,
    /// <summary>A window is at 90% or more: what is left will not carry much work.</summary>
    NearlyOut,
    /// <summary>A window is used up: nothing until it resets.</summary>
    AtLimit
}

/// <summary>How the use so far compares with the time that has passed.</summary>
public enum AllowancePace { Unknown, Spare, Steady, Fast }

/// <summary>
/// One allowance work can be sent to: an account's own windows, or Gemini's separate External pool (Claude and GPT models).
/// The longest window (the week) is the budget: <paramref name="LeftPercent"/> is what remains of it and
/// <paramref name="TimeLeftPercent"/> how much of its time. <paramref name="PerDay"/> is the use a day that finishes it exactly at the
/// reset (null with less than a day to go). <paramref name="Holding"/> is the window that holds the account back when it is not open.
/// </summary>
public sealed record Allowance(string ProviderId, string Name, AllowanceState State, AllowancePace Pace, double LeftPercent,
    double? TimeLeftPercent, DateTime? ResetsAtUtc, double? PerDay, PaceProjection Projection, DashboardWindow? Holding,
    bool HoldingIsBudget, bool IsStale)
{
    /// <summary>Points an hour that would use the budget up by its reset: the higher, the more is lost by not using it.</summary>
    public double? PerHour { get; init; }
}

/// <summary>
/// "Where to work next": every allowance in the order it is best used. Quota does not carry over a reset, so among
/// allowances with room now the first is the one that must be used fastest to be used at all (what is left over the time left);
/// allowances that are nearly out or at a limit follow in the order they come back. A percentage is always of that account's own plan:
/// providers do not state sizes, so accounts are never compared in absolute amounts. No WinUI types, so it is unit tested.
/// </summary>
public static class AllowanceRanking
{
    /// <summary>At least this much would go unused at the current pace before it counts as spare.</summary>
    private const double SparePoints = 15;
    /// <summary>Use must be this far ahead of the clock to count as too fast (one busy hour on Monday is not a trend).</summary>
    private const double FastPoints = 3;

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
            var own = known.Where(w => w.Kind is DashboardWindowKind.Session or DashboardWindowKind.Weekly).ToList();
            if (own.Count == 0) own = known.Where(w => !IsExternal(w)).ToList();
            var stale = provider.UsageIsStale || provider.OldReadingUtc != null || !string.IsNullOrWhiteSpace(provider.Error);
            if (own.Count > 0) allowances.Add(Build(provider.Id, provider.DisplayName, own, now, stale));
            if (external.Count > 0) allowances.Add(Build(provider.Id, $"{provider.DisplayName} External", external, now, stale));
        }
        // OrderBy is stable: equals stay in dashboard order
        return allowances.OrderBy(a => a.State)
            .ThenBy(a => a.State == AllowanceState.Open ? DateTime.MinValue : a.Holding?.ResetsAtUtc ?? DateTime.MaxValue)
            .ThenByDescending(a => a.PerHour ?? -1).ThenByDescending(a => a.LeftPercent).ToList();
    }

    /// <summary>Gemini's shared Claude and GPT pool: a separate allowance with its own windows.</summary>
    public static bool IsExternal(DashboardWindow window) =>
        window.Kind == DashboardWindowKind.Extra && window.Accent == WindowAccent.ClaudeAndOpenAi;

    private static Allowance Build(string id, string name, IReadOnlyList<DashboardWindow> windows, DateTime now, bool stale)
    {
        var budget = windows.OrderByDescending(w => w.WindowMinutes).ThenByDescending(w => w.UsedPercent).First();
        var left = Math.Clamp(100 - budget.UsedPercent, 0, 100);
        // Of several windows out at once, the last to reset is the one that decides when work can go on
        var holding = windows.Where(w => UsageThresholds.IsAtLimit(w.UsedPercent)).OrderByDescending(w => w.ResetsAtUtc ?? DateTime.MaxValue).FirstOrDefault();
        var state = holding != null ? AllowanceState.AtLimit : AllowanceState.Open;
        if (holding == null)
        {
            holding = windows.Where(w => w.UsedPercent >= UsageThresholds.Critical).OrderByDescending(w => w.ResetsAtUtc ?? DateTime.MaxValue).FirstOrDefault();
            if (holding != null) state = AllowanceState.NearlyOut;
        }

        double? hours = budget.ResetsAtUtc is { } reset && DashboardValues.Utc(reset) > now ? (DashboardValues.Utc(reset) - now).TotalHours : null;
        var pace = budget.Pace.Kind switch
        {
            PaceKind.WillRunOut or PaceKind.LimitReached => budget.UsedPercent - (budget.ElapsedPercent ?? 0) >= FastPoints ? AllowancePace.Fast : AllowancePace.Steady,
            PaceKind.OnTrack => 100 - budget.Pace.ProjectedUsedAtReset >= SparePoints ? AllowancePace.Spare : AllowancePace.Steady,
            _ => AllowancePace.Unknown
        };
        return new Allowance(id, name, state, pace, left, budget.ElapsedPercent is { } elapsed ? Math.Clamp(100 - elapsed, 0, 100) : null,
            budget.ResetsAtUtc, hours >= 24 ? left / (hours.Value / 24) : null, budget.Pace, holding, ReferenceEquals(holding, budget), stale)
        {
            PerHour = hours is { } h ? left / Math.Max(h, 0.25) : null
        };
    }

    /// <summary>"45%", rounded down so room is never overstated.</summary>
    public static string LeftText(Allowance allowance) => $"{Math.Floor(allowance.LeftPercent):0}%";

    /// <summary>"1d 5h", or a dash when the reset is unknown or past.</summary>
    public static string ResetsText(Allowance allowance, DateTime nowUtc) =>
        allowance.ResetsAtUtc is { } reset && DashboardValues.Utc(reset) > nowUtc
            ? PaceCalculator.FormatDuration((DashboardValues.Utc(reset) - nowUtc).TotalMinutes) : "—";

    /// <summary>"36%/day" (rounded down), "all" on the last day, or empty when nothing is left or no reset is known.</summary>
    public static string BudgetText(Allowance allowance) =>
        allowance.LeftPercent < 1 || allowance.PerHour == null ? string.Empty
            : allowance.PerDay is { } perDay ? perDay >= 1 ? $"{Math.Floor(perDay):0}%/day" : "<1%/day" : AllOfIt;

    /// <summary>The budget on the last day.</summary>
    public const string AllOfIt = "all";

    /// <summary>
    /// What the row shows of <see cref="NoteText"/>: a chip for what holds the allowance back ("Session 100%", "At limit", "Out in 1d 8h"),
    /// and a quiet value beside it (when a held one is back, or "33% spare"). Empty when there is nothing to know.
    /// </summary>
    public static (PaceMark Mark, string Chip, string Quiet) Mark(Allowance allowance, DateTime nowUtc) => allowance.State switch
    {
        AllowanceState.AtLimit when allowance.HoldingIsBudget => (PaceMark.AtLimit, "At limit", string.Empty),
        AllowanceState.NearlyOut when allowance.HoldingIsBudget => (PaceMark.AtLimit, "Nearly out", string.Empty),
        AllowanceState.AtLimit or AllowanceState.NearlyOut => (PaceMark.AtLimit,
            $"{Title(allowance.Holding)} {Math.Floor(allowance.Holding!.UsedPercent):0}%",
            WindowLine.ResetIn(allowance.Holding.ResetsAtUtc, nowUtc) is { } back ? $"↻ {back}" : string.Empty),
        _ => allowance.Pace switch
        {
            AllowancePace.Fast => (PaceMark.RunsOut, $"Out in {PaceCalculator.FormatDuration(allowance.Projection.MinutesToLimit)}", string.Empty),
            AllowancePace.Spare => (PaceMark.None, string.Empty, $"{Math.Floor(100 - allowance.Projection.ProjectedUsedAtReset):0}% spare"),
            AllowancePace.Steady => (PaceMark.None, string.Empty, "On pace"),
            _ => (PaceMark.None, string.Empty, string.Empty)
        }
    };

    /// <summary>What to know before picking it: what holds it back, how early it runs out, or how much would go unused.</summary>
    public static string NoteText(Allowance allowance, DateTime nowUtc)
    {
        var note = allowance.State switch
        {
            AllowanceState.AtLimit => allowance.HoldingIsBudget ? "At its limit until the reset"
                : $"{Title(allowance.Holding)} at its limit{Back(allowance.Holding, nowUtc)}",
            AllowanceState.NearlyOut => allowance.HoldingIsBudget ? "Nearly used up"
                : $"{Title(allowance.Holding)} {Math.Floor(allowance.Holding!.UsedPercent):0}% used{Back(allowance.Holding, nowUtc)}",
            _ => allowance.Pace switch
            {
                AllowancePace.Fast => $"Runs out in {PaceCalculator.FormatDuration(allowance.Projection.MinutesToLimit)} at this pace",
                AllowancePace.Spare => $"{Math.Floor(100 - allowance.Projection.ProjectedUsedAtReset):0}% would go unused",
                AllowancePace.Steady => "On pace",
                _ => allowance.LeftPercent > 99 ? "Not used yet" : allowance.Projection.Kind == PaceKind.NotStarted ? "Only just started" : string.Empty
            }
        };
        return !allowance.IsStale ? note : note.Length > 0 ? $"{note} · stale" : "Stale reading";
    }

    private static string Title(DashboardWindow? window) => string.IsNullOrWhiteSpace(window?.Title) ? "A window" : window.Title;

    private static string Back(DashboardWindow? window, DateTime nowUtc) => window?.ResetsAtUtc is { } reset && DashboardValues.Utc(reset) > nowUtc
        ? $", back in {PaceCalculator.FormatDuration((DashboardValues.Utc(reset) - nowUtc).TotalMinutes)}" : string.Empty;
}
