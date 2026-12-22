using System.Globalization;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Http;

/// <summary>
/// The limit on guessing staff passwords from one address (SEC-06): at most <see cref="RateLimitOptions.SignIn"/> failed
/// sign-ins in each window, whichever accounts they are for. A sign-in that succeeds is no guess and is not counted, so the
/// staff at the terminals of one computer (vCloudPoint, Remote Desktop), who all share its address, can sign in together at
/// the start of a shift.
/// </summary>
/// <remarks>
/// Whether an attempt fails is known only once it is judged, so no more are judged at once than could all fail within the
/// limit; the others wait their turn. However many a script sends at the same moment, it never gets more wrong passwords
/// judged in a window than when every attempt counted.
/// </remarks>
public sealed class SignInAttempts(IOptions<PlatformOptions> options, TimeProvider time)
{
    /// <summary>How many attempts from one address may wait their turn; more are refused at once.</summary>
    internal const int MaxWaiting = 100;

    /// <summary>How long an attempt waits its turn before it is refused.</summary>
    internal static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(15);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Address> _addresses = new(StringComparer.Ordinal);
    private DateTimeOffset _swept;

    /// <summary>An attempt's turn, or how long the address has to wait before it may try again.</summary>
    internal readonly record struct Turn(bool Granted, TimeSpan RetryAfter);

    /// <summary>
    /// Waits for the turn of an attempt from <paramref name="address"/>. Granted, it must be ended with <see cref="End"/>;
    /// refused when the address has used up its failures, or too many of its attempts wait already.
    /// </summary>
    internal async Task<Turn> BeginAsync(string address, CancellationToken cancellationToken)
    {
        var limit = options.Value.RateLimits.SignIn;
        var deadline = time.GetUtcNow() + MaxWait;
        while (true)
        {
            Task changed;
            Address state;
            TimeSpan left;
            lock (_gate)
            {
                var now = time.GetUtcNow();
                Sweep(now, limit.Window);
                if (!_addresses.TryGetValue(address, out state!))
                {
                    _addresses[address] = state = new Address();
                }

                if (state.Failures > 0 && now >= state.WindowEndsAt)
                {
                    state.Failures = 0;
                }

                if (state.Failures >= limit.PermitLimit)
                {
                    return new Turn(false, state.WindowEndsAt - now);
                }

                if (state.Failures + state.Judging < limit.PermitLimit)
                {
                    state.Judging++;
                    return new Turn(true, TimeSpan.Zero);
                }

                left = deadline - now;
                if (state.Waiting >= MaxWaiting || left <= TimeSpan.Zero)
                {
                    return new Turn(false, TimeSpan.FromSeconds(1));
                }

                state.Waiting++;
                changed = state.Changed.Task;
            }

            try
            {
                await changed.WaitAsync(left, time, cancellationToken);
            }
            catch (TimeoutException)
            {
                // Looked at once more, and refused.
            }
            finally
            {
                lock (_gate)
                {
                    state.Waiting--;
                }
            }
        }
    }

    /// <summary>Ends the turn of an attempt from <paramref name="address"/>; one that <paramref name="failed"/> counts.</summary>
    internal void End(string address, bool failed)
    {
        TaskCompletionSource changed;
        lock (_gate)
        {
            var state = _addresses[address];
            state.Judging--;
            if (failed)
            {
                var now = time.GetUtcNow();
                if (state.Failures == 0 || now >= state.WindowEndsAt)
                {
                    state.Failures = 0;
                    state.WindowEndsAt = now + options.Value.RateLimits.SignIn.Window;
                }

                state.Failures++;
            }

            changed = state.Changed;
            state.Changed = NewSignal();
        }

        changed.TrySetResult();
    }

    /// <summary>How many addresses are kept now (for the tests).</summary>
    internal int Kept
    {
        get
        {
            lock (_gate)
            {
                return _addresses.Count;
            }
        }
    }

    // Once a window, forgets the addresses with nothing to remember, so a script changing its address fills no memory.
    private void Sweep(DateTimeOffset now, TimeSpan window)
    {
        if (now - _swept < window)
        {
            return;
        }

        _swept = now;
        foreach (var (key, state) in _addresses)
        {
            if (state.Judging == 0 && state.Waiting == 0 && (state.Failures == 0 || now >= state.WindowEndsAt))
            {
                _addresses.Remove(key);
            }
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Address
    {
        public int Failures;
        public int Judging;
        public int Waiting;
        public DateTimeOffset WindowEndsAt;
        public TaskCompletionSource Changed = NewSignal();
    }
}

public static class SignInAttemptLimit
{
    /// <summary>
    /// Limits the endpoint's failed attempts per address (<see cref="SignInAttempts"/>). A node of several also counts every
    /// attempt, failed or not, for the hospital (<see cref="ClusterRateLimits.SignIn"/>), as it did before: only a count
    /// made before the password is judged holds across servers.
    /// </summary>
    public static TBuilder RequireSignInAttemptLimit<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter(new ClusterRateLimitFilter(ClusterRateLimits.SignIn));
        builder.AddEndpointFilter(new SignInAttemptFilter());
        return builder;
    }
}

/// <summary>Refuses an attempt over the limit with 429 and <c>Retry-After</c>, as the rate limiter does.</summary>
internal sealed class SignInAttemptFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var attempts = http.RequestServices.GetRequiredService<SignInAttempts>();
        var address = RateLimitPolicies.ClientKey(http);
        var turn = await attempts.BeginAsync(address, http.RequestAborted);
        if (!turn.Granted)
        {
            http.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(turn.RetryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        }

        // Anything but a success counts: a refusal, a request that is not valid, an attempt given up or that failed here.
        var succeeded = false;
        try
        {
            var result = await next(context);
            succeeded = Succeeded(result);
            return result;
        }
        finally
        {
            attempts.End(address, failed: !succeeded);
        }
    }

    internal static bool Succeeded(object? result)
    {
        while (result is INestedHttpResult nested)
        {
            result = nested.Result;
        }

        return result is IStatusCodeHttpResult { StatusCode: >= 200 and < 300 };
    }
}
