using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.FrontOffice;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.BloodBank;
using HyFib.HealthCare360.Modules.SpecialtyCare.Services;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.Server.Persistence.Migrations;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Two blood bank safety rules, over the real API. The 72 hours a cross-match stands run from when the patient's sample was
/// drawn, not from the bench test (from the earlier of two draws where a second sample only confirmed the first): red cells
/// cross-matched on a sample drawn 73 hours ago are not issued, a compatible result is not recorded on a sample that old, and
/// the way on is a fresh sample grouped on the same request. A reaction reported to a unit stops the transfusion that is
/// running and puts the other components of the same donation on hold: they are not reserved, cross-matched, issued or
/// started until the reaction is closed as not related (while no other reaction to the donation is open), or a blood bank
/// officer lifts the hold with a reason; one already on the ward is recalled, naming the patient by UHID to the ward and the
/// blood bank. Closed as related, those in stock are discarded, held or lifted, and one coming back from the ward is
/// discarded, as is the unit the reaction was reported to.
/// </summary>
public sealed class BloodCrossMatchWindowAndReactionHoldTests(HospitalServer server)
{
    private const string Bank = "/api/v1/blood-bank";
    private const string Witness = "/api/v1/auth/witness";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TransfusionObservationValues Vitals = new(36.8m, 84, 118, 76, 16, 98);

    [Fact]
    public async Task A_cross_match_stands_72_hours_from_the_draw_and_a_request_whose_sample_grew_too_old_takes_a_fresh_one()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var checker = await server.SignInAsync(HospitalServer.Users.SecondBloodBankOfficer);
        var officer = await OfficerAsync();
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var admission = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, patient.Id);
        var unit = (await DonationAsync(officer, BloodGroup.OPositive, BloodComponentType.PRBC))[BloodComponentType.PRBC];
        var request = await AskAsync(doctor, patient.Id, admission.Id, BloodComponentType.PRBC);
        var path = $"{Bank}/requests/{request.Id}";
        await officer.PostAsync($"{path}/grouping", HospitalServer.BloodSample(BloodGroup.OPositive));
        await server.ConfirmGroupOnSecondSampleAsync(request.Id, BloodGroup.OPositive);

        // The second sample only confirmed the first: the cross-match keeps the earlier of the two draws, and stands 72 hours from it.
        var confirmed = await officer.GetAsync<BloodRequestDetail>(path);
        var firstDraw = confirmed.FirstSampleDrawnAt.ShouldNotBeNull();
        firstDraw.ShouldBeLessThan(confirmed.SampleDrawnAt.ShouldNotBeNull());
        confirmed.CrossMatchDrawnAt.ShouldBe(firstDraw);
        var crossMatch = await server.CrossMatchAsSecondOfficerAsync(request.Id, unit.Id);
        crossMatch.SampleDrawnAt.ShouldBe(firstDraw);
        crossMatch.ValidUntil.ShouldBe(firstDraw.AddHours(72));
        crossMatch.IsValid.ShouldBeTrue();

        // The sample the cross-match rests on is now 73 hours old, though the bench test was minutes ago: the unit is not issued.
        await ChangeAsync<CrossMatch>(c => c.Id == crossMatch.Id, c => c.SampleDrawnAt = DateTimeOffset.UtcNow.AddHours(-73));
        (await RefusalAsync(officer, $"{path}/issues", new IssueBloodRequest(unit.Id, "Staff nurse Asha"))).Code.ShouldBe("bloodbank.crossmatch_required");
        (await officer.GetAsync<BloodRequestDetail>(path)).CrossMatches.Single().IsValid.ShouldBeFalse();

        // A row from before the draw was kept counts from the earlier of its bench time and the request's draw: refused once the
        // request's sample is more than 72 hours old.
        await ChangeAsync<CrossMatch>(c => c.Id == crossMatch.Id, c => c.SampleDrawnAt = null);
        await ChangeAsync<BloodRequest>(r => r.Id == request.Id, r => r.SampleDrawnAt = DateTimeOffset.UtcNow.AddHours(-73));
        (await RefusalAsync(officer, $"{path}/issues", new IssueBloodRequest(unit.Id, "Staff nurse Asha"))).Code.ShouldBe("bloodbank.crossmatch_required");

        // A compatible cross-match is not recorded on a sample that old, and the refusal names the way on.
        var tooOld = await RefusalAsync(checker, $"{path}/crossmatches", new RecordCrossMatchRequest(unit.Id, CrossmatchMethod.GelCard, CrossmatchResult.Compatible, null));
        tooOld.Code.ShouldBe("bloodbank.sample_too_old");
        tooOld.Detail.ShouldNotBeNull().ShouldContain("group it on this request (Group another sample");

        // The request's own sample grouped again changes nothing: refused, not answered 204 in silence.
        var old = await officer.GetAsync<BloodRequestDetail>(path);
        var oldDraw = old.SampleDrawnAt.ShouldNotBeNull();
        (await RefusalAsync(officer, $"{path}/grouping", new GroupPatientRequest(BloodGroup.OPositive, oldDraw, "Sr. Leela Thomas"))).Code
            .ShouldBe("bloodbank.sample_not_separate");

        // A fresh sample drawn on the ward and grouped the same becomes the request's sample; the one it replaces is kept, and it is audited.
        var fresh = HospitalServer.BloodSample(BloodGroup.OPositive, drawnMinutesAgo: 5, drawnBy: "Sr. Asha Mathew");
        await officer.PostAsync($"{path}/grouping", fresh);
        var renewed = await officer.GetAsync<BloodRequestDetail>(path);
        (renewed.SampleDrawnAt, renewed.SampleDrawnBy, renewed.CrossMatchDrawnAt).ShouldBe((fresh.SampleDrawnAt, "Sr. Asha Mathew", fresh.SampleDrawnAt));
        renewed.PreviousSampleDrawnAt.ShouldNotBeNull().ShouldBe(oldDraw, TimeSpan.FromMilliseconds(1));
        renewed.SampleReplacedAt.ShouldNotBeNull();
        (renewed.GroupingHeld, renewed.PatientBloodGroup).ShouldBe((false, BloodGroup.OPositive));
        (await AuditAsync(nameof(BloodRequest), request.Id)).ShouldContain(e => e.Action == "bloodbank.fresh_sample_grouped" && e.Summary!.Contains("Sr. Asha Mathew"));

        // Cross-matched again, now on the fresh sample, the unit stands 72 hours from its draw and is issued.
        var again = await server.CrossMatchAsSecondOfficerAsync(request.Id, unit.Id);
        again.SampleDrawnAt.ShouldBe(fresh.SampleDrawnAt);
        again.ValidUntil.ShouldBe(fresh.SampleDrawnAt!.Value.AddHours(72));
        (await officer.PostAsync<BloodIssueDto>($"{path}/issues", new IssueBloodRequest(unit.Id, "Staff nurse Asha"))).UnitNumber.ShouldBe(unit.UnitNumber);
    }

    [Fact]
    public async Task The_upgrade_gives_a_cross_match_from_before_the_change_the_draw_it_counts_from()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var officer = await OfficerAsync();
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var admission = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, patient.Id);
        var unit = (await DonationAsync(officer, BloodGroup.OPositive, BloodComponentType.PRBC))[BloodComponentType.PRBC];
        var request = await AskAsync(doctor, patient.Id, admission.Id, BloodComponentType.PRBC);
        await officer.PostAsync($"{Bank}/requests/{request.Id}/grouping", HospitalServer.BloodSample(BloodGroup.OPositive));
        await server.ConfirmGroupOnSecondSampleAsync(request.Id, BloodGroup.OPositive);
        var crossMatch = await server.CrossMatchAsSecondOfficerAsync(request.Id, unit.Id);
        var firstDraw = (await officer.GetAsync<BloodRequestDetail>($"{Bank}/requests/{request.Id}")).FirstSampleDrawnAt.ShouldNotBeNull();

        // Stand for a cross-match recorded before the draw was kept on it.
        await ChangeAsync<CrossMatch>(c => c.Id == crossMatch.Id, c => c.SampleDrawnAt = null);

        // What the upgrade runs (migration AddCrossMatchSampleDrawnAtReactionHoldsAndFreshSample), twice: it is idempotent.
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var row = db.Set<CrossMatch>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking().Where(c => c.Id == crossMatch.Id);
        (await db.Database.ExecuteSqlRawAsync(AddCrossMatchSampleDrawnAtReactionHoldsAndFreshSample.CrossMatchDrawSql, Ct)).ShouldBeGreaterThanOrEqualTo(1);
        var stored = await row.Select(c => c.SampleDrawnAt).SingleAsync(Ct);
        stored.ShouldNotBeNull().ShouldBe(firstDraw, TimeSpan.FromMilliseconds(1), "the second sample only confirmed the first, so the earlier draw counts");
        await db.Database.ExecuteSqlRawAsync(AddCrossMatchSampleDrawnAtReactionHoldsAndFreshSample.CrossMatchDrawSql, Ct);
        (await row.Select(c => c.SampleDrawnAt).SingleAsync(Ct)).ShouldBe(stored);
        (await officer.GetAsync<BloodRequestDetail>($"{Bank}/requests/{request.Id}")).CrossMatches.Single().ValidUntil
            .ShouldBe(firstDraw.AddHours(72), TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task The_upgrade_holds_the_donations_other_units_for_a_reaction_still_open_and_stops_what_still_runs()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await RecordingNurseAsync();
        var officer = await OfficerAsync();
        var first = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var firstStay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, first.Id);
        var second = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var secondStay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, second.Id);
        var third = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var thirdStay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, third.Id);
        var units = await DonationAsync(officer, BloodGroup.OPositive, BloodComponentType.PRBC, BloodComponentType.FFP, BloodComponentType.PlateletConcentrate);
        var elsewhere = (await DonationAsync(officer, BloodGroup.OPositive, BloodComponentType.PRBC, BloodComponentType.FFP))[BloodComponentType.FFP];

        // Before the change: the red cells run into the first patient, the plasma (cross-matched, so the bedside check takes it)
        // into the third, and the platelets are reserved for the second.
        var redCells = await IssueAsync(officer, doctor, first.Id, firstStay.Id, units[BloodComponentType.PRBC]);
        await StartAsync(frontOffice, nurse, first, redCells);
        var plasmaRequest = await AskAsync(doctor, third.Id, thirdStay.Id, BloodComponentType.FFP);
        await officer.PostAsync($"{Bank}/requests/{plasmaRequest.Id}/grouping", HospitalServer.BloodSample(BloodGroup.OPositive));
        await server.ConfirmGroupOnSecondSampleAsync(plasmaRequest.Id, BloodGroup.OPositive);
        await server.CrossMatchAsSecondOfficerAsync(plasmaRequest.Id, units[BloodComponentType.FFP].Id);
        var plasma = await officer.PostAsync<BloodIssueDto>($"{Bank}/requests/{plasmaRequest.Id}/issues",
            new IssueBloodRequest(units[BloodComponentType.FFP].Id, "Staff nurse Asha"));
        await StartAsync(frontOffice, nurse, third, plasma);
        var plateletRequest = await AskAsync(doctor, second.Id, secondStay.Id, BloodComponentType.PlateletConcentrate);
        await officer.PostAsync($"{Bank}/requests/{plateletRequest.Id}/grouping", HospitalServer.BloodSample(BloodGroup.OPositive));
        await server.CrossMatchAsSecondOfficerAsync(plateletRequest.Id, units[BloodComponentType.PlateletConcentrate].Id);
        (await officer.GetAsync<BloodRequestDetail>($"{Bank}/requests/{plateletRequest.Id}")).ShouldSatisfyAllConditions(
            r => r.UnitsReserved.ShouldBe(1), r => r.Status.ShouldBe(BloodRequestStatus.Ready));

        // The first patient's reaction was reported then, by the code of the time: nothing was held and nothing was stopped.
        Guid reactionId;
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var issue = await db.Set<BloodIssue>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).SingleAsync(i => i.Id == redCells.Id, Ct);
            var reaction = new TransfusionReaction
            {
                FacilityId = issue.FacilityId,
                IssueId = issue.Id,
                RequestId = issue.RequestId,
                ComponentId = issue.ComponentId,
                PatientId = first.Id,
                UnitNumber = issue.UnitNumber,
                ReportedAt = DateTimeOffset.UtcNow.AddMinutes(-30),
                ReportedByName = "Sr. Asha",
                OnsetAt = DateTimeOffset.UtcNow.AddMinutes(-35),
                Symptoms = [ReactionSymptom.Fever, ReactionSymptom.ChillsRigors],
                VolumeTransfusedMl = 60,
                Severity = ReactionSeverity.Severe,
                Status = ReactionStatus.Reported,
            };
            db.Add(reaction);
            await db.SaveChangesAsync(Ct);
            reactionId = reaction.Id;
        }

        // What the upgrade runs (migration AddCrossMatchSampleDrawnAtReactionHoldsAndFreshSample), twice: it is idempotent.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await db.Database.ExecuteSqlRawAsync(AddCrossMatchSampleDrawnAtReactionHoldsAndFreshSample.ReactionHoldBackfillSql, Ct);
            (await db.Database.ExecuteSqlRawAsync(AddCrossMatchSampleDrawnAtReactionHoldsAndFreshSample.ReactionHoldBackfillSql, Ct)).ShouldBe(0);
        }

        // The platelets are held for the reaction and back in stock; their request counts no unit reserved and waits for another.
        var heldPlatelets = await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{units[BloodComponentType.PlateletConcentrate].UnitNumber}");
        (heldPlatelets.IsOnHold, heldPlatelets.HoldReactionId, heldPlatelets.Status, heldPlatelets.ReservedForRequestId)
            .ShouldBe((true, (Guid?)reactionId, BloodUnitStatus.Available, (Guid?)null));
        heldPlatelets.HoldReason.ShouldNotBeNull().ShouldContain($"unit {redCells.UnitNumber} of the same donation");
        (await officer.GetAsync<BloodRequestDetail>($"{Bank}/requests/{plateletRequest.Id}")).ShouldSatisfyAllConditions(
            r => r.UnitsReserved.ShouldBe(0), r => r.Status.ShouldBe(BloodRequestStatus.InProcess));

        // The plasma on the ward is held and its transfusion is stopped with the hold, no volume yet; the red cells' own
        // transfusion is stopped at the report, with the volume the report gave.
        (await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{plasma.UnitNumber}")).ShouldSatisfyAllConditions(
            u => u.IsOnHold.ShouldBeTrue(), u => u.Status.ShouldBe(BloodUnitStatus.Issued));
        var sibling = await TransfusionOfAsync(nurse, third.Id, plasma.Id);
        (sibling.Status, sibling.VolumeMl).ShouldBe((TransfusionStatus.Stopped, (int?)null));
        sibling.StopReason.ShouldNotBeNull().ShouldContain($"unit {redCells.UnitNumber} of the same donation");
        var own = await TransfusionOfAsync(nurse, first.Id, redCells.Id);
        (own.Status, own.VolumeMl, own.StopReason).ShouldBe((TransfusionStatus.Stopped, (int?)60, "Transfusion reaction reported (Severe)"));

        // A unit of another donation is left alone.
        (await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{elsewhere.UnitNumber}")).IsOnHold.ShouldBeFalse();
    }

    [Fact]
    public async Task The_upgrade_settles_the_donation_of_a_reaction_already_closed_as_implicating_it()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await RecordingNurseAsync();
        var officer = await OfficerAsync();
        var first = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var firstStay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, first.Id);
        var second = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var secondStay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, second.Id);
        var third = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var thirdStay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, third.Id);
        var units = await DonationAsync(officer, BloodGroup.OPositive, BloodComponentType.PRBC, BloodComponentType.FFP, BloodComponentType.PlateletConcentrate);

        // Before the change: the red cells went to the first patient, the plasma runs into the third, and the platelets are
        // reserved for the second.
        var redCells = await IssueAsync(officer, doctor, first.Id, firstStay.Id, units[BloodComponentType.PRBC]);
        var plasmaRequest = await AskAsync(doctor, third.Id, thirdStay.Id, BloodComponentType.FFP);
        await officer.PostAsync($"{Bank}/requests/{plasmaRequest.Id}/grouping", HospitalServer.BloodSample(BloodGroup.OPositive));
        await server.ConfirmGroupOnSecondSampleAsync(plasmaRequest.Id, BloodGroup.OPositive);
        await server.CrossMatchAsSecondOfficerAsync(plasmaRequest.Id, units[BloodComponentType.FFP].Id);
        var plasma = await officer.PostAsync<BloodIssueDto>($"{Bank}/requests/{plasmaRequest.Id}/issues",
            new IssueBloodRequest(units[BloodComponentType.FFP].Id, "Staff nurse Asha"));
        await StartAsync(frontOffice, nurse, third, plasma);
        var plateletRequest = await AskAsync(doctor, second.Id, secondStay.Id, BloodComponentType.PlateletConcentrate);
        await officer.PostAsync($"{Bank}/requests/{plateletRequest.Id}/grouping", HospitalServer.BloodSample(BloodGroup.OPositive));
        await server.CrossMatchAsSecondOfficerAsync(plateletRequest.Id, units[BloodComponentType.PlateletConcentrate].Id);

        // The first patient's reaction was reported and closed as probable then, by the code of the time: nothing was settled.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var issue = await db.Set<BloodIssue>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).SingleAsync(i => i.Id == redCells.Id, Ct);
            db.Add(new TransfusionReaction
            {
                FacilityId = issue.FacilityId,
                IssueId = issue.Id,
                RequestId = issue.RequestId,
                ComponentId = issue.ComponentId,
                PatientId = first.Id,
                UnitNumber = issue.UnitNumber,
                ReportedAt = DateTimeOffset.UtcNow.AddHours(-6),
                ReportedByName = "Sr. Asha",
                OnsetAt = DateTimeOffset.UtcNow.AddHours(-6),
                Symptoms = [ReactionSymptom.Fever, ReactionSymptom.Hypotension],
                Severity = ReactionSeverity.Severe,
                Type = ReactionType.BacterialContamination,
                Imputability = ReactionImputability.Probable,
                Status = ReactionStatus.Closed,
                ClosedAt = DateTimeOffset.UtcNow.AddHours(-1),
                ClosedByName = "Dr. Meera (blood bank)",
            });
            await db.SaveChangesAsync(Ct);
        }

        // What the upgrade runs, twice: it is idempotent.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await db.Database.ExecuteSqlRawAsync(AddCrossMatchSampleDrawnAtReactionHoldsAndFreshSample.ImplicatedDonationBackfillSql, Ct);
            (await db.Database.ExecuteSqlRawAsync(AddCrossMatchSampleDrawnAtReactionHoldsAndFreshSample.ImplicatedDonationBackfillSql, Ct)).ShouldBe(0);
        }

        // The reserved platelets are discarded and their request waits for another unit.
        var platelets = await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{units[BloodComponentType.PlateletConcentrate].UnitNumber}");
        (platelets.Status, platelets.ReservedForRequestId).ShouldBe((BloodUnitStatus.Discarded, (Guid?)null));
        (await officer.GetAsync<BloodRequestDetail>($"{Bank}/requests/{plateletRequest.Id}")).ShouldSatisfyAllConditions(
            r => r.UnitsReserved.ShouldBe(0), r => r.Status.ShouldBe(BloodRequestStatus.InProcess));

        // The plasma on the ward is held for the implicating reaction and its transfusion stopped; the hold is not lifted.
        (await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{plasma.UnitNumber}")).ShouldSatisfyAllConditions(
            u => u.IsOnHold.ShouldBeTrue(), u => u.Status.ShouldBe(BloodUnitStatus.Issued));
        var stopped = await TransfusionOfAsync(nurse, third.Id, plasma.Id);
        (stopped.Status, stopped.VolumeMl).ShouldBe((TransfusionStatus.Stopped, (int?)null));
        stopped.StopReason.ShouldNotBeNull().ShouldContain("closed as Probable");
        (await RefusalAsync(officer, $"{Bank}/units/{units[BloodComponentType.FFP].Id}/release-hold",
            new BloodReasonRequest("The bag looks fine, kept in the transport box"))).Code.ShouldBe("bloodbank.reaction_implicates_unit");
    }

    [Fact]
    public async Task A_reaction_stops_the_running_transfusion_and_holds_the_donations_other_units_until_it_is_closed_as_not_related()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await RecordingNurseAsync();
        var officer = await OfficerAsync();
        var first = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var firstStay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, first.Id);
        var other = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var otherStay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, other.Id);
        var units = await DonationAsync(officer, BloodGroup.OPositive, BloodComponentType.PRBC, BloodComponentType.FFP);
        var sibling = units[BloodComponentType.FFP];

        // The red cells go to the first patient and are started on the ward; the donation's plasma is reserved for another.
        var issue = await IssueAsync(officer, doctor, first.Id, firstStay.Id, units[BloodComponentType.PRBC]);
        await ConsentAsync(frontOffice, first.Id);
        var witness = await nurse.PostAsync<WitnessConfirmed>(Witness, Confirm(HospitalServer.Users.SecondNurse, first.Id));
        var started = await nurse.PostAsync<TransfusionDto>($"{Bank}/issues/{issue.Id}/transfusion",
            new StartTransfusionRequest(first.Uhid, issue.UnitNumber, witness.ConfirmationId, Vitals, null));
        started.Status.ShouldBe(TransfusionStatus.InProgress);
        var plasma = await AskAsync(doctor, other.Id, otherStay.Id, BloodComponentType.FFP);
        await officer.PostAsync($"{Bank}/requests/{plasma.Id}/grouping", HospitalServer.BloodSample(BloodGroup.OPositive));
        await server.ConfirmGroupOnSecondSampleAsync(plasma.Id, BloodGroup.OPositive);
        var checker = await server.SignInAsync(HospitalServer.Users.SecondBloodBankOfficer);
        await checker.PostAsync<CrossMatchDto>($"{Bank}/requests/{plasma.Id}/crossmatches",
            new RecordCrossMatchRequest(sibling.Id, CrossmatchMethod.GelCard, CrossmatchResult.Compatible, null));
        (await officer.GetAsync<BloodRequestDetail>($"{Bank}/requests/{plasma.Id}")).UnitsReserved.ShouldBe(1);

        // The ward reports a reaction (its onset now, after the issue): the transfusion is stopped with the volume given, and
        // cannot be charted as running.
        var reported = await nurse.PostAsync<Created>($"{Bank}/issues/{issue.Id}/reactions", new ReportReactionRequest(
            DateTimeOffset.UtcNow, [ReactionSymptom.Fever, ReactionSymptom.ChillsRigors], "T 39.4, P 124", TransfusionStopped: false, 50,
            "Paracetamol, bag and tubing sent to the blood bank", ReactionSeverity.Severe));
        var wardUnit = (await nurse.GetAsync<PatientBloodUnits>($"{Bank}/patients/{first.Id}/units")).Units.Single(u => u.IssueId == issue.Id);
        var transfusion = wardUnit.Transfusion.ShouldNotBeNull();
        (transfusion.Status, transfusion.VolumeMl).ShouldBe((TransfusionStatus.Stopped, 50));
        transfusion.StopReason.ShouldNotBeNull().ShouldContain("reaction");
        (await RefusalAsync(nurse, $"{Bank}/transfusions/{started.Id}/observations",
            new RecordTransfusionObservationRequest(TransfusionObservationKind.Later, null, Vitals, transfusion.Version))).Code.ShouldBe("bloodbank.transfusion_ended");
        (await ReactionAsync(officer, reported.Id)).TransfusionStopped.ShouldBeTrue();

        // The plasma of the same donation is held: it lost its reservation (the request is told), and is not reserved, cross-matched
        // or issued by anyone.
        var held = await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{sibling.UnitNumber}");
        (held.IsOnHold, held.HoldReactionId, held.ReservedForRequestId).ShouldBe((true, (Guid?)reported.Id, (Guid?)null));
        held.HoldReason.ShouldNotBeNull().ShouldContain(issue.UnitNumber);
        (await officer.GetAsync<BloodRequestDetail>($"{Bank}/requests/{plasma.Id}")).UnitsReserved.ShouldBe(0);
        (await RefusalAsync(checker, $"{Bank}/requests/{plasma.Id}/crossmatches",
            new RecordCrossMatchRequest(sibling.Id, CrossmatchMethod.GelCard, CrossmatchResult.Compatible, null))).Code.ShouldBe("bloodbank.unit_on_hold");
        (await RefusalAsync(officer, $"{Bank}/requests/{plasma.Id}/issues", new IssueBloodRequest(sibling.Id, "Staff nurse Asha"))).Code.ShouldBe("bloodbank.unit_on_hold");
        (await AuditAsync(nameof(TransfusionReaction), reported.Id)).ShouldContain(e => e.Action == "bloodbank.donation_units_held");
        (await AuditAsync(nameof(Transfusion), started.Id)).ShouldContain(e => e.Action == "bloodbank.transfusion_stopped");

        // Held, it is not on the stock page's list of units to use first, even as it nears its expiry.
        await ChangeAsync<BloodComponent>(c => c.Id == sibling.Id, c => c.ExpiresAt = DateTimeOffset.UtcNow.AddDays(2));
        (await officer.GetAsync<BloodInventoryDashboard>($"{Bank}/inventory")).ExpiringSoon.ShouldNotContain(u => u.Id == sibling.Id);

        // Closed as not related, with the severity it was reported with (not a lowering): the close lifts the hold, audited at
        // Critical, and the unit is back on the expiring list and goes out as any other.
        using (var closed = await officer.SendRawAsync(HttpMethod.Post, $"{Bank}/reactions/{reported.Id}/close",
                   new CloseReactionRequest(ReactionType.FebrileNonHaemolytic, ReactionSeverity.Severe, "Fever settled, bag culture sterile, no haemolysis", false,
                       ReactionImputability.Excluded)))
        {
            closed.StatusCode.ShouldBe(HttpStatusCode.NoContent, await closed.Content.ReadAsStringAsync(Ct));
        }

        (await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{sibling.UnitNumber}")).IsOnHold.ShouldBeFalse();
        (await AuditAsync(nameof(BloodComponent), sibling.Id)).ShouldContain(e => e.Action == "bloodbank.unit_hold_lifted" && e.Severity == AuditSeverity.Critical);
        (await officer.GetAsync<BloodInventoryDashboard>($"{Bank}/inventory")).ExpiringSoon.ShouldContain(u => u.Id == sibling.Id);
        await checker.PostAsync<CrossMatchDto>($"{Bank}/requests/{plasma.Id}/crossmatches",
            new RecordCrossMatchRequest(sibling.Id, CrossmatchMethod.GelCard, CrossmatchResult.Compatible, null));
        (await officer.PostAsync<BloodIssueDto>($"{Bank}/requests/{plasma.Id}/issues", new IssueBloodRequest(sibling.Id, "Staff nurse Asha"))).UnitNumber
            .ShouldBe(sibling.UnitNumber);
    }

    [Fact]
    public async Task A_blood_bank_officer_lifts_a_hold_only_with_a_reason_and_a_related_reaction_discards_the_units_in_stock_held_or_lifted()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var officer = await OfficerAsync();
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var stay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, patient.Id);

        // First donation: the hold is lifted by the officer with a reason, before the reaction is closed.
        var units = await DonationAsync(officer, BloodGroup.OPositive, BloodComponentType.PRBC, BloodComponentType.FFP);
        var issue = await IssueAsync(officer, doctor, patient.Id, stay.Id, units[BloodComponentType.PRBC]);
        var reaction = await nurse.PostAsync<Created>($"{Bank}/issues/{issue.Id}/reactions", new ReportReactionRequest(
            DateTimeOffset.UtcNow, [ReactionSymptom.Urticaria], null, TransfusionStopped: true, 100, null, ReactionSeverity.Mild));
        var unit = units[BloodComponentType.FFP];
        (await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{unit.UnitNumber}")).IsOnHold.ShouldBeTrue();
        using (var nurseTries = await nurse.SendRawAsync(HttpMethod.Post, $"{Bank}/units/{unit.Id}/release-hold", new BloodReasonRequest("Looks fine to me, nothing to see")))
        {
            nurseTries.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        (await RefusalAsync(officer, $"{Bank}/units/{unit.Id}/release-hold", new BloodReasonRequest("fine"))).Status.ShouldBe(HttpStatusCode.BadRequest);
        (await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{unit.UnitNumber}")).IsOnHold.ShouldBeTrue();
        await officer.PostAsync($"{Bank}/units/{unit.Id}/release-hold", new BloodReasonRequest("Urticaria only, a recipient allergy; the donor plasma is not implicated"));
        (await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{unit.UnitNumber}")).IsOnHold.ShouldBeFalse();
        (await AuditAsync(nameof(BloodComponent), unit.Id)).ShouldContain(e => e.Action == "bloodbank.unit_hold_lifted" && e.Severity == AuditSeverity.Critical);
        (await ReactionAsync(officer, reaction.Id)).Status.ShouldNotBe(ReactionStatus.Closed);

        // The red cells the reaction was reported to come back within minutes, kept cold, never started (a paper-charted ward):
        // the unit that caused a reaction is never restocked. It is discarded, audited at Critical.
        var returned = await officer.PostAsync<BloodIssueDto>($"{Bank}/issues/{issue.Id}/return", new ReturnBloodRequest(TemperatureMaintained: true, "Sent back after the reaction"));
        returned.Restocked.ShouldBe(false);
        (await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{issue.UnitNumber}")).Status.ShouldBe(BloodUnitStatus.Discarded);
        (await AuditAsync(nameof(BloodComponent), units[BloodComponentType.PRBC].Id))
            .ShouldContain(e => e.Action == "bloodbank.returned_unit_discarded" && e.Severity == AuditSeverity.Critical);

        // The reaction is then closed as probably caused by the transfusion: the plasma whose hold was lifted still answers to it,
        // and is discarded, audited at Critical.
        using (var closedFirst = await officer.SendRawAsync(HttpMethod.Post, $"{Bank}/reactions/{reaction.Id}/close",
                   new CloseReactionRequest(ReactionType.AllergicMinor, ReactionSeverity.Mild, "Urticaria within minutes of the start; settled on an antihistamine", true,
                       ReactionImputability.Probable)))
        {
            closedFirst.StatusCode.ShouldBe(HttpStatusCode.NoContent, await closedFirst.Content.ReadAsStringAsync(Ct));
        }

        (await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{unit.UnitNumber}")).Status.ShouldBe(BloodUnitStatus.Discarded);
        (await AuditAsync(nameof(BloodComponent), unit.Id)).ShouldContain(e => e.Action == "bloodbank.held_unit_discarded" && e.Severity == AuditSeverity.Critical);

        // Second donation: a reaction closed as definitely caused by the transfusion discards the units still in stock.
        var more = await DonationAsync(officer, BloodGroup.OPositive, BloodComponentType.PRBC, BloodComponentType.FFP);
        var issued = await IssueAsync(officer, doctor, patient.Id, stay.Id, more[BloodComponentType.PRBC]);
        var related = await nurse.PostAsync<Created>($"{Bank}/issues/{issued.Id}/reactions", new ReportReactionRequest(
            DateTimeOffset.UtcNow, [ReactionSymptom.Fever, ReactionSymptom.Hypotension], "T 39.8, BP 80/50", TransfusionStopped: true, 30, null,
            ReactionSeverity.LifeThreatening));
        using (var closed = await officer.SendRawAsync(HttpMethod.Post, $"{Bank}/reactions/{related.Id}/close",
                   new CloseReactionRequest(ReactionType.BacterialContamination, ReactionSeverity.LifeThreatening, "Bag culture grew Klebsiella", true, ReactionImputability.Definite)))
        {
            closed.StatusCode.ShouldBe(HttpStatusCode.NoContent, await closed.Content.ReadAsStringAsync(Ct));
        }

        var discarded = await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{more[BloodComponentType.FFP].UnitNumber}");
        (discarded.Status, discarded.IsOnHold).ShouldBe((BloodUnitStatus.Discarded, false));
        (await AuditAsync(nameof(BloodComponent), more[BloodComponentType.FFP].Id)).ShouldContain(e => e.Action == "bloodbank.held_unit_discarded" && e.Severity == AuditSeverity.Critical);
    }

    [Fact]
    public async Task A_unit_lifted_for_two_reactions_is_still_discarded_when_the_first_is_closed_as_implicating_the_donation()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var officer = await OfficerAsync();
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var stay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, patient.Id);
        var units = await DonationAsync(officer, BloodGroup.OPositive, BloodComponentType.PRBC, BloodComponentType.FFP, BloodComponentType.PlateletConcentrate);
        var (plasma, platelets) = (units[BloodComponentType.FFP], units[BloodComponentType.PlateletConcentrate]);
        async Task<BloodUnitDto> UnitAsync(BloodUnitDto unit) => await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{unit.UnitNumber}");
        static ReportReactionRequest Urticaria() =>
            new(DateTimeOffset.UtcNow, [ReactionSymptom.Urticaria], null, TransfusionStopped: true, 50, null, ReactionSeverity.Mild);

        // A reaction to the red cells holds the plasma and the platelets; the officer lifts both holds.
        var redCells = await IssueAsync(officer, doctor, patient.Id, stay.Id, units[BloodComponentType.PRBC]);
        var first = await nurse.PostAsync<Created>($"{Bank}/issues/{redCells.Id}/reactions", Urticaria());
        await officer.PostAsync($"{Bank}/units/{plasma.Id}/release-hold", new BloodReasonRequest("Urticaria only, a recipient allergy; plasma not implicated"));
        await officer.PostAsync($"{Bank}/units/{platelets.Id}/release-hold", new BloodReasonRequest("Urticaria only, a recipient allergy; platelets not implicated"));

        // The plasma is issued (on the group alone, so by an officer other than the one who grouped the patient) and a second
        // reaction is reported to it: the platelets are held again, for the second, and the officer lifts that hold too. Their
        // lifted link now names the second reaction only.
        var plasmaRequest = await AskAsync(doctor, patient.Id, stay.Id, BloodComponentType.FFP);
        await officer.PostAsync($"{Bank}/requests/{plasmaRequest.Id}/grouping", HospitalServer.BloodSample(BloodGroup.OPositive));
        await server.ConfirmGroupOnSecondSampleAsync(plasmaRequest.Id, BloodGroup.OPositive);
        var checker = await server.SignInAsync(HospitalServer.Users.SecondBloodBankOfficer);
        var groupedBy = (await officer.GetAsync<BloodRequestDetail>($"{Bank}/requests/{plasmaRequest.Id}")).GroupedByUserId;
        var issuer = groupedBy == await UserIdAsync(checker) ? officer : checker;
        var plasmaIssue = await issuer.PostAsync<BloodIssueDto>($"{Bank}/requests/{plasmaRequest.Id}/issues", new IssueBloodRequest(plasma.Id, "Staff nurse Asha"));
        await nurse.PostAsync<Created>($"{Bank}/issues/{plasmaIssue.Id}/reactions", Urticaria());
        (await UnitAsync(platelets)).IsOnHold.ShouldBeTrue();
        await officer.PostAsync($"{Bank}/units/{platelets.Id}/release-hold", new BloodReasonRequest("Second urticaria, the same recipient allergy again"));
        (await UnitAsync(platelets)).IsOnHold.ShouldBeFalse();

        // The first reaction is closed as probably caused by the transfusion: the donation is implicated. The platelets, still
        // in stock, are discarded although their lifted link names the other reaction; the plasma on the ward is held for the
        // first reaction, so it is not started and its hold is no longer lifted.
        using (var closed = await officer.SendRawAsync(HttpMethod.Post, $"{Bank}/reactions/{first.Id}/close",
                   new CloseReactionRequest(ReactionType.AllergicMinor, ReactionSeverity.Mild, "Urticaria within minutes of the start; settled on an antihistamine", true,
                       ReactionImputability.Probable)))
        {
            closed.StatusCode.ShouldBe(HttpStatusCode.NoContent, await closed.Content.ReadAsStringAsync(Ct));
        }

        (await UnitAsync(platelets)).Status.ShouldBe(BloodUnitStatus.Discarded);
        (await AuditAsync(nameof(BloodComponent), platelets.Id)).ShouldContain(e => e.Action == "bloodbank.held_unit_discarded" && e.Severity == AuditSeverity.Critical);
        (await UnitAsync(plasma)).IsOnHold.ShouldBeTrue();
        (await RefusalAsync(officer, $"{Bank}/units/{plasma.Id}/release-hold", new BloodReasonRequest("Second urticaria, the same recipient allergy again")))
            .Code.ShouldBe("bloodbank.reaction_implicates_unit");
    }

    [Fact]
    public async Task A_lifted_unit_reserved_since_gives_its_request_the_reservation_back_when_an_implicating_close_discards_it()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var officer = await OfficerAsync();
        var checker = await server.SignInAsync(HospitalServer.Users.SecondBloodBankOfficer);
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var stay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, patient.Id);
        var units = await DonationAsync(officer, BloodGroup.OPositive, BloodComponentType.PRBC, BloodComponentType.FFP);
        var (redCells, plasma) = (units[BloodComponentType.PRBC], units[BloodComponentType.FFP]);

        // The plasma is issued (on the group alone, by an officer other than the one who grouped) and a reaction is reported to
        // it: the red cells are held, and the officer lifts the hold.
        var plasmaRequest = await AskAsync(doctor, patient.Id, stay.Id, BloodComponentType.FFP);
        await officer.PostAsync($"{Bank}/requests/{plasmaRequest.Id}/grouping", HospitalServer.BloodSample(BloodGroup.OPositive));
        await server.ConfirmGroupOnSecondSampleAsync(plasmaRequest.Id, BloodGroup.OPositive);
        var groupedBy = (await officer.GetAsync<BloodRequestDetail>($"{Bank}/requests/{plasmaRequest.Id}")).GroupedByUserId;
        var issuer = groupedBy == await UserIdAsync(checker) ? officer : checker;
        var plasmaIssue = await issuer.PostAsync<BloodIssueDto>($"{Bank}/requests/{plasmaRequest.Id}/issues", new IssueBloodRequest(plasma.Id, "Staff nurse Asha"));
        var reaction = await nurse.PostAsync<Created>($"{Bank}/issues/{plasmaIssue.Id}/reactions", new ReportReactionRequest(
            DateTimeOffset.UtcNow, [ReactionSymptom.Urticaria], null, TransfusionStopped: true, 50, null, ReactionSeverity.Mild));
        await officer.PostAsync($"{Bank}/units/{redCells.Id}/release-hold", new BloodReasonRequest("Urticaria only, a recipient allergy; red cells not implicated"));

        // The red cells are cross-matched for a red cell request, which reserves them.
        var redCellRequest = await AskAsync(doctor, patient.Id, stay.Id, BloodComponentType.PRBC);
        var path = $"{Bank}/requests/{redCellRequest.Id}";
        await officer.PostAsync($"{path}/grouping", HospitalServer.BloodSample(BloodGroup.OPositive));
        await server.ConfirmGroupOnSecondSampleAsync(redCellRequest.Id, BloodGroup.OPositive);
        await server.CrossMatchAsSecondOfficerAsync(redCellRequest.Id, redCells.Id);
        (await officer.GetAsync<BloodRequestDetail>(path)).UnitsReserved.ShouldBe(1);

        // The reaction is closed as probably caused by the transfusion: the reserved red cells are discarded, and the request gets
        // its reservation back to fill again.
        using (var closed = await officer.SendRawAsync(HttpMethod.Post, $"{Bank}/reactions/{reaction.Id}/close",
                   new CloseReactionRequest(ReactionType.AllergicMinor, ReactionSeverity.Mild, "Urticaria within minutes of the start; settled on an antihistamine", true,
                       ReactionImputability.Probable)))
        {
            closed.StatusCode.ShouldBe(HttpStatusCode.NoContent, await closed.Content.ReadAsStringAsync(Ct));
        }

        (await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{redCells.UnitNumber}")).Status.ShouldBe(BloodUnitStatus.Discarded);
        (await officer.GetAsync<BloodRequestDetail>(path)).UnitsReserved.ShouldBe(0);
    }

    [Fact]
    public async Task A_unit_of_the_donation_already_on_the_ward_is_recalled_by_uhid_not_started_and_discarded_when_it_comes_back()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await RecordingNurseAsync();
        var officer = await OfficerAsync();
        var first = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var firstStay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, first.Id);
        var second = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var secondStay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, second.Id);
        var units = await DonationAsync(officer, BloodGroup.OPositive, BloodComponentType.PRBC, BloodComponentType.FFP, BloodComponentType.PlateletConcentrate);
        var platelets = units[BloodComponentType.PlateletConcentrate];

        // The plasma goes to the first patient. The red cells of the same donation are issued for the second, a restricted (VIP)
        // patient, and wait on the ward, not yet started.
        var plasma = await IssueAsync(officer, doctor, first.Id, firstStay.Id, units[BloodComponentType.FFP]);
        var redCells = await IssueAsync(officer, doctor, second.Id, secondStay.Id, units[BloodComponentType.PRBC]);
        var secondName = (await frontOffice.GetAsync<JsonElement>($"/api/v1/patients/{second.Id}")).GetProperty("fullName").GetString().ShouldNotBeNull();
        await ChangeAsync<Patient>(p => p.Id == second.Id, p => p.IsVip = true);

        // The first patient reacts to the plasma.
        var reaction = await nurse.PostAsync<Created>($"{Bank}/issues/{plasma.Id}/reactions", new ReportReactionRequest(
            DateTimeOffset.UtcNow, [ReactionSymptom.Dyspnoea, ReactionSymptom.Hypotension], "SpO2 84%, BP 86/50", TransfusionStopped: true, 120,
            "Oxygen, chest X-ray, bag sent to the blood bank", ReactionSeverity.Severe));

        // The red cells on the ward are held and listed for recall (audited at Critical); the platelets in stock are held.
        (await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{redCells.UnitNumber}")).ShouldSatisfyAllConditions(
            u => u.IsOnHold.ShouldBeTrue(), u => u.Status.ShouldBe(BloodUnitStatus.Issued));
        (await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{platelets.UnitNumber}")).IsOnHold.ShouldBeTrue();
        (await AuditAsync(nameof(TransfusionReaction), reaction.Id)).ShouldContain(e => e.Action == "bloodbank.donation_units_held"
            && e.Severity == AuditSeverity.Critical && e.Summary!.Contains($"to recall from the ward: {redCells.UnitNumber}"));

        // The ward and the blood bank are told by UHID, never by name; the requesting doctor's own notice names the patient,
        // restricted.
        var toWard = await NoticesAboutAsync(await UserIdAsync(nurse), redCells.UnitNumber);
        toWard.ShouldContain(n => n.Title == "Do not give this blood unit" && n.Severity == "critical" && n.Body!.Contains($"patient {second.Uhid}")
                                  && n.Body.Contains("Do not start it; return it to the blood bank."));
        toWard.ShouldAllBe(n => !n.Body!.Contains(secondName));
        var toBank = await NoticesAboutAsync(await UserIdAsync(officer), redCells.UnitNumber);
        toBank.ShouldContain(n => n.Title == "Recall a blood unit from the ward" && n.Body!.Contains($"patient {second.Uhid}"));
        toBank.ShouldAllBe(n => !n.Body!.Contains(secondName));
        var toDoctor = await NoticesAboutAsync(await UserIdAsync(doctor), redCells.UnitNumber);
        toDoctor.ShouldContain(n => n.Body!.Contains($"{PatientNames.Restricted(secondName)} ({second.Uhid})"));
        toDoctor.ShouldAllBe(n => !n.Body!.Contains(secondName));

        // At the bedside the red cells are not started: the nurse, who may not open a restricted record, breaks the glass to start
        // them (EHR-07), and is refused on the hold.
        await RestrictedRecordActors.BreakGlassAsync(nurse, second.Id);
        var witness = await nurse.PostAsync<WitnessConfirmed>(Witness, Confirm(HospitalServer.Users.SecondNurse, second.Id));
        (await RefusalAsync(nurse, $"{Bank}/issues/{redCells.Id}/transfusion",
            new StartTransfusionRequest(second.Uhid, redCells.UnitNumber, witness.ConfirmationId, Vitals, null))).Code.ShouldBe("bloodbank.unit_on_hold");

        // The reaction closes as definitely caused by the plasma: the platelets in stock are discarded; the red cells on the ward
        // stay held, and the hold is not lifted.
        using (var closed = await officer.SendRawAsync(HttpMethod.Post, $"{Bank}/reactions/{reaction.Id}/close",
                   new CloseReactionRequest(ReactionType.TransfusionRelatedAcuteLungInjury, ReactionSeverity.Severe, "TRALI: bilateral infiltrates, donor HLA antibodies", true,
                       ReactionImputability.Definite)))
        {
            closed.StatusCode.ShouldBe(HttpStatusCode.NoContent, await closed.Content.ReadAsStringAsync(Ct));
        }

        (await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{platelets.UnitNumber}")).Status.ShouldBe(BloodUnitStatus.Discarded);
        (await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{redCells.UnitNumber}")).ShouldSatisfyAllConditions(
            u => u.IsOnHold.ShouldBeTrue(), u => u.Status.ShouldBe(BloodUnitStatus.Issued));
        var release = await RefusalAsync(officer, $"{Bank}/units/{units[BloodComponentType.PRBC].Id}/release-hold",
            new BloodReasonRequest("The ward kept the bag in the transport box; it looks fine"));
        (release.Status, release.Code).ShouldBe((HttpStatusCode.UnprocessableEntity, "bloodbank.reaction_implicates_unit"));

        // The ward sends the red cells back within minutes, kept cold: discarded, not restocked, audited at Critical.
        var returned = await officer.PostAsync<BloodIssueDto>($"{Bank}/issues/{redCells.Id}/return", new ReturnBloodRequest(TemperatureMaintained: true, "Recalled after the reaction"));
        returned.Restocked.ShouldBe(false);
        (await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{redCells.UnitNumber}")).Status.ShouldBe(BloodUnitStatus.Discarded);
        (await AuditAsync(nameof(BloodComponent), units[BloodComponentType.PRBC].Id))
            .ShouldContain(e => e.Action == "bloodbank.returned_unit_discarded" && e.Severity == AuditSeverity.Critical && e.Summary!.Contains("Definite"));
    }

    [Fact]
    public async Task A_unit_of_the_donation_being_transfused_is_stopped_in_its_record_when_the_hold_is_placed_and_the_ward_is_told_to_stop_the_bag()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await RecordingNurseAsync();
        var officer = await OfficerAsync();
        var first = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var firstStay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, first.Id);
        var second = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var secondStay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, second.Id);
        var units = await DonationAsync(officer, BloodGroup.OPositive, BloodComponentType.PRBC, BloodComponentType.FFP);

        // The plasma goes to the first patient; the red cells of the same donation are running into the second.
        var plasma = await IssueAsync(officer, doctor, first.Id, firstStay.Id, units[BloodComponentType.FFP]);
        var redCells = await IssueAsync(officer, doctor, second.Id, secondStay.Id, units[BloodComponentType.PRBC]);
        await ConsentAsync(frontOffice, second.Id);
        var witness = await nurse.PostAsync<WitnessConfirmed>(Witness, Confirm(HospitalServer.Users.SecondNurse, second.Id));
        var running = await nurse.PostAsync<TransfusionDto>($"{Bank}/issues/{redCells.Id}/transfusion",
            new StartTransfusionRequest(second.Uhid, redCells.UnitNumber, witness.ConfirmationId, Vitals, null));
        running.Status.ShouldBe(TransfusionStatus.InProgress);

        // The first patient reacts to the plasma.
        var reaction = await nurse.PostAsync<Created>($"{Bank}/issues/{plasma.Id}/reactions", new ReportReactionRequest(
            DateTimeOffset.UtcNow, [ReactionSymptom.Fever, ReactionSymptom.ChillsRigors, ReactionSymptom.Hypotension], "T 39.8, BP 84/50", TransfusionStopped: true, 90,
            "Bag and tubing sent for culture", ReactionSeverity.Severe));

        // The red cells are held and their transfusion is stopped in its record, with the hold as the reason and no volume yet:
        // it is neither charted as running nor completed as if nothing had happened.
        (await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{redCells.UnitNumber}")).ShouldSatisfyAllConditions(
            u => u.IsOnHold.ShouldBeTrue(), u => u.Status.ShouldBe(BloodUnitStatus.Issued));
        var stopped = (await nurse.GetAsync<PatientBloodUnits>($"{Bank}/patients/{second.Id}/units")).Units.Single(u => u.IssueId == redCells.Id)
            .Transfusion.ShouldNotBeNull();
        (stopped.Status, stopped.VolumeMl, stopped.EndedAt.HasValue).ShouldBe((TransfusionStatus.Stopped, (int?)null, true));
        stopped.StopReason.ShouldNotBeNull().ShouldContain($"unit {plasma.UnitNumber} of the same donation");
        (await RefusalAsync(nurse, $"{Bank}/transfusions/{running.Id}/observations",
            new RecordTransfusionObservationRequest(TransfusionObservationKind.Later, null, Vitals, stopped.Version))).Code.ShouldBe("bloodbank.transfusion_ended");
        (await RefusalAsync(nurse, $"{Bank}/transfusions/{running.Id}/end",
            new EndTransfusionRequest(null, Stopped: false, null, 250, Vitals, stopped.Version))).Code.ShouldBe("bloodbank.transfusion_ended");

        // Audited at Critical on the transfusion and in the reaction's hold; the ward is told to stop the bag, by UHID.
        (await AuditAsync(nameof(Transfusion), running.Id)).ShouldContain(e => e.Action == "bloodbank.transfusion_stopped" && e.Severity == AuditSeverity.Critical);
        (await AuditAsync(nameof(TransfusionReaction), reaction.Id)).ShouldContain(e => e.Action == "bloodbank.donation_units_held"
            && e.Summary!.Contains($"transfusions stopped: {redCells.UnitNumber}"));
        (await NoticesAboutAsync(await UserIdAsync(nurse), redCells.UnitNumber)).ShouldContain(n => n.Title == "Stop this blood transfusion"
            && n.Body!.Contains($"patient {second.Uhid}") && n.Body.Contains("marked stopped in the record: stop the bag now"));
    }

    [Fact]
    public async Task A_second_reaction_to_the_donation_reported_while_the_first_is_being_closed_keeps_its_units_held()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var officer = await OfficerAsync();
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var stay = await BloodBedsideCheckTests.AdmitAsync(server, frontOffice, doctor, patient.Id);
        var units = await DonationAsync(officer, BloodGroup.OPositive, BloodComponentType.PRBC, BloodComponentType.FFP);
        var plasma = units[BloodComponentType.FFP];
        var issue = await IssueAsync(officer, doctor, patient.Id, stay.Id, units[BloodComponentType.PRBC]);
        var first = await nurse.PostAsync<Created>($"{Bank}/issues/{issue.Id}/reactions", new ReportReactionRequest(
            DateTimeOffset.UtcNow, [ReactionSymptom.Urticaria], null, TransfusionStopped: true, 80, null, ReactionSeverity.Mild));
        (await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{plasma.UnitNumber}")).HoldReactionId.ShouldBe(first.Id);

        // The test holds the donation's lock, as a change to its holds being saved would: the first reaction's close as not related
        // and a second reaction to the same unit, sent at once, both wait for it.
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await using var holding = await db.Database.BeginTransactionAsync(Ct);
        var key = BloodDonationLocks.Key(plasma.DonationId);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({key})", Ct);
        var close = officer.SendRawAsync(HttpMethod.Post, $"{Bank}/reactions/{first.Id}/close",
            new CloseReactionRequest(ReactionType.AllergicMinor, ReactionSeverity.Mild, "Urticaria settled on an antihistamine; recipient allergy", false,
                ReactionImputability.Excluded));
        var report = nurse.SendRawAsync(HttpMethod.Post, $"{Bank}/issues/{issue.Id}/reactions", new ReportReactionRequest(
            DateTimeOffset.UtcNow, [ReactionSymptom.Fever, ReactionSymptom.ChillsRigors], "T 39.1, P 118", TransfusionStopped: true, 80, null,
            ReactionSeverity.Moderate));
        await WaitForLockWaitersAsync(key, 2);
        await holding.CommitAsync(Ct);
        using (var closed = await close)
        {
            closed.StatusCode.ShouldBe(HttpStatusCode.NoContent, await closed.Content.ReadAsStringAsync(Ct));
        }

        Guid secondId;
        using (var reported = await report)
        {
            reported.StatusCode.ShouldBe(HttpStatusCode.Created, await reported.Content.ReadAsStringAsync(Ct));
            secondId = (await reported.Content.ReadFromJsonAsync<Created>(ApiClient.Json, Ct)).ShouldNotBeNull().Id;
        }

        // Whichever was saved first, the plasma is held, now for the second reaction: it is not reserved or issued meanwhile.
        (await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{plasma.UnitNumber}")).ShouldSatisfyAllConditions(
            u => u.IsOnHold.ShouldBeTrue(), u => u.HoldReactionId.ShouldBe(secondId));

        // Closed as not related too, with no other reaction to the donation open, the second lifts the hold.
        using (var closedSecond = await officer.SendRawAsync(HttpMethod.Post, $"{Bank}/reactions/{secondId}/close",
                   new CloseReactionRequest(ReactionType.FebrileNonHaemolytic, ReactionSeverity.Moderate, "Fever settled, bag culture sterile", false,
                       ReactionImputability.Excluded)))
        {
            closedSecond.StatusCode.ShouldBe(HttpStatusCode.NoContent, await closedSecond.Content.ReadAsStringAsync(Ct));
        }

        (await officer.GetAsync<BloodUnitDto>($"{Bank}/units/by-number/{plasma.UnitNumber}")).IsOnHold.ShouldBeFalse();
    }

    /// <summary>
    /// One donation of <paramref name="group"/> blood, separated into <paramref name="types"/>, with results entered and verified by
    /// a second officer: the units by component.
    /// </summary>
    private async Task<Dictionary<BloodComponentType, BloodUnitDto>> DonationAsync(ApiClient officer, BloodGroup group, params BloodComponentType[] types)
    {
        var donor = await officer.PostAsync<Created>($"{Bank}/donors", new SaveDonorRequest(
            FirstName: "Ravi", LastName: "Donor" + Letters(8), Gender: Gender.Male, DateOfBirth: new DateOnly(1985, 1, 1).AddDays(Random.Shared.Next(3650)),
            BloodGroup: null, Phone: "9" + Digits(9), Email: null, Address: null, Occupation: null, ConsentToNotify: true, Notes: null));
        var screening = await officer.PostAsync<DonorScreeningDto>($"{Bank}/donors/{donor.Id}/screenings", new ScreenDonorRequest(
            HaemoglobinGdl: 14.2m, WeightKg: 68m, Systolic: 122, Diastolic: 78, Pulse: 74, TemperatureC: 36.8m,
            Answers: DonorEligibility.Questions.Select(q => new ScreeningAnswer(q.Key, Yes: false)).ToList()));
        var donation = await officer.PostAsync<Created>($"{Bank}/donors/{donor.Id}/donations", new CollectDonationRequest(
            ScreeningId: screening.Id, BagNumber: null, BagType: BloodBagType.Quadruple, VolumeMl: 450, Type: DonationType.Voluntary,
            ReplacementForPatientId: null, CollectedAt: null, DonorReaction: null, Notes: null));
        var units = await officer.PostAsync<List<BloodUnitDto>>($"{Bank}/donations/{donation.Id}/components",
            new SeparateComponentsRequest(types.Select(t => new ComponentPlan(t, t switch
            {
                BloodComponentType.PRBC => 280,
                BloodComponentType.PlateletConcentrate => 60,
                _ => 200,
            }, "Blood bank fridge 1")).ToList()));
        var loaded = await officer.GetAsync<DonationDetail>($"{Bank}/donations/{donation.Id}");
        await officer.PutAsync($"{Bank}/donations/{donation.Id}/lab-results", new RecordLabResultsRequest(
            group, TtiResult.NonReactive, TtiResult.NonReactive, TtiResult.NonReactive, TtiResult.NonReactive, TtiResult.NonReactive, loaded.Version));
        await server.VerifyDonationAsync(donation.Id);
        return units.ToDictionary(u => u.ComponentType);
    }

    /// <summary>
    /// <paramref name="unit"/> (O+) issued for a request of the patient: grouped, the second sample a patient with no group on
    /// record needs grouped by the second officer, red cells cross-matched by the second officer, and issued by
    /// <paramref name="officer"/>, so it rests neither on one sample nor on one officer's checks.
    /// </summary>
    private async Task<BloodIssueDto> IssueAsync(ApiClient officer, ApiClient doctor, Guid patientId, Guid admissionId, BloodUnitDto unit)
    {
        var request = await AskAsync(doctor, patientId, admissionId, unit.ComponentType);
        await officer.PostAsync($"{Bank}/requests/{request.Id}/grouping", HospitalServer.BloodSample(BloodGroup.OPositive));
        await server.ConfirmGroupOnSecondSampleAsync(request.Id, BloodGroup.OPositive);
        if (unit.ComponentType is BloodComponentType.PRBC or BloodComponentType.WholeBlood)
        {
            await server.CrossMatchAsSecondOfficerAsync(request.Id, unit.Id);
        }

        return await officer.PostAsync<BloodIssueDto>($"{Bank}/requests/{request.Id}/issues", new IssueBloodRequest(unit.Id, "Staff nurse Asha"));
    }

    private static Task<Created> AskAsync(ApiClient doctor, Guid patientId, Guid admissionId, BloodComponentType component) =>
        doctor.PostAsync<Created>($"{Bank}/requests", new CreateBloodRequestRequest(
            patientId, admissionId, VisitId: null, component, Units: 1, BloodRequestUrgency.Routine, "Symptomatic anaemia, Hb 6.8 g/dl",
            RequiredBy: null, HaemoglobinGdl: 6.8m, PlateletCount: null));

    private static async Task<TransfusionReactionDto> ReactionAsync(ApiClient api, Guid id) =>
        (await api.GetAsync<PagedResult<TransfusionReactionDto>>($"{Bank}/reactions?pageSize=100")).Items.Single(r => r.Id == id);

    private async Task<ApiClient> OfficerAsync()
    {
        var userName = "it-bbhold-" + Letters(8);
        await server.CreateStaffAccountAsync(userName, SystemRoles.BloodBankOfficer);
        return await server.SignInAsync(userName);
    }

    private async Task<ApiClient> RecordingNurseAsync()
    {
        await server.SignInAsync(HospitalServer.Users.SecondNurse);
        return server.FromOwnAddress(await server.SignInAsync(HospitalServer.Users.Nurse));
    }

    private static Task<Created> ConsentAsync(ApiClient frontOffice, Guid patientId) =>
        frontOffice.PostAsync<Created>($"/api/v1/patients/{patientId}/consents",
            new CaptureConsentRequest(ConsentType.BloodTransfusion, null, true, "Ward sister", null, null, null, null));

    private object Confirm(string userName, Guid patientId) =>
        new { userName, password = server.Password, code = (string?)null, purpose = "blood.bedside_check", patientId };

    /// <summary>A refusal of <paramref name="body"/> sent to <paramref name="path"/>: its status, code and message.</summary>
    private static async Task<Refusal> RefusalAsync(ApiClient api, string path, object body)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        ((int)response.StatusCode).ShouldBeInRange(400, 499, text);
        var problem = JsonDocument.Parse(text).RootElement;
        return new Refusal(response.StatusCode, problem.TryGetProperty("code", out var code) ? code.GetString() : null,
            problem.TryGetProperty("detail", out var detail) ? detail.GetString() : null);
    }

    private async Task<List<AuditEvent>> AuditAsync(string entityType, Guid id)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var key = id.ToString();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.EntityType == entityType && e.EntityId == key).ToListAsync(Ct);
    }

    private static async Task<Guid> UserIdAsync(ApiClient api) => (await api.GetAsync<AuthUser>("/api/v1/auth/me")).Id;

    /// <summary>The in-app notifications a member of staff was sent about <paramref name="unitNumber"/>.</summary>
    private async Task<List<UserNotification>> NoticesAboutAsync(Guid userId, string unitNumber)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var notices = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<UserNotification>().AsNoTracking()
            .Where(n => n.UserId == userId).ToListAsync(Ct);
        return [.. notices.Where(n => n.Body is not null && n.Body.Contains(unitNumber, StringComparison.Ordinal))];
    }

    /// <summary>The patient's consent, the second nurse's confirmation and the start of the unit's transfusion at the bedside.</summary>
    private async Task<TransfusionDto> StartAsync(ApiClient frontOffice, ApiClient nurse, PatientCreated patient, BloodIssueDto issue)
    {
        await ConsentAsync(frontOffice, patient.Id);
        var witness = await nurse.PostAsync<WitnessConfirmed>(Witness, Confirm(HospitalServer.Users.SecondNurse, patient.Id));
        var started = await nurse.PostAsync<TransfusionDto>($"{Bank}/issues/{issue.Id}/transfusion",
            new StartTransfusionRequest(patient.Uhid, issue.UnitNumber, witness.ConfirmationId, Vitals, null));
        started.Status.ShouldBe(TransfusionStatus.InProgress);
        return started;
    }

    /// <summary>The transfusion of an issued unit, as the ward sees it on the patient's units.</summary>
    private static async Task<TransfusionDto> TransfusionOfAsync(ApiClient nurse, Guid patientId, Guid issueId) =>
        (await nurse.GetAsync<PatientBloodUnits>($"{Bank}/patients/{patientId}/units")).Units.Single(u => u.IssueId == issueId).Transfusion.ShouldNotBeNull();

    private async Task ChangeAsync<T>(System.Linq.Expressions.Expression<Func<T, bool>> which, Action<T> change) where T : class
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        change(await db.Set<T>().IgnoreQueryFilters().SingleAsync(which, Ct));
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>Waits until <paramref name="count"/> sessions wait for the lock (PostgreSQL shows a bigint key as its high and low halves).</summary>
    private async Task WaitForLockWaitersAsync(long key, int count)
    {
        var (high, low) = ((long)(uint)(key >> 32), (long)(uint)key);
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (await db.Database.SqlQuery<int>(
                   $"SELECT count(*)::int AS \"Value\" FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND classid::bigint = {high} AND objid::bigint = {low} AND objsubid = 1")
                   .SingleAsync(Ct) < count)
        {
            waited.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(30), "the close and the second report should both wait for the donation's lock");
            await Task.Delay(50, Ct);
        }
    }

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private sealed record Created(Guid Id);

    private sealed record Refusal(HttpStatusCode Status, string? Code, string? Detail);
}
