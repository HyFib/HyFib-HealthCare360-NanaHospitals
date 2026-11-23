using HyFib.HealthCare360.Modules.HR.Domain;
using HyFib.HealthCare360.Modules.HR.Features.Rostering;
using HyFib.HealthCare360.Modules.HR.Services;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.HR.Tests;

/// <summary>
/// The roster does not put a clinician on a shift on a day their medical or nursing council registration has lapsed, unless
/// the planner gives the reason for going ahead (at least 10 characters), which is audited at Critical.
/// </summary>
public sealed class RosterRegistrationTests
{
    private static readonly Guid Nurse = Guid.NewGuid();
    private static readonly Guid Doctor = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 11, 23);
    private static readonly Guid MorningId = Guid.NewGuid();
    private static readonly ShiftTimes Morning = new(new TimeOnly(7, 0), new TimeOnly(14, 0), 15, 10, 180, 360, 30);

    private static readonly Dictionary<Guid, EmploymentWindow> Employed = new()
    {
        [Nurse] = new(new DateOnly(2025, 1, 1), null, true),
        [Doctor] = new(new DateOnly(2025, 1, 1), null, true),
    };

    private static Credential Registration(CredentialType type, string name, string number, DateOnly? expiresOn)
    {
        var credential = new Credential { Type = type, Name = name, Number = number };
        credential.SetValidity(expiresOn?.AddYears(-5), expiresOn);
        return credential;
    }

    private static Credential Nursing(DateOnly? expiresOn) =>
        Registration(CredentialType.NursingCouncil, "Tamil Nadu Nurses and Midwives Council", "N-778", expiresOn);

    private static Credential Medical(DateOnly? expiresOn) =>
        Registration(CredentialType.MedicalCouncilRegistration, "Tamil Nadu Medical Council", "54321", expiresOn);

    private static RosterAssignment Shift(Guid employee, int dayOffset) => new(employee, Day.AddDays(dayOffset), MorningId, Morning, false);

    private static IReadOnlyList<RosterConflict> Detect(
        IReadOnlyList<RosterAssignment> proposed,
        IReadOnlyDictionary<Guid, IReadOnlyList<Credential>> registrations,
        IReadOnlyList<RosterAssignment>? existing = null) =>
        RosterConflictDetector.Detect(proposed, existing ?? [], Employed, new HashSet<(Guid, DateOnly)>(), registrations: registrations);

    [Fact]
    public void A_shift_on_a_day_the_nursing_registration_has_lapsed_needs_the_planners_reason()
    {
        var conflict = Detect([Shift(Nurse, 0)], new Dictionary<Guid, IReadOnlyList<Credential>> { [Nurse] = [Nursing(Day.AddDays(-3))] })
            .ShouldHaveSingleItem();

        (conflict.EmployeeId, conflict.Date, conflict.Kind, conflict.Severity)
            .ShouldBe((Nurse, Day, RosterConflictKind.RegistrationLapsed, ConflictSeverity.Override));
        conflict.Message.ShouldContain("Tamil Nadu Nurses and Midwives Council registration no. N-778 expired on 20 Nov 2026");
    }

    [Fact]
    public void A_doctor_whose_medical_council_registration_has_lapsed_is_held_as_well()
    {
        var conflict = Detect([Shift(Doctor, 0)], new Dictionary<Guid, IReadOnlyList<Credential>> { [Doctor] = [Medical(Day.AddDays(-40))] })
            .ShouldHaveSingleItem();

        (conflict.Kind, conflict.Severity).ShouldBe((RosterConflictKind.RegistrationLapsed, ConflictSeverity.Override));
        conflict.Message.ShouldContain("Tamil Nadu Medical Council registration no. 54321 expired on 14 Oct 2026");
    }

    [Fact]
    public void Only_the_days_after_the_registration_expired_are_held()
    {
        var registrations = new Dictionary<Guid, IReadOnlyList<Credential>> { [Nurse] = [Nursing(Day)] };

        var conflicts = Detect([Shift(Nurse, -1), Shift(Nurse, 0), Shift(Nurse, 1), Shift(Nurse, 2)], registrations);

        conflicts.Select(c => c.Date).ShouldBe([Day.AddDays(1), Day.AddDays(2)]);
        conflicts.ShouldAllBe(c => c.Kind == RosterConflictKind.RegistrationLapsed);
    }

    [Fact]
    public void A_week_off_needs_no_registration()
    {
        var registrations = new Dictionary<Guid, IReadOnlyList<Credential>> { [Nurse] = [Nursing(Day.AddDays(-3))] };

        Detect([new RosterAssignment(Nurse, Day, null, null, true)], registrations).ShouldBeEmpty();
    }

    [Fact]
    public void A_renewed_registration_one_for_life_or_none_recorded_holds_nothing()
    {
        Detect([Shift(Nurse, 0)], new Dictionary<Guid, IReadOnlyList<Credential>> { [Nurse] = [Nursing(Day.AddDays(-3)), Nursing(Day.AddYears(5))] })
            .ShouldBeEmpty();
        Detect([Shift(Doctor, 0)], new Dictionary<Guid, IReadOnlyList<Credential>> { [Doctor] = [Medical(null)] }).ShouldBeEmpty();
        Detect([Shift(Nurse, 0)], new Dictionary<Guid, IReadOnlyList<Credential>> { [Nurse] = [] }).ShouldBeEmpty();
        Detect([Shift(Nurse, 0)], new Dictionary<Guid, IReadOnlyList<Credential>>()).ShouldBeEmpty();
    }

    [Fact]
    public void A_shift_already_on_the_roster_is_not_reported_again()
    {
        var registrations = new Dictionary<Guid, IReadOnlyList<Credential>> { [Nurse] = [Nursing(Day.AddDays(-3))] };

        Detect([new RosterAssignment(Nurse, Day.AddDays(3), null, null, true)], registrations, existing: [Shift(Nurse, 0)]).ShouldBeEmpty();
    }

    // ------------------------------------------------------------------ saving over a lapsed registration

    private static readonly Guid Revathi = Guid.NewGuid();
    private static readonly Guid Selvi = Guid.NewGuid();

    private static RosterConflictDto Lapsed(Guid employee, string name, int dayOffset) => new(
        employee, name, Day.AddDays(dayOffset), RosterConflictKind.RegistrationLapsed, ConflictSeverity.Override,
        "Their Tamil Nadu Nurses and Midwives Council registration no. N-778 expired on 20 Nov 2026. No renewal is on record.");

    private static readonly RosterConflictDto ShortRest = new(
        Revathi, "Revathi Raman", Day, RosterConflictKind.InsufficientRest, ConflictSeverity.Warning, "Only 6 hours of rest after the previous duty (minimum 8).");

    private static readonly RosterConflictDto Clash = new(
        Revathi, "Revathi Raman", Day, RosterConflictKind.OverlappingShifts, ConflictSeverity.Error, "Overlaps the duty from 23 Nov 07:00 to 23 Nov 14:00.");

    [Fact]
    public void Rostering_someone_whose_registration_has_lapsed_is_refused_without_a_reason_listing_them_and_the_warnings()
    {
        var lapsed = Lapsed(Revathi, "Revathi Raman", 0);

        var refused = RosterService.Refusal([lapsed, ShortRest], acknowledgeWarnings: true, overrideReason: null).ShouldNotBeNull();

        (refused.Code, refused.Type).ShouldBe((RosterService.RegistrationLapsedCode, ErrorType.Conflict));
        refused.Code.ShouldBe("roster.registration_lapsed");
        refused.Data.ShouldBeAssignableTo<IEnumerable<RosterConflictDto>>().ShouldBe([lapsed, ShortRest]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" Renewed? ")]
    public void A_missing_or_short_reason_does_not_override(string? reason) =>
        RosterService.Refusal([Lapsed(Revathi, "Revathi Raman", 0)], acknowledgeWarnings: true, reason).ShouldNotBeNull()
            .Code.ShouldBe(RosterService.RegistrationLapsedCode);

    [Fact]
    public void A_reason_of_ten_characters_saves_the_shift() =>
        RosterService.Refusal([Lapsed(Revathi, "Revathi Raman", 0)], acknowledgeWarnings: false, "Only nurse").ShouldBeNull();

    [Fact]
    public void The_reason_neither_acknowledges_the_warnings_nor_saves_an_error()
    {
        const string reason = "Only ICU-trained nurse on duty; renewal receipt seen";

        RosterService.Refusal([Lapsed(Revathi, "Revathi Raman", 0), ShortRest], acknowledgeWarnings: false, reason).ShouldNotBeNull()
            .Code.ShouldBe("roster.warnings");
        RosterService.Refusal([Lapsed(Revathi, "Revathi Raman", 0), Clash], acknowledgeWarnings: true, reason).ShouldNotBeNull()
            .Code.ShouldBe("roster.conflicts");
    }

    [Fact]
    public void An_override_is_audited_at_critical_for_each_employee_with_the_reason_and_what_was_found()
    {
        const string reason = "Only ICU-trained nurse on duty; renewal receipt seen";
        var first = Lapsed(Revathi, "Revathi Raman", 0);
        var second = Lapsed(Revathi, "Revathi Raman", 1);
        var other = Lapsed(Selvi, "Selvi Murugan", 0);

        var audits = RosterService.OverrideAudits([first, ShortRest, second, other], $"  {reason} ").ToList();

        audits.Count.ShouldBe(2);
        audits.ShouldAllBe(a => a.Severity == AuditSeverity.Critical && a.Action == "roster.registration_override" && a.EntityType == nameof(Employee));
        (audits[0].EntityId, audits[1].EntityId).ShouldBe((Revathi.ToString(), Selvi.ToString()));
        audits[0].Summary.ShouldBe($"Revathi Raman rostered on 23 Nov 2026, 24 Nov 2026 with a lapsed council registration: {reason}");
        audits[1].Summary.ShouldBe($"Selvi Murugan rostered on 23 Nov 2026 with a lapsed council registration: {reason}");
        System.Text.Json.JsonSerializer.Serialize(audits[0].Details).ShouldContain("N-778");
    }

    [Fact]
    public void Nothing_is_audited_when_no_registration_has_lapsed() =>
        RosterService.OverrideAudits([ShortRest], "Only ICU-trained nurse on duty").ShouldBeEmpty();

    [Fact]
    public void The_reason_is_checked_where_a_roster_is_saved_or_copied()
    {
        var cell = new RosterAssignmentInput(Revathi, Day, MorningId, false, null);
        var save = new SaveRosterRequestValidator();
        var copy = new CopyRosterWeekRequestValidator();
        var copied = new CopyRosterWeekRequest(Day.AddDays(-7), Day, null);

        save.Validate(new SaveRosterRequest([cell], OverrideReason: "Renewed?")).Errors.ShouldContain(e => e.PropertyName == "OverrideReason");
        save.Validate(new SaveRosterRequest([cell], OverrideReason: "Only nurse")).IsValid.ShouldBeTrue();
        save.Validate(new SaveRosterRequest([cell])).IsValid.ShouldBeTrue();
        copy.Validate(copied with { OverrideReason = "Renewed?" }).Errors.ShouldContain(e => e.PropertyName == "OverrideReason");
        copy.Validate(copied with { OverrideReason = "Only nurse" }).IsValid.ShouldBeTrue();
    }

    // ------------------------------------------------------------------ every date a duty covers

    private static readonly Guid NightId = Guid.NewGuid();
    private static readonly ShiftTimes Night = new(new TimeOnly(21, 0), new TimeOnly(7, 0), 30, 10, 240, 480, 30);

    [Fact]
    public void A_night_duty_starting_on_the_expiry_day_runs_into_the_first_lapsed_day_and_is_held()
    {
        var registrations = new Dictionary<Guid, IReadOnlyList<Credential>> { [Nurse] = [Nursing(Day)] };

        var conflict = Detect([new RosterAssignment(Nurse, Day, NightId, Night, false)], registrations).ShouldHaveSingleItem();

        (conflict.Date, conflict.Kind, conflict.Severity).ShouldBe((Day, RosterConflictKind.RegistrationLapsed, ConflictSeverity.Override));
        conflict.Message.ShouldContain("expired on 23 Nov 2026");
    }

    [Fact]
    public void A_day_duty_ending_on_the_expiry_day_and_a_night_duty_before_it_are_not_held()
    {
        var registrations = new Dictionary<Guid, IReadOnlyList<Credential>> { [Nurse] = [Nursing(Day)] };

        Detect([Shift(Nurse, 0)], registrations).ShouldBeEmpty();
        Detect([new RosterAssignment(Nurse, Day.AddDays(-1), NightId, Night, false)], registrations).ShouldBeEmpty();
    }

    // ------------------------------------------------------------------ the wiring

    [Fact]
    public void A_copied_week_is_saved_with_the_planners_acknowledgement_and_reason()
    {
        var copy = new CopyRosterWeekRequest(Day.AddDays(-7), Day, null, AcknowledgeWarnings: true, OverrideReason: "Only ICU-trained nurse on duty");
        var cells = new[] { new RosterAssignmentInput(Nurse, Day, MorningId, false, null) };

        var save = RosterService.CopiedSave(copy, cells);

        (save.OverrideReason, save.AcknowledgeWarnings, save.ReplaceExisting).ShouldBe(("Only ICU-trained nurse on duty", true, true));
        save.Assignments.ShouldBe(cells);
    }

    [Fact]
    public void The_rosters_registrations_are_read_per_employee()
    {
        var nursing = Nursing(Day.AddDays(-3));
        var medical = Medical(Day.AddDays(-40));
        var other = Nursing(null);
        nursing.EmployeeId = Nurse;
        medical.EmployeeId = Doctor;
        other.EmployeeId = Nurse;

        var byEmployee = RosterService.RegistrationsByEmployee([nursing, medical, other]);

        byEmployee[Nurse].ShouldBe([nursing, other]);
        byEmployee[Doctor].ShouldBe([medical]);
    }
}
