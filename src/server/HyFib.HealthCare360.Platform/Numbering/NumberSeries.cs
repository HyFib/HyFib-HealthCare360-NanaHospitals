using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Caching.Memory;

namespace HyFib.HealthCare360.Platform.Numbering;

/// <summary>When a series' counter starts again from 1 (in the hospital's time zone).</summary>
public enum NumberResetPolicy
{
    Never = 0,
    Yearly,
    Monthly,
    Daily,
}

/// <summary>
/// The counter and format of one <see cref="NumberSeriesDefinition"/> (for one facility, or shared by all). Allocation
/// increments the row inside the caller's transaction, so numbers are gap-free when the caller commits atomically.
/// A row appears when an administrator sets the format or when the first number is issued, whichever comes first.
/// </summary>
public sealed class NumberSeries : AuditableEntity
{
    /// <summary>Null = shared across facilities (for example UHID across a hospital chain).</summary>
    public Guid? FacilityId { get; set; }
    public string Key { get; set; } = string.Empty;
    public string Format { get; set; } = "{FAC}{YY}{SEQ:6}";

    /// <summary>The last number issued in <see cref="CurrentPeriod"/> (0 before the first).</summary>
    public long CurrentValue { get; set; }
    public NumberResetPolicy ResetPolicy { get; set; }

    /// <summary>The period <see cref="CurrentValue"/> counts in: "yyyy", "yyyyMM", "yyyyMMdd", or null when it never restarts.</summary>
    public string? CurrentPeriod { get; set; }
}

internal sealed class NumberSeriesConfiguration : IEntityTypeConfiguration<NumberSeries>
{
    public void Configure(EntityTypeBuilder<NumberSeries> b)
    {
        b.ToTable("number_series", "platform");
        b.Property(x => x.Key).HasMaxLength(64);
        b.Property(x => x.Format).HasMaxLength(NumberFormatRules.FormatColumnLength);
        b.Property(x => x.CurrentPeriod).HasMaxLength(16);
        b.HasIndex(x => new { x.Key, x.FacilityId }).IsUnique().AreNullsDistinct(false);
    }
}

public interface INumberSeries
{
    /// <summary>
    /// Allocates the next formatted number of <paramref name="series"/>. Call inside the same transaction as the document
    /// that uses it. <paramref name="facilityId"/> is the facility the document belongs to; it is ignored for a series that
    /// all facilities share. The definition's default format and reset apply until an administrator changes them.
    /// </summary>
    Task<string> NextAsync(NumberSeriesDefinition series, Guid? facilityId, CancellationToken cancellationToken);

    /// <summary>
    /// Allocates the next <paramref name="count"/> numbers of <paramref name="series"/> at once, in order, for use later
    /// (a block kept for registering patients on paper while HC360 is down). They are issued as any other number is, so
    /// the series never issues them again; the caller keeps them.
    /// </summary>
    Task<IReadOnlyList<string>> ReserveAsync(NumberSeriesDefinition series, Guid? facilityId, int count, CancellationToken cancellationToken);
}

internal sealed class NumberSeriesService(HospitalDbContext db, NumberSeriesCatalog catalog, IMemoryCache cache, TimeProvider time) : INumberSeries
{
    public async Task<string> NextAsync(NumberSeriesDefinition series, Guid? facilityId, CancellationToken cancellationToken) =>
        (await AllocateAsync(series, facilityId, 1, cancellationToken))[0];

    public Task<IReadOnlyList<string>> ReserveAsync(NumberSeriesDefinition series, Guid? facilityId, int count, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        return AllocateAsync(series, facilityId, count, cancellationToken);
    }

    private async Task<IReadOnlyList<string>> AllocateAsync(NumberSeriesDefinition series, Guid? facilityId, int count, CancellationToken cancellationToken)
    {
        // Every series a module issues is on the administrators' list, so it can be set up before its first number.
        if (!series.Hidden && !catalog.IsDeclared(series))
        {
            throw new InvalidOperationException(
                $"Number series '{series.Key}' is not declared. Add its definition to the module's NumberSeries list.");
        }

        if (series.PerFacility && facilityId is null)
        {
            throw new InvalidOperationException($"Number series '{series.Key}' counts per facility: say which facility the number is for.");
        }

        var scope = series.PerFacility ? facilityId : null;
        var now = NumberFormat.ToHospitalTime(time.GetUtcNow());

        // Counting starts at the series' first number, and a counter below it (from before the series started there) goes
        // on from it: for most series the floor is 0, and this is plain counting.
        var floor = Math.Max(series.FirstNumber, 1) - 1;
        var (yearly, monthly, daily) = (
            NumberFormat.PeriodFor(NumberResetPolicy.Yearly, now), NumberFormat.PeriodFor(NumberResetPolicy.Monthly, now), NumberFormat.PeriodFor(NumberResetPolicy.Daily, now));
        for (var attempt = 0; attempt < 2; attempt++)
        {
            // The period is decided under the row's lock, from the reset the row has then (an administrator may change it at
            // the same moment), and never goes back: an allocation that read the clock before midnight but takes the row after
            // one that read it after counts on in the new period (and its number is dated then), instead of starting the old
            // period again from 1 and issuing its numbers a second time, which the next allocation would do to the new one.
            var allocated = await db.Database.SqlQuery<AllocatedRow>($"""
                UPDATE platform.number_series AS s
                   SET (current_value, current_period) = (
                           SELECT CASE WHEN s.current_period IS NOT DISTINCT FROM p.period THEN GREATEST(s.current_value, {floor}) + {count} ELSE {floor} + {count} END,
                                  p.period
                             FROM (SELECT CASE WHEN length(s.current_period) = length(a.period) AND s.current_period > a.period THEN s.current_period ELSE a.period END AS period
                                     FROM (SELECT CASE s.reset_policy WHEN 'Yearly' THEN {yearly} WHEN 'Monthly' THEN {monthly} WHEN 'Daily' THEN {daily} END AS period) AS a) AS p),
                       updated_at = {time.GetUtcNow()}
                 WHERE s.key = {series.Key} AND s.facility_id IS NOT DISTINCT FROM {scope}
                RETURNING s.current_value AS "Value", s.format AS "Format", s.current_period AS "Period"
                """).ToListAsync(cancellationToken);

            if (allocated.Count == 1)
            {
                var facilityCode = await FacilityCodeAsync(scope, cancellationToken);
                var last = allocated[0].Value;
                var format = WithFacilityCode(series, allocated[0].Format);
                var issuedAt = NumberFormat.IssuedAt(allocated[0].Period, now);
                return [.. Enumerable.Range(0, count).Select(i => NumberFormat.Render(format, last - count + 1 + i, facilityCode, issuedAt))];
            }

            // The series' first number: its row, as the administrators' list shows it until then.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO platform.number_series (id, facility_id, key, format, current_value, reset_policy, created_at, is_deleted)
                VALUES ({Guid.CreateVersion7()}, {scope}, {series.Key}, {series.DefaultFormat}, 0, {series.DefaultReset.ToString()}, {time.GetUtcNow()}, false)
                ON CONFLICT (key, facility_id) DO NOTHING
                """, cancellationToken);
        }

        throw new InvalidOperationException($"Could not allocate a number for series '{series.Key}'.");
    }

    /// <summary>
    /// The format numbers are made with: a series that must carry the facility code
    /// (<see cref="NumberSeriesDefinition.RequiresFacilityCode"/>) gets {FAC} in front of a stored format that lacks it, so
    /// two facilities never make the same number whatever was saved before the rule.
    /// </summary>
    internal static string WithFacilityCode(NumberSeriesDefinition series, string format) =>
        series.RequiresFacilityCode && NumberFormat.Parse(format).All(p => p.Kind != NumberFormatPartKind.FacilityCode) ? "{FAC}" + format : format;

    /// <summary>
    /// The code {FAC} stands for: the facility's own, or for a series all facilities share, the first facility's (the
    /// hospital's main one).
    /// </summary>
    internal static Task<string?> FacilityCodeAsync(HospitalDbContext db, Guid? facilityId, CancellationToken cancellationToken) =>
        facilityId is { } id
            ? db.Set<Facility>().IgnoreQueryFilters().Where(f => f.Id == id).Select(f => f.Code).FirstOrDefaultAsync(cancellationToken)
            : db.Set<Facility>().IgnoreQueryFilters().OrderBy(f => f.CreatedAt).Select(f => f.Code).FirstOrDefaultAsync(cancellationToken);

    private async Task<string?> FacilityCodeAsync(Guid? facilityId, CancellationToken cancellationToken) =>
        await cache.GetOrCreateAsync(facilityId is { } id ? $"facility-code:{id:N}" : "facility-code:default", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
            return await FacilityCodeAsync(db, facilityId, cancellationToken);
        });

    private sealed record AllocatedRow(long Value, string Format, string? Period);
}
