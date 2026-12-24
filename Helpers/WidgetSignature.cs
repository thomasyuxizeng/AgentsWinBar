using System.Text;
using AgentsWinBar.Models;

namespace AgentsWinBar.Helpers;

/// <summary>
/// Everything the compact widgets (<see cref="TaskbarWindow"/> and <see cref="OverlayWindow"/>) draw, as text, so unchanged refreshes skip
/// control rebuilds and layout passes.
/// </summary>
public static class WidgetSignature
{
    public static string Compute(IEnumerable<UsageData> providers, bool isLight, DateTime nowUtc,
        Func<string, DateTime?, DateTime?>? resetStamp = null)
    {
        var sb = new StringBuilder();
        sb.Append(isLight ? 'L' : 'D');
        sb.Append(ProviderLogoPaths.Classic ? 'C' : 'N'); // a logo switch redraws the icons
        foreach (var data in providers)
        {
            var bars = WidgetBarSelector.Pick(data);
            sb.Append('|').Append(data.Provider)
              .Append(';').Append(data.AccountLabel)
              .Append(';').Append(data.ServiceStatus?.Indicator)
              .Append(';').Append(StatusDetailCaption.Tooltip(data.ServiceStatus, nowUtc))
              .Append(';').Append(UsageStaleness.Caption(data, nowUtc));
            Bar(data, bars.ElementAtOrDefault(0), "|first");
            Bar(data, bars.ElementAtOrDefault(1), "|second");
        }
        return sb.ToString();

        void Bar(UsageData data, WidgetBar? bar, string key)
        {
            var line = WidgetBarSelector.Line(data, bar, nowUtc);
            var detectedAt = bar?.Window.ResetDetectedAtUtc;
            sb.Append(';').Append(bar?.Title)
              .Append(';').Append(line.UsedPercent)
              .Append(';').Append(line.Percent)
              .Append(';').Append(line.ForecastPercent)
              .Append(';').Append(line.RunsOut)
              .Append(';').Append(line.Tip)
              .Append(';').Append(bar?.Window.ResetFromUsedPercent)
              .Append(';').Append((resetStamp == null ? detectedAt : resetStamp(data.Provider + key, detectedAt))?.Ticks);
        }
    }
}
