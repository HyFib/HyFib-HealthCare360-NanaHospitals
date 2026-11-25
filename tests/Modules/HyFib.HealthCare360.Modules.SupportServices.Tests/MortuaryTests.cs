using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.SharedKernel;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Mortuary;

namespace HyFib.HealthCare360.Modules.SupportServices.Tests;

/// <summary>
/// A body in the mortuary: unclaimed after 72 hours, and released only on the authority its case needs, to the right body (its
/// tag read), with the MCCD where one is asked for, the bill shown and never a reason to hold the body, and the police's
/// clearance recorded in parts.
/// </summary>
public sealed class MortuaryTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 25, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 10, 25);
    private static readonly Guid PatientId = Guid.NewGuid();
    private static readonly Guid Nurse = Guid.NewGuid();
    private static readonly BodyReleaseWitness Witness = new(Guid.NewGuid(), "Sister Mary");
    private static readonly DeathCertificateStatus Issued = new("D-0042", false, true, "D-0042, confirmed by Dr Rao");
    private static readonly PoliceClearanceDetails Clearance = new("B2 Ashok Nagar", "211/2026", "SI Kannan", "4521", new DateOnly(2026, 10, 24));

    private static BodyRecord Body(bool mlc = false, bool identified = true, BodySource source = BodySource.InHospitalDeath, bool patient = true)
    {
        var body = new BodyRecord
        {
            Number = "NHMB26-00001",
            Name = "Ravi Kumar",
            Identified = identified,
            IsMlc = mlc,
            Source = source,
            PatientId = patient ? PatientId : null,
            AgeYears = 52,
            DiedAt = Now.AddDays(-2),
            ReceivedAt = Now.AddHours(-5),
        };
        body.Store(new MortuarySlot { Id = Guid.NewGuid(), Code = "A-1" });
        return body;
    }

    private static BodyTagReading TagOf(BodyRecord body) =>
        body.PatientId is null ? new BodyTagReading(body.Number, null, body.Name, body.AgeYears) : new BodyTagReading(body.Number, "UHID-1", null, null);

    private static BodyRelease To(BodyRecord body, ReleaseTo to, string? relationship = null, string? idProof = null, PoliceClearanceDetails? clearance = null) =>
        new(to, "Suresh Kumar", relationship, idProof, clearance, true, null, TagOf(body));

    private static BodyReleaseChecks Checks(BodyRecord body, DeathCertificateStatus? mccd = null, PatientBillStanding? bill = null) =>
        new(body.PatientId is null ? null : "UHID-1", mccd, bill ?? new PatientBillStanding(0m, false), Today);

    private static Result Release(BodyRecord body, BodyRelease release, BodyReleaseWitness? witness = null, BodyReleaseChecks? checks = null) =>
        body.Release(release, Nurse, "Nurse", witness, checks ?? Checks(body, Issued), Now);

    private static Result ToRelatives(BodyRecord body, DeathCertificateStatus? mccd = null, PatientBillStanding? bill = null) =>
        body.Release(To(body, ReleaseTo.Relatives, "Son", "Aadhaar XXXX-1234"), Nurse, "Nurse", null, Checks(body, mccd, bill), Now);

    [Fact]
    public void A_release_on_the_polices_clearance_is_witnessed_by_someone_else()
    {
        // Maker-checker, slice 9: a medico-legal body to the relatives, or an unclaimed body to the municipality.
        var mlc = Body(mlc: true);
        mlc.NeedsPoliceClearance(ReleaseTo.Relatives).ShouldBeTrue();
        var release = To(mlc, ReleaseTo.Relatives, "Son", "Aadhaar", Clearance);
        Release(mlc, release).Error!.Code.ShouldBe("mortuary.witness_required");
        Release(mlc, release, new BodyReleaseWitness(Nurse, "Nurse")).Error!.Code.ShouldBe("mortuary.witness_is_releaser");
        mlc.Status.ShouldBe(BodyStatus.InStorage);
        Release(mlc, release, Witness).IsSuccess.ShouldBeTrue();
        (mlc.ReleasedByUserId, mlc.ReleaseWitnessUserId, mlc.ReleaseWitnessName).ShouldBe(((Guid?)Nurse, (Guid?)Witness.UserId, "Sister Mary"));

        var unclaimed = Body(identified: false);
        Release(unclaimed, To(unclaimed, ReleaseTo.Municipality, clearance: Clearance)).Error!.Code.ShouldBe("mortuary.witness_required");

        // A release that needs no clearance needs no witness.
        Body().NeedsPoliceClearance(ReleaseTo.Relatives).ShouldBeFalse();
        Body(mlc: true).NeedsPoliceClearance(ReleaseTo.PoliceForPostMortem).ShouldBeFalse();
    }

    [Fact]
    public void A_body_kept_beyond_72_hours_is_unclaimed_until_released()
    {
        var body = Body();
        body.ReceivedAt = Now.AddHours(-73);
        body.Unclaimed(Now).ShouldBeTrue();
        body.ReceivedAt = Now.AddHours(-71);
        body.Unclaimed(Now).ShouldBeFalse();
    }

    [Fact]
    public void Relatives_take_a_body_with_their_relationship_and_identity_proof()
    {
        var refused = Body();
        Release(refused, To(refused, ReleaseTo.Relatives)).Error!.Fields!.Keys.ShouldContain("idProof");

        var body = Body();
        ToRelatives(body, Issued).IsSuccess.ShouldBeTrue();
        body.Status.ShouldBe(BodyStatus.Released);
        body.SlotId.ShouldBeNull();
        body.SlotCode.ShouldBe("A-1");
        body.ReleasedTo.ShouldBe(ReleaseTo.Relatives);
    }

    [Fact]
    public void A_patient_who_died_in_the_hospital_goes_to_relatives_or_for_donation_only_once_the_mccd_is_issued()
    {
        var body = Body();
        ToRelatives(body).Error!.Code.ShouldBe("mortuary.mccd_missing");
        Release(body, To(body, ReleaseTo.BodyDonation), checks: Checks(body)).Error!.Code.ShouldBe("mortuary.mccd_missing");

        // Issued, but a second doctor's confirmation is still asked for.
        ToRelatives(body, new DeathCertificateStatus("D-0042", false, false, "D-0042, waiting for a second doctor's confirmation")).Error!.Code
            .ShouldBe("mortuary.mccd_unconfirmed");
        body.Status.ShouldBe(BodyStatus.InStorage);

        ToRelatives(body, Issued).IsSuccess.ShouldBeTrue();
        body.ReleaseMccdNumber.ShouldBe("D-0042");

        var donated = Body();
        Release(donated, To(donated, ReleaseTo.BodyDonation), checks: Checks(donated, Issued)).IsSuccess.ShouldBeTrue();
        donated.ReleaseMccdNumber.ShouldBe("D-0042");
    }

    [Fact]
    public void A_medico_legal_body_goes_to_the_police_without_the_mccd_and_to_the_relatives_on_the_polices_clearance()
    {
        var mlc = Body(mlc: true);
        Release(mlc, To(mlc, ReleaseTo.PoliceForPostMortem, idProof: "SI Kannan, 4521, T Nagar"), checks: Checks(mlc)).IsSuccess.ShouldBeTrue();
        mlc.ReleaseMccdNumber.ShouldBeNull();

        // Relatives take a medico-legal body on the police's clearance, not the hospital's MCCD.
        var toRelatives = Body(mlc: true);
        Release(toRelatives, To(toRelatives, ReleaseTo.Relatives, "Son", "Aadhaar", Clearance), Witness, Checks(toRelatives, Issued)).IsSuccess.ShouldBeTrue();
        toRelatives.ReleaseMccdNumber.ShouldBeNull();

        Body().RequiresMccd(ReleaseTo.Relatives).ShouldBeTrue();
        Body().RequiresMccd(ReleaseTo.BodyDonation).ShouldBeTrue();
        Body().RequiresMccd(ReleaseTo.PoliceForPostMortem).ShouldBeFalse();
        Body(mlc: true).RequiresMccd(ReleaseTo.Relatives).ShouldBeFalse();
    }

    [Fact]
    public void A_death_the_mccd_calls_medico_legal_is_released_as_one_whatever_the_visits_mlc_flag_says()
    {
        // A non-MLC admission dies; the doctor certifies the death as medico-legal. The body was received with IsMlc false.
        var medicoLegal = new DeathCertificateStatus("D-0042", true, true, "D-0042, confirmed by Dr Rao");
        var body = Body();
        body.IsMlc.ShouldBeFalse();
        body.IsMedicoLegal(true).ShouldBeTrue();
        body.RequiresMccd(ReleaseTo.Relatives, certifiedMedicoLegal: true).ShouldBeFalse();
        body.NeedsPoliceClearance(ReleaseTo.Relatives, certifiedMedicoLegal: true).ShouldBeTrue();

        // Relatives: the police's clearance and a witness, never the MCCD alone.
        var toRelatives = To(body, ReleaseTo.Relatives, "Son", "Aadhaar");
        Release(body, toRelatives, checks: Checks(body, medicoLegal)).Error!.Fields!.Keys.ShouldContain("policeClearance");
        Release(body, toRelatives with { Clearance = Clearance }, checks: Checks(body, medicoLegal)).Error!.Code.ShouldBe("mortuary.witness_required");
        body.Status.ShouldBe(BodyStatus.InStorage);

        // No donation of a medico-legal death.
        Release(body, To(body, ReleaseTo.BodyDonation), checks: Checks(body, medicoLegal)).Error!.Code.ShouldBe("mortuary.mlc_donation");

        Release(body, toRelatives with { Clearance = Clearance }, Witness, Checks(body, medicoLegal)).IsSuccess.ShouldBeTrue();
        (body.ReleaseMccdNumber, body.ClearanceCaseNumber, body.ReleaseWitnessName).ShouldBe((null, "211/2026", "Sister Mary"));

        // The police take it for the post-mortem on the officer's details alone.
        var toPolice = Body();
        Release(toPolice, To(toPolice, ReleaseTo.PoliceForPostMortem, idProof: "SI Kannan, 4521"), checks: Checks(toPolice, medicoLegal)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void A_body_brought_dead_or_by_the_police_is_the_polices_case_and_goes_to_the_relatives_only_on_the_polices_clearance()
    {
        var brought = Body(source: BodySource.BroughtDead, patient: false);
        brought.IsMedicoLegal().ShouldBeTrue();
        brought.RequiresMccd(ReleaseTo.Relatives).ShouldBeFalse();
        brought.NeedsPoliceClearance(ReleaseTo.Relatives).ShouldBeTrue();

        var toRelatives = To(brought, ReleaseTo.Relatives, "Son", "Aadhaar");
        Release(brought, toRelatives, checks: Checks(brought)).Error!.Fields!.Keys.ShouldContain("policeClearance");
        Release(brought, toRelatives with { Clearance = Clearance }, checks: Checks(brought)).Error!.Code.ShouldBe("mortuary.witness_required");
        Release(brought, To(brought, ReleaseTo.BodyDonation), checks: Checks(brought)).Error!.Code.ShouldBe("mortuary.mlc_donation");
        brought.Status.ShouldBe(BodyStatus.InStorage);
        Release(brought, toRelatives with { Clearance = Clearance }, Witness, Checks(brought)).IsSuccess.ShouldBeTrue();

        // Or to the police, on the officer's details.
        var police = Body(source: BodySource.Police, patient: false);
        police.NeedsPoliceClearance(ReleaseTo.Relatives).ShouldBeTrue();
        Release(police, To(police, ReleaseTo.PoliceForPostMortem, idProof: "SI Kannan, 4521"), checks: Checks(police)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void The_bill_is_shown_and_recorded_and_never_holds_the_body()
    {
        var settled = Body();
        ToRelatives(settled, Issued, new PatientBillStanding(0m, false)).IsSuccess.ShouldBeTrue();
        (settled.ReleaseBillStatus, settled.ReleaseDuesAmount).ShouldBe((BodyBillStatus.Settled, 0m));

        var approved = Body();
        ToRelatives(approved, Issued, new PatientBillStanding(18250m, true)).IsSuccess.ShouldBeTrue();
        (approved.ReleaseBillStatus, approved.ReleaseDuesAmount).ShouldBe((BodyBillStatus.DuesApproved, 18250m));

        // Dues with no approval of management: the body goes all the same, and the record says so for billing.
        var owing = Body();
        ToRelatives(owing, Issued, new PatientBillStanding(18250m, false)).IsSuccess.ShouldBeTrue();
        (owing.Status, owing.ReleaseBillStatus, owing.ReleaseDuesAmount).ShouldBe((BodyStatus.Released, BodyBillStatus.DuesOutstanding, 18250m));

        BodyRecord.BillStatusOf(new PatientBillStanding(0m, true)).ShouldBe(BodyBillStatus.Settled);

        // No patient record, no bill to show.
        var stranger = Body(source: BodySource.Police, patient: false);
        stranger.Release(To(stranger, ReleaseTo.PoliceForPostMortem, idProof: "SI Kannan, 4521"), Nurse, "Nurse", null,
            new BodyReleaseChecks(null, null, null, Today), Now).IsSuccess.ShouldBeTrue();
        stranger.ReleaseBillStatus.ShouldBeNull();
    }

    [Fact]
    public void The_wrong_body_is_never_handed_over_the_tags_number_and_uhid_both_match_the_record()
    {
        var body = Body();
        var good = To(body, ReleaseTo.Relatives, "Son", "Aadhaar");
        Release(body, good with { Tag = null }, checks: Checks(body, Issued)).Error!.Fields!.Keys.ShouldContain("tagNumber");
        Release(body, good with { Tag = new BodyTagReading("NHMB26-00002", "UHID-1", null, null) }, checks: Checks(body, Issued)).Error!.Code
            .ShouldBe("mortuary.tag_mismatch");
        Release(body, good with { Tag = new BodyTagReading("NHMB26-00001", "UHID-9", null, null) }, checks: Checks(body, Issued)).Error!.Code
            .ShouldBe("mortuary.tag_mismatch");
        Release(body, good with { Tag = new BodyTagReading("NHMB26-00001", null, null, null) }, checks: Checks(body, Issued)).Error!.Fields!.Keys
            .ShouldContain("tagUhid");
        body.Status.ShouldBe(BodyStatus.InStorage);

        // The refusal names the identifier that did not match, never the record's value: staff cannot retype it from the message.
        Release(body, good with { Tag = new BodyTagReading("NHMB26-00002", "UHID-1", null, null) }, checks: Checks(body, Issued)).Error!.Message
            .ShouldNotContain("NHMB26-00001");
        Release(body, good with { Tag = new BodyTagReading("NHMB26-00001", "UHID-9", null, null) }, checks: Checks(body, Issued)).Error!.Message
            .ShouldNotContain("UHID-1");

        // The tag number is read in any case; the UHID as the patient's.
        Release(body, good with { Tag = new BodyTagReading(" nhmb26-00001 ", "uhid-1", null, null) }, checks: Checks(body, Issued)).IsSuccess.ShouldBeTrue();
        (body.ReleaseTagNumber, body.ReleaseTagUhid).ShouldBe(("NHMB26-00001", "UHID-1"));
    }

    [Fact]
    public void A_body_with_no_patient_record_is_matched_on_the_tags_name_and_age()
    {
        var body = Body(source: BodySource.BroughtDead, patient: false);
        var good = To(body, ReleaseTo.PoliceForPostMortem, idProof: "SI Kannan, 4521, T Nagar");
        Release(body, good with { Tag = new BodyTagReading("NHMB26-00001", null, null, 52) }, checks: Checks(body)).Error!.Fields!.Keys.ShouldContain("tagName");
        Release(body, good with { Tag = new BodyTagReading("NHMB26-00001", null, "Ravi Kumar", null) }, checks: Checks(body)).Error!.Fields!.Keys
            .ShouldContain("tagAgeYears");
        var wrongAge = Release(body, good with { Tag = new BodyTagReading("NHMB26-00001", null, "Ravi Kumar", 25) }, checks: Checks(body)).Error!;
        wrongAge.Code.ShouldBe("mortuary.tag_mismatch");
        wrongAge.Message.ShouldNotContain("52");
        Release(body, good with { Tag = new BodyTagReading("NHMB26-00001", null, "Suresh Kumar", 52) }, checks: Checks(body)).Error!.Message
            .ShouldNotContain("Ravi");
        Release(body, good with { Tag = new BodyTagReading("NHMB26-00001", null, "Suresh Kumar", 52) }, checks: Checks(body)).Error!.Code
            .ShouldBe("mortuary.tag_mismatch");

        Release(body, good with { Tag = new BodyTagReading("NHMB26-00001", null, "  ravi   KUMAR ", 52) }, checks: Checks(body)).IsSuccess.ShouldBeTrue();
        (body.ReleaseTagName, body.ReleaseTagAgeYears).ShouldBe(("ravi   KUMAR", 52));
    }

    [Theory]
    [InlineData(null, "211/2026", "SI Kannan", "4521", "policeClearance.station")]
    [InlineData("N/A", "211/2026", "SI Kannan", "4521", "policeClearance.station")]
    [InlineData("B2 Ashok Nagar", "xxx", "SI Kannan", "4521", "policeClearance.caseNumber")]
    [InlineData("B2 Ashok Nagar", "pending", "SI Kannan", "4521", "policeClearance.caseNumber")]
    [InlineData("B2 Ashok Nagar", "211/2026", "--", "4521", "policeClearance.officerName")]
    [InlineData("B2 Ashok Nagar", "211/2026", "SI Kannan", "tbd", "policeClearance.officerNumber")]
    [InlineData("B2 Ashok Nagar", "211/2026", "SI Kannan", "", "policeClearance.officerNumber")]
    public void The_polices_clearance_is_each_part_meant_not_blank_or_placeholder_text(
        string? station, string? caseNumber, string? officer, string? officerNumber, string field)
    {
        var body = Body(mlc: true);
        var clearance = new PoliceClearanceDetails(station, caseNumber, officer, officerNumber, new DateOnly(2026, 10, 24));
        Release(body, To(body, ReleaseTo.Relatives, "Son", "Aadhaar", clearance), Witness).Error!.Fields!.Keys.ShouldContain(field);
        body.Status.ShouldBe(BodyStatus.InStorage);
    }

    [Fact]
    public void The_polices_clearance_is_given_dated_not_in_the_future_and_kept_in_parts()
    {
        var body = Body(mlc: true);
        Release(body, To(body, ReleaseTo.Relatives, "Son", "Aadhaar"), Witness).Error!.Fields!.Keys.ShouldContain("policeClearance");
        Release(body, To(body, ReleaseTo.Relatives, "Son", "Aadhaar", Clearance with { Date = null }), Witness).Error!.Fields!.Keys
            .ShouldContain("policeClearance.date");
        Release(body, To(body, ReleaseTo.Relatives, "Son", "Aadhaar", Clearance with { Date = Today.AddDays(1) }), Witness).Error!.Fields!.Keys
            .ShouldContain("policeClearance.date");

        // Not before the death (22-10-2026), whatever else is true of it.
        Release(body, To(body, ReleaseTo.Relatives, "Son", "Aadhaar", Clearance with { Date = new DateOnly(1, 1, 1) }), Witness).Error!.Fields!.Keys
            .ShouldContain("policeClearance.date");
        Release(body, To(body, ReleaseTo.Relatives, "Son", "Aadhaar", Clearance with { Date = new DateOnly(2026, 10, 21) }), Witness).Error!.Fields!.Keys
            .ShouldContain("policeClearance.date");

        Release(body, To(body, ReleaseTo.Relatives, "Son", "Aadhaar", Clearance with { Station = " B2 Ashok Nagar " }), Witness).IsSuccess.ShouldBeTrue();
        (body.ClearanceStation, body.ClearanceCaseNumber, body.ClearanceOfficerName, body.ClearanceOfficerNumber, body.ClearanceDate)
            .ShouldBe(("B2 Ashok Nagar", "211/2026", "SI Kannan", "4521", (DateOnly?)new DateOnly(2026, 10, 24)));
        body.PoliceClearance.ShouldBe("Inquest/FIR 211/2026, B2 Ashok Nagar police station, SI Kannan (4521), 24-10-2026");
    }

    [Fact]
    public void The_clearance_is_not_dated_before_the_receipt_when_the_time_of_death_is_not_known()
    {
        var body = Body(mlc: true);
        body.DiedAt = null;
        body.ReceivedAt = new DateTimeOffset(2026, 10, 25, 3, 0, 0, TimeSpan.Zero);
        Release(body, To(body, ReleaseTo.Relatives, "Son", "Aadhaar", Clearance), Witness).Error!.Fields!.Keys.ShouldContain("policeClearance.date");
        Release(body, To(body, ReleaseTo.Relatives, "Son", "Aadhaar", Clearance with { Date = Today }), Witness).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void A_buckle_number_of_one_repeated_digit_is_real_and_a_run_of_one_letter_is_a_placeholder()
    {
        PoliceClearanceDetails.IsPlaceholder("111").ShouldBeFalse();
        PoliceClearanceDetails.IsPlaceholder("4444").ShouldBeFalse();
        PoliceClearanceDetails.IsPlaceholder("xxx").ShouldBeTrue();
        PoliceClearanceDetails.IsPlaceholder("----").ShouldBeTrue();
        PoliceClearanceDetails.IsPlaceholder("N/A").ShouldBeTrue();

        var body = Body(mlc: true);
        var clearance = Clearance with { Station = "B2", CaseNumber = "111", OfficerNumber = "1111" };
        Release(body, To(body, ReleaseTo.Relatives, "Son", "Aadhaar", clearance), Witness).IsSuccess.ShouldBeTrue();
        body.ClearanceStation.ShouldBe("B2");
    }

    [Fact]
    public void An_unidentified_body_does_not_go_to_relatives()
    {
        var body = Body(identified: false);
        Release(body, To(body, ReleaseTo.Relatives, "Son", "Aadhaar")).Error!.Code.ShouldBe("mortuary.unidentified");
    }

    [Fact]
    public void The_police_take_a_body_on_the_officers_details()
    {
        var refused = Body(mlc: true);
        Release(refused, To(refused, ReleaseTo.PoliceForPostMortem)).Error!.Fields!.Keys.ShouldContain("idProof");
        var body = Body(mlc: true);
        Release(body, To(body, ReleaseTo.PoliceForPostMortem, idProof: "SI Kannan, 4521, T Nagar")).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void An_unclaimed_body_goes_to_the_municipality_on_police_clearance()
    {
        var refused = Body(identified: false);
        Release(refused, To(refused, ReleaseTo.Municipality), Witness).Error!.Fields!.Keys.ShouldContain("policeClearance");
        var body = Body(identified: false);
        Release(body, To(body, ReleaseTo.Municipality, clearance: Clearance), Witness).IsSuccess.ShouldBeTrue();
        body.ClearanceCaseNumber.ShouldBe("211/2026");
    }

    [Fact]
    public void A_medico_legal_body_cannot_be_donated()
    {
        var mlc = Body(mlc: true);
        Release(mlc, To(mlc, ReleaseTo.BodyDonation)).Error!.Code.ShouldBe("mortuary.mlc_donation");
        var body = Body();
        Release(body, To(body, ReleaseTo.BodyDonation)).IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public void A_body_is_released_once()
    {
        var body = Body();
        Release(body, To(body, ReleaseTo.BodyDonation)).IsSuccess.ShouldBeTrue();
        Release(body, To(body, ReleaseTo.BodyDonation)).Error!.Code.ShouldBe("mortuary.released");
    }

    [Fact]
    public void The_age_at_death_is_counted_on_the_date_of_death_in_india()
    {
        // Born 10 March 1990, died at 01:30 IST on 10 March 2026 (20:00 UTC on 9 March): 36 that day, not 35.
        var dob = new DateOnly(1990, 3, 10);
        Services.MortuaryService.AgeAtDeath(dob, new DateTimeOffset(2026, 3, 9, 20, 0, 0, TimeSpan.Zero)).ShouldBe(36);
        Services.MortuaryService.AgeAtDeath(dob, new DateTimeOffset(2026, 3, 9, 18, 0, 0, TimeSpan.Zero)).ShouldBe(35, "23:30 IST on 9 March");
    }

}
