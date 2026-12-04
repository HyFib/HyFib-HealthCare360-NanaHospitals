using System.Diagnostics.CodeAnalysis;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A series counts each number in the period its row is in once the number has the row (review of 2 December 2026, PF-3).
/// Two numbers asked for at midnight on two servers, or one held up: the one that read the clock just before midnight may
/// take the row after one that read it just after. Deciding its period before the row's lock, it started the old year again
/// from 1, issuing its first number a second time, and the next number started the new year again from 1 too. On a real
/// PostgreSQL, with the first number of the new year holding the row while the late one waits for it.
/// </summary>
public sealed class NumberSeriesPeriodTests(HospitalServer server)
{
    private static readonly DateTimeOffset LastSecondOf2026 = new(2026, 12, 31, 23, 59, 59, TimeSpan.FromHours(5.5));
    private static readonly DateTimeOffset FirstSecondOf2027 = new(2027, 1, 1, 0, 0, 1, TimeSpan.FromHours(5.5));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_number_that_read_the_clock_before_midnight_but_took_the_series_after_one_of_the_new_year_counts_on_in_the_new_year()
    {
        // A series of the test's own, so no other test's numbers move.
        var series = new NumberSeriesDefinition("it.period." + Guid.NewGuid().ToString("N")[..10], "IT period", "Tests", "R{YY}-{SEQ:4}", NumberResetPolicy.Yearly, 24)
        {
            Hidden = true,
            PerFacility = false,
        };
        var issued = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            issued.Add(await IssueAsync(series, LastSecondOf2026.AddHours(-1)));
        }

        issued.ShouldBe(["R26-0001", "R26-0002", "R26-0003"]);

        // The first number of 2027 holds the series' row, in its transaction.
        await using var newYear = server.Services.CreateAsyncScope();
        var newYearDb = newYear.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await using var newYearTransaction = await newYearDb.Database.BeginTransactionAsync(Ct);
        issued.Add(await Numbers(newYear, newYearDb, FirstSecondOf2027).NextAsync(series, null, Ct));

        // A number whose server read the clock a second before midnight now waits for the row.
        await using var late = server.Services.CreateAsyncScope();
        var lateDb = late.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await using var lateTransaction = await lateDb.Database.BeginTransactionAsync(Ct);
        var lateNumber = Numbers(late, lateDb, LastSecondOf2026).NextAsync(series, null, Ct);
        await WaitUntilWaitingForTheRowAsync();
        lateNumber.IsCompleted.ShouldBeFalse();

        await newYearTransaction.CommitAsync(Ct);
        issued.Add(await lateNumber);
        await lateTransaction.CommitAsync(Ct);
        issued.Add(await IssueAsync(series, FirstSecondOf2027.AddSeconds(5)));

        issued.ShouldBe(["R26-0001", "R26-0002", "R26-0003", "R27-0001", "R27-0002", "R27-0003"],
            "the late number counts on in 2027, dated in it, and the next one after it");
        issued.ShouldBeUnique();
    }

    private async Task<string> IssueAsync(NumberSeriesDefinition series, DateTimeOffset at)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        return await Numbers(scope, db, at).NextAsync(series, null, Ct);
    }

    /// <summary>The series' allocation, on a clock stopped at <paramref name="at"/>.</summary>
    private static NumberSeriesService Numbers(AsyncServiceScope scope, HospitalDbContext db, DateTimeOffset at) =>
        new(db, scope.ServiceProvider.GetRequiredService<NumberSeriesCatalog>(), scope.ServiceProvider.GetRequiredService<IMemoryCache>(), new StoppedClock(at));

    /// <summary>Until a statement on the number series waits for a row lock another transaction holds.</summary>
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The test's own query.")]
    private async Task WaitUntilWaitingForTheRowAsync()
    {
        await using var connection = new NpgsqlConnection(server.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            await using var command = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query LIKE '%platform.number_series%'", connection);
            if ((long)(await command.ExecuteScalarAsync(Ct) ?? 0L) > 0)
            {
                return;
            }

            DateTime.UtcNow.ShouldBeLessThan(deadline, "the late number waits for the row the first number of 2027 holds");
            await Task.Delay(50, Ct);
        }
    }

    private sealed class StoppedClock(DateTimeOffset at) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => at.ToUniversalTime();
    }
}
