using System.Data;
using System.Data.Common;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Services;
using HyFib.HealthCare360.Modules.Patients;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Modules;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using static HyFib.HealthCare360.Modules.Diagnostics.Tests.TestData;

namespace HyFib.HealthCare360.Modules.Diagnostics.Tests.Laboratory;

/// <summary>
/// A sample is stored whole or not at all: when the sink fails (an exception, or a refusal) whatever it had changed in
/// the context is forgotten, so no later save through the same context writes half of it.
/// </summary>
public sealed class InstrumentResultSinkTests
{
    private static InstrumentResultMessage Message() => new("NOPE", "000000999", [], "raw", Now);

    private static (InstrumentResultSink Sink, HospitalDbContext Db) Build(bool answersWithNoRows)
    {
        var builder = new DbContextOptionsBuilder<HospitalDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=none;Timeout=2") // refuses the connection
            .UseSnakeCaseNamingConvention();
        if (answersWithNoRows)
        {
            builder.AddInterceptors(new NoConnection(), new NoRows());
        }

        var db = new HospitalDbContext(builder.Options, new ModuleCatalog([new PatientsModule(), new DiagnosticsModule()]));
        // Only the instrument look-up runs before the sample fails: the other collaborators are never reached.
        var sink = new InstrumentResultSink(db, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!,
            TimeProvider.System, NullLogger<InstrumentResultSink>.Instance);
        return (sink, db);
    }

    private static void TrackSomething(HospitalDbContext db) =>
        db.Attach(new LabInstrument { Id = Guid.CreateVersion7(), FacilityId = Guid.CreateVersion7(), Code = "EM360", Name = "Analyser" }).State = EntityState.Modified;

    [Fact]
    public async Task A_sample_that_throws_leaves_nothing_tracked_for_the_next_save()
    {
        var (sink, db) = Build(answersWithNoRows: false);
        await using var _ = db;
        TrackSomething(db);
        db.ChangeTracker.Entries().ShouldNotBeEmpty();

        await Should.ThrowAsync<Exception>(() => sink.ReceiveAsync(Message(), TestContext.Current.CancellationToken));

        db.ChangeTracker.Entries().ShouldBeEmpty();
    }

    [Fact]
    public async Task A_sample_that_is_refused_leaves_nothing_tracked_for_the_next_save()
    {
        var (sink, db) = Build(answersWithNoRows: true);
        await using var _ = db;
        TrackSomething(db);

        var result = await sink.ReceiveAsync(Message(), TestContext.Current.CancellationToken);

        result.IsFailure.ShouldBeTrue();
        result.Error!.Code.ShouldBe("lab.instrument_unknown");
        db.ChangeTracker.Entries().ShouldBeEmpty();
    }

    /// <summary>Answers every query with no rows, without a database.</summary>
    private sealed class NoConnection : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            new(InterceptionResult.Suppress());
    }

    private sealed class NoRows : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) =>
            new(InterceptionResult<DbDataReader>.SuppressWithResult(new DataTable().CreateDataReader()));
    }
}
