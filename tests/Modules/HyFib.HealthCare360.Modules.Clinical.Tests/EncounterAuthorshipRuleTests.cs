using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Encounters;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.Modules.Clinical.Tests;

/// <summary>
/// An encounter is its author's (maker-checker, slice 15), as pure rules: an open note is written and signed by its author
/// or a doctor covering for them (a resident's by the consultant the patient is under), never by an account that is not a
/// doctor's; and its follow-up date is checked only where it is set or moved, so a note corrected after its follow-up date
/// keeps the follow-up it booked, while an open note is not signed with a date that has passed.
/// </summary>
public sealed class EncounterAuthorshipRuleTests
{
    private static readonly Guid Author = Guid.CreateVersion7();
    private static readonly Guid Colleague = Guid.CreateVersion7();
    private static readonly Guid Patient = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 6, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 2);

    private static Encounter Note => new() { PractitionerId = Author, PatientId = Patient };

    [Fact]
    public void An_open_note_is_written_by_its_author_or_a_doctor_on_the_stays_care_team_with_them()
    {
        var team = new StayCareTeam(Guid.CreateVersion7(), Patient, Author, new HashSet<Guid> { Colleague });

        ClinicalSignOff.MayWriteEncounter(Note, Author, null, [], Now).ShouldBeTrue();
        ClinicalSignOff.MayWriteEncounter(Note, Colleague, null, [], Now).ShouldBeFalse("another doctor, covering for no one");
        ClinicalSignOff.MayWriteEncounter(Note, null, team, [], Now).ShouldBeFalse("an account that is not a doctor's never signs");
        ClinicalSignOff.MayWriteEncounter(Note, Colleague, team, [], Now).ShouldBeTrue("the same stay's care team");
        ClinicalSignOff.MayWriteEncounter(Note, Colleague, team with { PatientId = Guid.CreateVersion7() }, [], Now).ShouldBeFalse("another patient's stay");
        ClinicalSignOff.MayWriteEncounter(Note, Colleague, team with { ConsultantId = Guid.CreateVersion7() }, [], Now)
            .ShouldBeFalse("the author is not on that stay's care team: the colleague covers for no one there");
    }

    [Fact]
    public void A_handover_lets_the_covering_doctor_write_the_authors_note_until_it_ends()
    {
        var mine = Handover(Patient);
        var everyone = Handover(null);
        var someoneElse = Handover(Guid.CreateVersion7());

        ClinicalSignOff.MayWriteEncounter(Note, Colleague, null, [mine], Now.AddHours(1)).ShouldBeTrue();
        ClinicalSignOff.MayWriteEncounter(Note, Colleague, null, [everyone], Now.AddHours(1)).ShouldBeTrue();
        ClinicalSignOff.MayWriteEncounter(Note, Colleague, null, [someoneElse], Now.AddHours(1)).ShouldBeFalse("another patient's handover");
        ClinicalSignOff.MayWriteEncounter(Note, Colleague, null, [mine], Now.AddHours(13)).ShouldBeFalse("over");
        mine.End(Now.AddHours(2)).IsSuccess.ShouldBeTrue();
        ClinicalSignOff.MayWriteEncounter(Note, Colleague, null, [mine], Now.AddHours(3)).ShouldBeFalse("ended early");
    }

    [Fact]
    public void A_residents_open_note_is_completed_by_the_consultant_the_patient_is_under()
    {
        var resident = new EncounterSupervision(PractitionerKind.Resident, VisitDoctorId: Colleague, DepartmentHeadId: null);
        var consultant = new EncounterWriter(Colleague, PractitionerKind.Consultant);

        ClinicalSignOff.MayWriteEncounter(Note, consultant, resident, null, [], Now).ShouldBeTrue("the doctor the patient came to see");
        ClinicalSignOff.MayWriteEncounter(Note, consultant with { Kind = PractitionerKind.Visiting }, resident, null, [], Now)
            .ShouldBeTrue("a visiting consultant supervises too");
        ClinicalSignOff.MayWriteEncounter(Note, consultant, resident with { VisitDoctorId = null, DepartmentHeadId = Colleague }, null, [], Now)
            .ShouldBeTrue("the head of the note's department");
        var stay = new StayCareTeam(Guid.CreateVersion7(), Patient, Colleague, new HashSet<Guid>());
        ClinicalSignOff.MayWriteEncounter(Note, consultant, resident with { VisitDoctorId = null }, stay, [], Now)
            .ShouldBeTrue("the consultant of the patient's stay, though the resident is not on its care team");

        ClinicalSignOff.MayWriteEncounter(Note, consultant, resident with { VisitDoctorId = Guid.CreateVersion7() }, null, [], Now)
            .ShouldBeFalse("a consultant the patient is not under");
        ClinicalSignOff.MayWriteEncounter(Note, consultant, resident with { VisitDoctorId = null }, stay with { PatientId = Guid.CreateVersion7() }, [], Now)
            .ShouldBeFalse("another patient's stay");
        ClinicalSignOff.MayWriteEncounter(Note, consultant with { Kind = PractitionerKind.Resident }, resident, null, [], Now)
            .ShouldBeFalse("a resident does not supervise another");
        ClinicalSignOff.MayWriteEncounter(Note, consultant with { Kind = PractitionerKind.Nurse }, resident, null, [], Now)
            .ShouldBeFalse("a nurse is not a doctor");
        ClinicalSignOff.MayWriteEncounter(Note, consultant, resident with { AuthorKind = PractitionerKind.Consultant }, null, [], Now)
            .ShouldBeFalse("a consultant's note is not supervised: only its author, or a doctor covering for them, writes it");
        ClinicalSignOff.MayWriteEncounter(Note, null, resident, null, [], Now).ShouldBeFalse();
    }

    [Fact]
    public void An_open_note_is_not_signed_with_a_follow_up_date_that_has_passed()
    {
        var refused = EncounterFollowUpRule.SignRefusal(Today.AddDays(-1), Today).ShouldNotBeNull();
        (refused.Code, refused.Type).ShouldBe(("encounter.follow_up_passed", ErrorType.BusinessRule));
        refused.Message.ShouldContain("has passed");
        EncounterFollowUpRule.SignRefusal(Today, Today).ShouldBeNull("a follow-up today is the doctor's to choose");
        EncounterFollowUpRule.SignRefusal(Today.AddDays(7), Today).ShouldBeNull();
        EncounterFollowUpRule.SignRefusal(null, Today).ShouldBeNull();
    }

    [Fact]
    public void A_follow_up_date_set_or_moved_is_between_today_and_two_years_ahead_and_one_left_as_it_was_is_kept()
    {
        var passed = Today.AddDays(-20);

        EncounterFollowUpRule.Refusal(passed, passed, Today).ShouldBeNull("an old note's date, left as it was");
        EncounterFollowUpRule.Refusal(passed, null, Today).ShouldBeNull("taken off");
        EncounterFollowUpRule.Refusal(passed, Today, Today).ShouldBeNull();
        EncounterFollowUpRule.Refusal(null, Today.AddYears(2), Today).ShouldBeNull();
        EncounterFollowUpRule.Refusal(passed, Today.AddDays(-1), Today).ShouldNotBeNull().Fields.ShouldNotBeNull().ShouldContainKey("followUpDate");
        EncounterFollowUpRule.Refusal(null, Today.AddYears(2).AddDays(1), Today).ShouldNotBeNull().Message.ShouldBe(EncounterFollowUpRule.Message);
    }

    [Fact]
    public void The_request_checks_leave_the_follow_up_date_to_the_service_which_knows_the_date_saved()
    {
        var passed = Today.AddYears(-1);
        new AmendEncounterRequestValidator().Validate(new AmendEncounterRequest(
            "Plan corrected after the ECG", "Palpitations", null, null, null, "Review with the ECG", passed, null, null, null, null, null, 3)).IsValid.ShouldBeTrue();
        new UpdateEncounterRequestValidator().Validate(new UpdateEncounterRequest(
            "Palpitations", null, null, null, null, passed, null, null, null, null, null, 3)).IsValid.ShouldBeTrue();
    }

    private static DoctorHandover Handover(Guid? patientId) =>
        DoctorHandover.Record(Guid.Empty, Author, Colleague, patientId, Now.AddHours(12), "Night cover", Now).Value;
}
