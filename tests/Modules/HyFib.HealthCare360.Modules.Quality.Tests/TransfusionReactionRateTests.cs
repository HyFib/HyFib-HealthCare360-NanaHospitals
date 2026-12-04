using HyFib.HealthCare360.Modules.Quality.Services.Indicators;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Quality.Tests;

/// <summary>
/// The transfusion reaction rate (TRANSF-RXN) counts one population: the units started at the bedside in the period, each in
/// the numerator once when it caused a reaction, whenever the reaction began. A reaction to a unit with no bedside record, or
/// to one given in another period, is listed but does not count here, so the rate can never pass 100%.
/// </summary>
public sealed class TransfusionReactionRateTests
{
    private static readonly Guid Facility = Guid.NewGuid();
    private static readonly MeasurePeriod October = MeasurePeriod.Month(Facility, new DateOnly(2026, 10, 1));

    private static DateTimeOffset Ist(int month, int day, int hour = 10) => new(2026, month, day, hour, 0, 0, TimeSpan.FromHours(5.5));

    [Fact]
    public async Task Only_reactions_to_the_units_given_in_the_period_count_however_late_they_began()
    {
        var p1 = Guid.NewGuid();
        var p2 = Guid.NewGuid();
        var p3 = Guid.NewGuid();
        var p4 = Guid.NewGuid();
        var p5 = Guid.NewGuid();
        TransfusionFact[] transfusions =
        [
            new(Guid.NewGuid(), "U1", p1, Ist(10, 10)),
            new(Guid.NewGuid(), "U2", p2, Ist(10, 31, 23)),
            new(Guid.NewGuid(), "U3", p3, Ist(10, 15)),
            new(Guid.NewGuid(), "U5", p5, Ist(9, 30, 22)),
        ];
        TransfusionReactionFact[] reactions =
        [
            new(Guid.NewGuid(), "U1", p1, Ist(10, 10, 11), "FebrileNonHaemolytic", "Mild"),
            new(Guid.NewGuid(), "U2", p2, Ist(11, 3), "DelayedHaemolytic", "Moderate"),
            new(Guid.NewGuid(), "U4", p4, Ist(10, 12), "Allergic", "Mild"),
            new(Guid.NewGuid(), "U5", p5, Ist(10, 1, 2), "Allergic", "Mild"),
        ];
        var measures = new IndicatorMeasures(null!, new Facts(transfusions, reactions), TimeProvider.System);

        var result = await measures.ComputeAsync("TRANSF-RXN", October, TestContext.Current.CancellationToken);

        (result.Numerator, result.Denominator).ShouldBe((2m, 3m));
        result.Records.Where(r => r.Role == MeasureRole.Numerator).Select(r => r.Reference).ShouldBe(["Unit U1", "Unit U2"], ignoreOrder: true);
        result.Records.Where(r => r.Role == MeasureRole.Denominator).Select(r => r.Reference).ShouldBe(["Unit U3"]);
        result.Records.Where(r => r.Role == MeasureRole.Excluded).Select(r => r.Reference).ShouldBe(["Unit U4", "Unit U5"], ignoreOrder: true);
    }

    /// <summary>The blood bank's facts as SpecialtyCare gives them: by the facility and the range asked for.</summary>
    private sealed class Facts(IReadOnlyList<TransfusionFact> transfusions, IReadOnlyList<TransfusionReactionFact> reactions) : ISurgeryAndTransfusionFacts
    {
        public bool Available => true;

        public Task<IReadOnlyList<SurgeryFact>> SurgeriesAsync(Guid facilityId, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<SurgeryFact>>([]);

        public Task<IReadOnlyList<SurgeryFact>> PatientSurgeriesAsync(Guid patientId, DateTimeOffset since, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<SurgeryFact>>([]);

        public Task<IReadOnlyList<TransfusionFact>> TransfusionsAsync(Guid facilityId, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TransfusionFact>>([.. transfusions.Where(t => t.StartedAt >= start && t.StartedAt < end)]);

        public Task<IReadOnlyList<TransfusionReactionFact>> TransfusionReactionsAsync(
            Guid facilityId, DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TransfusionReactionFact>>([.. reactions.Where(r => r.OnsetAt >= start && r.OnsetAt < end)]);
    }
}
