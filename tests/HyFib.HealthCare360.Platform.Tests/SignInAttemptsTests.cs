using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace HyFib.HealthCare360.Platform.Tests;

/// <summary>The limit on failed staff sign-ins per address (<see cref="SignInAttempts"/>): ten in a minute by default.</summary>
public sealed class SignInAttemptsTests
{
    private const string Computer = "192.168.1.10";
    private readonly Clock _time = new();
    private readonly SignInAttempts _attempts;

    public SignInAttemptsTests() => _attempts = new SignInAttempts(Options.Create(new PlatformOptions()), _time);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sign_ins_that_succeed_are_never_counted()
    {
        for (var i = 0; i < 50; i++)
        {
            (await _attempts.BeginAsync(Computer, Ct)).Granted.ShouldBeTrue();
            _attempts.End(Computer, failed: false);
        }
    }

    [Fact]
    public async Task Ten_failures_use_up_the_window_and_the_next_window_starts_again()
    {
        await FailAsync(10);

        var refused = await _attempts.BeginAsync(Computer, Ct);
        refused.Granted.ShouldBeFalse();
        refused.RetryAfter.ShouldBe(TimeSpan.FromMinutes(1));
        (await _attempts.BeginAsync("192.168.1.11", Ct)).Granted.ShouldBeTrue("another computer has a budget of its own");

        _time.Advance(TimeSpan.FromMinutes(1));
        (await _attempts.BeginAsync(Computer, Ct)).Granted.ShouldBeTrue();
    }

    [Fact]
    public async Task No_more_are_judged_at_once_than_may_fail()
    {
        for (var i = 0; i < 10; i++)
        {
            (await _attempts.BeginAsync(Computer, Ct)).Granted.ShouldBeTrue();
        }

        var eleventh = _attempts.BeginAsync(Computer, Ct);
        eleventh.IsCompleted.ShouldBeFalse("ten are being judged, and all may fail");

        _attempts.End(Computer, failed: false);
        (await eleventh).Granted.ShouldBeTrue();

        // Now one waits, and every one being judged fails.
        var last = _attempts.BeginAsync(Computer, Ct);
        for (var i = 0; i < 10; i++)
        {
            _attempts.End(Computer, failed: true);
        }

        (await last).Granted.ShouldBeFalse();
    }

    [Fact]
    public async Task An_attempt_that_waits_too_long_is_refused()
    {
        for (var i = 0; i < 10; i++)
        {
            await _attempts.BeginAsync(Computer, Ct);
        }

        var waiting = _attempts.BeginAsync(Computer, Ct);
        _time.Advance(SignInAttempts.MaxWait);

        (await waiting).Granted.ShouldBeFalse();
    }

    [Fact]
    public async Task Only_so_many_wait()
    {
        for (var i = 0; i < 10; i++)
        {
            await _attempts.BeginAsync(Computer, Ct);
        }

        var waiting = Enumerable.Range(0, SignInAttempts.MaxWaiting).Select(_ => _attempts.BeginAsync(Computer, Ct)).ToList();
        waiting.ShouldAllBe(w => !w.IsCompleted);

        (await _attempts.BeginAsync(Computer, Ct)).Granted.ShouldBeFalse();
    }

    [Fact]
    public async Task Addresses_with_nothing_to_remember_are_forgotten()
    {
        for (var i = 0; i < 500; i++)
        {
            await _attempts.BeginAsync($"2001:db8:{i:x}::", Ct);
            _attempts.End($"2001:db8:{i:x}::", failed: true);
        }

        _time.Advance(TimeSpan.FromMinutes(2));
        await _attempts.BeginAsync(Computer, Ct);

        _attempts.Kept.ShouldBe(1);
    }

    [Fact]
    public void Only_a_success_is_one()
    {
        SignInAttemptFilter.Succeeded(TypedResults.Ok("signed in")).ShouldBeTrue();
        SignInAttemptFilter.Succeeded(TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized)).ShouldBeFalse();
        SignInAttemptFilter.Succeeded(TypedResults.ValidationProblem(new Dictionary<string, string[]>())).ShouldBeFalse();
        SignInAttemptFilter.Succeeded(null).ShouldBeFalse();
    }

    private async Task FailAsync(int times)
    {
        for (var i = 0; i < times; i++)
        {
            (await _attempts.BeginAsync(Computer, Ct)).Granted.ShouldBeTrue();
            _attempts.End(Computer, failed: true);
        }
    }

    /// <summary>A clock the test moves, whose timers go off when it passes them.</summary>
    private sealed class Clock : TimeProvider
    {
        private readonly List<Timer> _timers = [];
        private DateTimeOffset _now = new(2026, 12, 22, 2, 30, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by)
        {
            _now += by;
            foreach (var timer in _timers.Where(t => t.Due <= _now).ToList())
            {
                timer.Dispose();
                timer.Callback(timer.State);
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new Timer(_timers, callback, state) { Due = dueTime < TimeSpan.Zero ? DateTimeOffset.MaxValue : _now + dueTime };
            _timers.Add(timer);
            return timer;
        }

        private sealed record Timer(List<Timer> All, TimerCallback Callback, object? State) : ITimer
        {
            public DateTimeOffset Due { get; init; }

            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose() => All.RemoveAll(t => ReferenceEquals(t, this));

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
