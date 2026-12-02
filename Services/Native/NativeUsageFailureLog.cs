using Microsoft.Extensions.Logging;

namespace AgentsWinBar.Services.Native;

internal interface INativeUsageFailureSource
{
    NativeUsageFailureLog FailureLog { get; }
}

/// <summary>Tracks the last reported failure and the time without a fresh reading for one provider.</summary>
internal sealed class NativeUsageFailureLog(string provider, TimeProvider clock)
{
    private enum Failure { SignInMissing, SignInExpired, Timeout }

    private readonly Lock _gate = new();
    private Failure? _failure;
    private DateTimeOffset _failedSince;

    public void Observe(NativeUsageResult result, ILogger logger)
    {
        switch (result.Status)
        {
            case NativeUsageStatus.SignInMissing:
                Report(Failure.SignInMissing, logger);
                break;
            case NativeUsageStatus.SignInExpired:
                Report(Failure.SignInExpired, logger, result.ExpiredFor.GetValueOrDefault());
                break;
            case NativeUsageStatus.Ok when result.HasUsage && !result.Cached:
                Recovered(logger);
                break;
        }
    }

    public void TimedOut(ILogger logger) => Report(Failure.Timeout, logger);

    public void Recovered(ILogger logger)
    {
        lock (_gate)
        {
            if (_failure == null) return;
            var duration = clock.GetUtcNow() - _failedSince;
            _failure = null;
            logger.LogWarning("{Provider} native usage recovered after {Duration:c}", provider,
                duration < TimeSpan.Zero ? TimeSpan.Zero : duration);
        }
    }

    private void Report(Failure failure, ILogger logger, TimeSpan expiredFor = default)
    {
        lock (_gate)
        {
            if (_failure == failure) return;
            if (_failure == null) _failedSince = clock.GetUtcNow();
            _failure = failure;
            switch (failure)
            {
                case Failure.SignInMissing:
                    logger.LogWarning("{Provider} native sign-in is missing", provider);
                    break;
                case Failure.SignInExpired:
                    logger.LogWarning("{Provider} native sign-in expired {ExpiredFor:c} ago", provider, expiredFor);
                    break;
                case Failure.Timeout:
                    logger.LogWarning("{Provider} native usage request timed out", provider);
                    break;
            }
        }
    }
}
