using System.Net;
using System.Net.Http.Headers;

namespace PoB2Overlay.PoeApi;

public sealed class PoeRateLimitedException : Exception
{
    public PoeRateLimitedException(TimeSpan wait)
        : base($"Path of Exile API rate limit reached. Try again in {Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds))} seconds.")
    {
        Wait = wait;
    }

    public TimeSpan Wait { get; }
}

/// <summary>
/// Follows the X-Rate-Limit-* and Retry-After headers described at
/// https://www.pathofexile.com/developer/docs#ratelimits. Requests are refused locally while a
/// limit is in force, and the client stops before it would make the hit that trips a rule.
/// </summary>
public sealed class PoeRateLimiter
{
    private readonly object _gate = new();
    private readonly Func<DateTime> _clock;
    private DateTime _blockedUntilUtc = DateTime.MinValue;

    public PoeRateLimiter(Func<DateTime>? clock = null)
    {
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    public void ThrowIfBlocked()
    {
        lock (_gate)
        {
            var now = _clock();
            if (_blockedUntilUtc > now)
            {
                throw new PoeRateLimitedException(_blockedUntilUtc - now);
            }
        }
    }

    public void Observe(HttpStatusCode status, HttpResponseHeaders headers)
    {
        var wait = ComputeWait(status, name => headers.TryGetValues(name, out var v) ? string.Join(",", v) : null);
        if (wait > TimeSpan.Zero)
        {
            lock (_gate)
            {
                var until = _clock() + wait;
                if (until > _blockedUntilUtc)
                {
                    _blockedUntilUtc = until;
                }
            }
        }
    }

    /// <summary>How long to hold off before the next request, given one response's headers.</summary>
    public static TimeSpan ComputeWait(HttpStatusCode status, Func<string, string?> header)
    {
        double waitSeconds = 0;

        if (status == HttpStatusCode.TooManyRequests)
        {
            waitSeconds = double.TryParse(header("Retry-After"), out double retry) ? retry : 60;
        }

        string? rules = header("X-Rate-Limit-Rules");
        if (!string.IsNullOrWhiteSpace(rules))
        {
            foreach (string rawRule in rules.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var limits = ParseTriples(header($"X-Rate-Limit-{rawRule}"));
                var states = ParseTriples(header($"X-Rate-Limit-{rawRule}-State"));
                foreach (var state in states)
                {
                    // State: current hits : period tested : active restriction in seconds.
                    if (state.C > 0)
                    {
                        waitSeconds = Math.Max(waitSeconds, state.C);
                    }

                    var limit = limits.FirstOrDefault(l => l.B == state.B);
                    // Limit: max hits : period : restriction. Stop before the hit that would trip it.
                    if (limit.A > 0 && state.A >= limit.A)
                    {
                        waitSeconds = Math.Max(waitSeconds, limit.B);
                    }
                }
            }
        }

        return TimeSpan.FromSeconds(waitSeconds);
    }

    private static List<(int A, int B, int C)> ParseTriples(string? value)
    {
        var result = new List<(int, int, int)>();
        if (string.IsNullOrWhiteSpace(value))
        {
            return result;
        }

        foreach (string part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] bits = part.Split(':');
            if (bits.Length == 3
                && int.TryParse(bits[0], out int a)
                && int.TryParse(bits[1], out int b)
                && int.TryParse(bits[2], out int c))
            {
                result.Add((a, b, c));
            }
        }
        return result;
    }
}
