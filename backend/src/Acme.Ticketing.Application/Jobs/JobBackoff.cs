namespace Acme.Ticketing.Application.Jobs;

/// <summary>Pure backoff curves (research R72, R73); overflow-safe for any count.</summary>
public static class JobBackoff
{
    public const int MaxRunRetryWaitSeconds = 60;

    private const int MaxExponent = 30;

    /// <summary>Wait after the <paramref name="consecutiveFailures"/>-th failure of one item: <c>min(cap, base × 2^(n−1))</c>.</summary>
    public static TimeSpan ItemBackoff(int consecutiveFailures, int baseSeconds, int maxSeconds)
    {
        var exponent = Math.Clamp(consecutiveFailures - 1, 0, MaxExponent);
        var seconds = Math.Min((long)baseSeconds << exponent, maxSeconds);
        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>Wait before retry number <paramref name="attempt"/> (1 = first retry) of a failed run: <c>base × 2^(k−1)</c>, at most 60 s.</summary>
    public static TimeSpan RunRetryWait(int attempt, int baseSeconds)
    {
        var exponent = Math.Clamp(attempt - 1, 0, MaxExponent);
        var seconds = Math.Min((long)baseSeconds << exponent, MaxRunRetryWaitSeconds);
        return TimeSpan.FromSeconds(seconds);
    }
}
