using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Services;
using HyFib.HealthCare360.Platform.Contracts;

namespace HyFib.HealthCare360.Modules.Inpatient.Tests;

/// <summary>
/// A stay as its documents print it (<see cref="StayDetailsSource"/>): its days are the days its bill charges, counted to
/// the same end; every admission type, source, discharge type and signatory has its namesake in the contract; and a stay that
/// ended against advice, by absconding or by death carries what was declared.
/// </summary>
public sealed class StayDetailsSourceTests
{
    private static readonly TimeSpan India = TimeSpan.FromHours(5.5);
    private static readonly Guid Ward = Guid.CreateVersion7();
    private static readonly Guid Icu = Guid.CreateVersion7();

    /// <summary>
    /// Admitted 20 Sep 10:00 to a ward; to the ICU 22 Sep 15:00; back to the ward 24 Sep 09:00; discharged 25 Sep 11:00.
    /// At midnight census the bill charges 5 days, the nights of the 22nd and 23rd in the ICU; by calendar day, 6.
    /// </summary>
    private static readonly IReadOnlyList<BedStay> Beds =
    [
        new(At(20, 10), At(22, 15), Guid.CreateVersion7(), Ward),
        new(At(22, 15), At(24, 9), Guid.CreateVersion7(), Icu, IsCriticalCare: true),
        new(At(24, 9), null, Guid.CreateVersion7(), Ward),
    ];

    [Theory]
    [InlineData(BedDayPolicy.MidnightCensus, 5, 2)]
    [InlineData(BedDayPolicy.CalendarDay, 6, 2)]
    public void A_discharged_stay_has_the_days_its_bill_charges(BedDayPolicy policy, int lengthOfStay, int criticalCareDays)
    {
        var admission = new Admission { AdmittedAt = At(20, 10), Status = AdmissionStatus.Discharged, DischargedAt = At(25, 11) };

        var days = StayDetailsSource.DaysOf(admission, Beds, countTo: null, now: At(26, 9), policy);

        days.ShouldBe(new StayDays(lengthOfStay, criticalCareDays, policy == BedDayPolicy.CalendarDay));
        var charged = BedDayCalculator.DueDays(admission.AdmittedAt, admission.DischargedAt, Beds, At(26, 9), policy);
        (days.LengthOfStay, days.CriticalCareDays).ShouldBe((charged.Count, charged.Count(d => d.IsCriticalCare)), "the bill's bed days, and its intensive-care ones");
    }

    [Fact]
    public void A_summary_written_on_the_morning_of_discharge_counts_the_days_the_final_bill_will()
    {
        var admission = new Admission { AdmittedAt = At(20, 10), Status = AdmissionStatus.DischargeInitiated };

        StayDetailsSource.DaysOf(admission, Beds, countTo: At(25, 11), now: At(25, 8), BedDayPolicy.MidnightCensus)
            .ShouldBe(new StayDays(5, 2, CalendarDays: false));
    }

    [Fact]
    public void A_discharged_stay_counts_to_its_discharge_whatever_the_summary_records()
    {
        var admission = new Admission { Status = AdmissionStatus.Discharged, DischargedAt = At(25, 11) };

        StayDetailsSource.EndOfCount(admission, At(26, 11), At(27, 9)).ShouldBe(At(25, 11));
    }

    [Fact]
    public void Once_discharge_has_begun_and_the_summary_records_none_the_days_count_to_now_as_the_final_bill_drafted_then() =>
        StayDetailsSource.EndOfCount(new Admission { Status = AdmissionStatus.DischargeInitiated }, null, At(25, 8)).ShouldBe(At(25, 8));

    [Fact]
    public void A_stay_still_in_its_bed_counts_only_the_census_points_passed() =>
        StayDetailsSource.EndOfCount(new Admission { Status = AdmissionStatus.Admitted }, null, At(25, 8)).ShouldBeNull();

    [Fact]
    public void Every_admission_type_source_discharge_type_and_signatory_has_its_namesake_in_the_contract()
    {
        Names<AdmissionType, StayAdmissionKind>(StayDetailsSource.KindOf);
        Names<AdmissionSource, StayAdmissionSource>(StayDetailsSource.SourceOf);
        Names<DischargeType, StayEnding>(StayDetailsSource.EndingOf);
        Names<AgainstAdviceSignatory, StayFormSigner>(StayDetailsSource.SignerOf);

        static void Names<TFrom, TTo>(Func<TFrom, TTo> map)
            where TFrom : struct, Enum
            where TTo : struct, Enum
        {
            Enum.GetValues<TFrom>().Select(v => map(v).ToString()).ShouldBe(Enum.GetValues<TFrom>().Select(v => v.ToString()));
            Enum.GetValues<TTo>().Length.ShouldBe(Enum.GetValues<TFrom>().Length, $"{typeof(TTo).Name} has a value {typeof(TFrom).Name} does not");
        }
    }

    [Fact]
    public void A_stay_left_against_advice_carries_who_signed_who_explained_the_risks_the_witness_and_whether_the_form_is_on_file()
    {
        var declaration = new DischargeDeclaration
        {
            Type = DischargeType.Lama,
            SignedBy = AgainstAdviceSignatory.Relative,
            SignatoryName = "Ravi Kumar",
            SignatoryRelationship = "Son",
            RisksExplainedByName = "Dr. Meena Iyer",
            WitnessName = "Sr. Lakshmi",
            SignedFormFileId = Guid.CreateVersion7(),
        };

        var details = StayDetailsSource.WithDeclaration(Details(), declaration);

        details.AgainstAdvice.ShouldBe(new StayAgainstAdvice(StayFormSigner.Relative, "Ravi Kumar", "Son", "Dr. Meena Iyer", "Sr. Lakshmi", FormOnFile: true));
        (details.Absconding, details.DeathCertificateNumber).ShouldBe((null, null));
    }

    [Fact]
    public void A_stay_left_against_advice_without_a_declared_signatory_carries_no_form() =>
        StayDetailsSource.WithDeclaration(Details(), new DischargeDeclaration { Type = DischargeType.Dama }).AgainstAdvice.ShouldBeNull();

    [Fact]
    public void An_absconded_patient_carries_the_wards_report()
    {
        var declaration = new DischargeDeclaration
        {
            Type = DischargeType.Absconded,
            LastSeenAt = At(23, 2),
            SearchedBy = "Security and ward staff",
            PoliceInformed = true,
            PoliceStation = "Anna Nagar",
            PoliceReference = "GD 114/2026",
            RelativesInformed = true,
            RelativeInformed = "Wife",
        };

        StayDetailsSource.WithDeclaration(Details(), declaration).Absconding
            .ShouldBe(new StayAbsconding(At(23, 2), "Security and ward staff", true, "Anna Nagar", "GD 114/2026", true, "Wife"));
    }

    [Fact]
    public void A_death_carries_its_certificate_or_that_it_waits_for_the_post_mortem()
    {
        var details = StayDetailsSource.WithDeclaration(
            Details(), new DischargeDeclaration { Type = DischargeType.Expired, CertificatePendingPostMortem = true });

        (details.DeathCertificateNumber, details.CertificatePendingPostMortem).ShouldBe((null, true));
        StayDetailsSource.WithDeclaration(Details(), new DischargeDeclaration { Type = DischargeType.Expired, DeathCertificateNumber = "D-2026-0042" })
            .DeathCertificateNumber.ShouldBe("D-2026-0042");
    }

    private static StayDetails Details() => new(
        Guid.CreateVersion7(), "NHIP260000012", Guid.CreateVersion7(), StayAdmissionKind.Emergency, StayAdmissionSource.Emergency, At(20, 10), null, null,
        false, null, null, StayEnding.Lama, At(25, 11), null, [], new StayDays(5, 0, false));

    private static DateTimeOffset At(int day, int hour) => new(2026, 9, day, hour, 0, 0, India);
}
