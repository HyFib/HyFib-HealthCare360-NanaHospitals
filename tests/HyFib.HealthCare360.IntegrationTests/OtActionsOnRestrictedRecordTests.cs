using HyFib.HealthCare360.Modules.SpecialtyCare;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Common;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.OperationTheatre;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Ot;
using HyFib.HealthCare360.Modules.SpecialtyCare.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Acting on a restricted (VIP) patient's operation opens their surgical record, as opening the booking does (EHR-07):
/// changing its plan, the incision, an emergency consent waiver, completing it, retrying its charges, the pre-op checklist and
/// the WHO Sign-in, a count and the settling of one that did not tally, the anaesthesia record and its vitals, the operation
/// note, the implants and consumables (the list, adding, removing, correcting) and the recovery room's record (receiving,
/// editing, the handover, an observation, the discharge and the anaesthetist's override) are refused to a user who may not
/// open the record, and nothing of the patient's changes; a break-the-glass grant, or the restricted-read permission, lets
/// them through. Their siblings (opening the booking, its anaesthesia record, operation note and recovery record) already
/// checked; these 22 did not when the check reached main (PatientAccessGuardTests, the baseline).
/// </summary>
public sealed class OtActionsOnRestrictedRecordTests(HospitalServer server)
{
    private const string Procedure = "Laparoscopic cholecystectomy";
    private const string PlanNote = "Second on the list: the patient is diabetic";
    private const string Emergency = "Ruptured spleen after a road accident, in shock; unconscious, no relative reachable";
    private const string AirwayNotes = "Mallampati II";
    private const string Findings = "Distended gall bladder with multiple stones";
    private const string RecoveryNote = "Warmed; comfortable on the face mask";
    private const string OverrideReason = "Spinal block regressing; observed stable for an hour, the ward will chart the legs every 30 minutes";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Actions =>
    [
        "plan", "start", "consent-waiver", "complete", "retry-charges", "pre-op-checklist", "sign-in", "count", "settle-count", "anaesthesia", "vitals",
        "operation-note", "materials", "add-material", "remove-material", "correct-material", "receive-in-recovery", "recovery-record", "handover",
        "observation", "discharge", "override",
    ];

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Is_refused_to_a_user_who_may_not_open_the_record_until_the_glass_is_broken_and_allowed_to_one_who_may(string action)
    {
        // Refused, with nothing of the patient's changed; let through once the user breaks the glass.
        var record = await RestrictedRecordAsync(action);
        var user = await ActorAsync(action, record, await RestrictedRecordActors.WhoMayNotOpenAsync(server, "ot " + action, Permission(action)));
        var body = await BodyAsync(action, record, user);
        var before = await RestrictedRecordActors.FootprintAsync(server, record.PatientId);

        await RestrictedRecordActors.ShouldBeRefusedAsync(user, Method(action), Path(action, record), body);
        (await RestrictedRecordActors.FootprintAsync(server, record.PatientId)).ShouldBe(before, $"a refused {action} changes nothing of the patient's");

        await RestrictedRecordActors.BreakGlassAsync(user, record.PatientId);
        await ShouldBeDoneAsync(action, record, await SentAsync(user, Method(action), Path(action, record), body));

        // One who may open restricted records (patients.restricted.read) is let through at once.
        var another = await RestrictedRecordAsync(action);
        var mayOpen = await ActorAsync(action, another, await RestrictedRecordActors.WhoMayOpenAsync(server, "ot " + action, Permission(action)));
        await ShouldBeDoneAsync(action, another, await SentAsync(mayOpen, Method(action), Path(action, another), await BodyAsync(action, another, mayOpen)));
    }

    private static string Permission(string action) => action switch
    {
        "plan" or "retry-charges" => SpecialtyCarePermissions.OtBookingsManage,
        "start" or "consent-waiver" or "complete" or "operation-note" => SpecialtyCarePermissions.OtSurgery,
        "anaesthesia" or "vitals" or "override" => SpecialtyCarePermissions.OtAnaesthesia,
        "materials" => SpecialtyCarePermissions.OtRead,
        "add-material" or "remove-material" or "correct-material" => SpecialtyCarePermissions.OtMaterials,
        "pre-op-checklist" or "sign-in" or "count" or "settle-count" or "receive-in-recovery" or "recovery-record" or "handover" or "observation"
            or "discharge" => SpecialtyCarePermissions.OtChecklists,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static HttpMethod Method(string action) => action switch
    {
        "materials" => HttpMethod.Get,
        "plan" or "pre-op-checklist" or "anaesthesia" or "operation-note" or "recovery-record" => HttpMethod.Put,
        "remove-material" => HttpMethod.Delete,
        _ => HttpMethod.Post,
    };

    private static string Path(string action, Record record) => action switch
    {
        "plan" => record.Path,
        "start" or "consent-waiver" or "complete" or "pre-op-checklist" or "anaesthesia" or "operation-note" or "materials" => $"{record.Path}/{action}",
        "retry-charges" => $"{record.Path}/charges/retry",
        "sign-in" => $"{record.Path}/safety-checklist/sign-in",
        "count" => $"{record.Path}/counts",
        "settle-count" => $"{record.Path}/counts/discrepancies/{record.Booking!.CountDiscrepancies!.Single().Id}/resolve",
        "vitals" => $"{record.Path}/anaesthesia/vitals",
        "add-material" => $"{record.Path}/materials",
        "remove-material" => $"{record.Path}/materials/{record.MaterialId}",
        "correct-material" => $"{record.Path}/materials/{record.MaterialId}/corrections",
        "receive-in-recovery" => $"{record.Path}/recovery/receive",
        "recovery-record" => $"{record.Path}/recovery",
        "handover" => $"{record.Path}/recovery/handover",
        "observation" => $"{record.Path}/recovery/observations",
        "discharge" => $"{record.Path}/recovery/discharge",
        "override" => $"{record.Path}/recovery/discharge/override",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    /// <summary>
    /// What the user sends. A count, the handover and the consent waiver carry a second member of the team's confirmation at
    /// the user's screen (<c>POST /api/v1/auth/witness</c>), as the theatre asks: a nurse's for the count, the anaesthetist's for
    /// the handover, a second doctor's for the waiver.
    /// </summary>
    private async Task<object?> BodyAsync(string action, Record record, ApiClient user) => action switch
    {
        "plan" => TheatreCases.Plan(record.Booking!) with { Notes = PlanNote },
        "consent-waiver" => new WaiveSurgicalConsentRequest(Emergency, await WitnessedAsync(user, Users.SecondDoctor, SurgeryService.ConsentWaiverWitness.Key, record)),
        "pre-op-checklist" => new RecordChecklistRequest([new ChecklistInput("npo", ChecklistItemState.Done, null)], record.Booking!.Version),
        "sign-in" => TheatreCases.AllDone(record.Booking!, SafetyPhase.SignIn),
        "count" => new RecordSurgicalCountRequest(
            CountCategory.Swabs, CountStage.Initial, 10, await WitnessedAsync(user, Users.SecondNurse, OtClinicalService.CountWitness.Key, record)),
        "settle-count" => new ResolveCountDiscrepancyRequest(DiscrepancyResolution.XrayNoRetainedItem, "X-ray on the table", "No radio-opaque foreign body"),
        "anaesthesia" => new SaveAnaesthesiaRecordRequest(
            AsaGrade.II, AsaEmergency: false, AnaesthesiaType.Spinal, AirwayDevice.None, AirwayNotes, null, null, Drugs: null, Fluids: null,
            EstimatedBloodLossMl: null, UrineOutputMl: null, Complications: null, RecoveryNotes: null, Sign: false, Version: null),
        "vitals" => new AddAnaesthesiaVitalsRequest([new AnaesthesiaVitals(DateTimeOffset.UtcNow.AddMinutes(-5), 78, 124, 76, 98, null, 36.6m, 14)]),
        "operation-note" => new SaveOperationNoteRequest(
            null, null, Procedure, Findings, null, Specimens: null, Drains: null, EstimatedBloodLossMl: 30, Complications: null, PostOpOrders: null,
            Sign: false, Version: null),
        "add-material" => Mesh(),
        "correct-material" => new CorrectSurgeryMaterialRequest(null, null, null, 0m, "Opened in error and not used"),
        "receive-in-recovery" => Receive(),
        "recovery-record" => new SaveRecoveryRecordRequest(AirwayDevice.None, OxygenDelivery.FaceMask, 4m, 126, RecoveryNote, record.RecoveryVersion!.Value),
        "handover" => new RecoveryHandoverRequest(
            await WitnessedAsync(user, Users.SecondDoctor, RecoveryService.HandoverWitness.Key, record), "Spinal, uneventful"),
        "observation" => Observation(),
        "discharge" => new DischargeFromRecoveryRequest(RecoveryDestination.Ward),
        "override" => new OverrideRecoveryDischargeRequest(OverrideReason),
        _ => null,
    };

    private async Task<Guid> WitnessedAsync(ApiClient user, string witness, string purpose, Record record) =>
        (await server.WitnessAsync(user, witness, purpose, record.PatientId)).ConfirmationId;

    /// <summary>The request as sent, which succeeds: its answer.</summary>
    private static async Task<string> SentAsync(ApiClient user, HttpMethod method, string path, object? body)
    {
        using var response = await user.SendRawAsync(method, path, body);
        var answer = await response.Content.ReadAsStringAsync(Ct);
        response.IsSuccessStatusCode.ShouldBeTrue($"{method} {path} answered {(int)response.StatusCode}: {answer}");
        return answer;
    }

    private async Task ShouldBeDoneAsync(string action, Record record, string answer)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var bookingId = record.Booking?.Id;
        switch (action)
        {
            case "plan":
                (await BookingAsync()).Notes.ShouldBe(PlanNote);
                break;
            case "start":
                (await BookingAsync()).ShouldSatisfyAllConditions(b => b.Status.ShouldBe(SurgeryStatus.InProgress), b => b.StartedAt.ShouldNotBeNull());
                break;
            case "consent-waiver":
                (await BookingAsync()).ConsentWaivedAt.ShouldNotBeNull();
                break;
            case "complete":
                (await BookingAsync()).Status.ShouldBe(SurgeryStatus.Completed);
                break;
            case "retry-charges":
                (await BookingAsync()).ShouldSatisfyAllConditions(b => b.ChargeStatus.ShouldBe(ChargeStatus.Posted), b => b.ChargeError.ShouldBeNull());
                break;
            case "pre-op-checklist":
                (await BookingAsync()).PreOpChecks.Single(e => e.Key == "npo").State.ShouldBe(ChecklistItemState.Done);
                break;
            case "sign-in":
                (await BookingAsync()).SignInCompletedAt.ShouldNotBeNull();
                break;
            case "count":
                var count = (await BookingAsync()).Counts.ShouldHaveSingleItem();
                (count.Category, count.Stage, count.Number).ShouldBe((CountCategory.Swabs, CountStage.Initial, 10));
                break;
            case "settle-count":
                (await BookingAsync()).CountDiscrepancies.ShouldHaveSingleItem().IsOpen.ShouldBeFalse();
                break;
            case "anaesthesia":
                var anaesthesia = await db.Set<AnaesthesiaRecord>().AsNoTracking().SingleAsync(r => r.SurgeryBookingId == bookingId, Ct);
                (anaesthesia.AsaGrade, anaesthesia.AirwayNotes).ShouldBe((AsaGrade.II, AirwayNotes));
                break;
            case "vitals":
                (await db.Set<AnaesthesiaRecord>().AsNoTracking().SingleAsync(r => r.SurgeryBookingId == bookingId, Ct)).Vitals.Count.ShouldBe(1);
                break;
            case "operation-note":
                (await db.Set<OperationNote>().AsNoTracking().SingleAsync(n => n.SurgeryBookingId == bookingId, Ct)).Findings.ShouldBe(Findings);
                break;
            case "materials":
                answer.ShouldContain(record.MaterialId!.Value.ToString());
                answer.ShouldContain("Polypropylene mesh");
                break;
            case "add-material":
                (await db.Set<SurgeryMaterial>().AsNoTracking().Where(m => m.SurgeryBookingId == bookingId).Select(m => m.ItemName).ToListAsync(Ct))
                    .ShouldHaveSingleItem().ShouldBe("Polypropylene mesh");
                break;
            case "remove-material":
                (await db.Set<SurgeryMaterial>().AsNoTracking().AnyAsync(m => m.Id == record.MaterialId, Ct)).ShouldBeFalse();
                break;
            case "correct-material":
                (await db.Set<ApprovalRequest>().AsNoTracking().CountAsync(
                    a => a.Kind == OtClinicalService.CorrectionKind && a.SubjectId == record.MaterialId && a.Status == ApprovalStatus.Pending, Ct)).ShouldBe(1);
                break;
            case "receive-in-recovery":
                (await db.Set<RecoveryRecord>().AsNoTracking().CountAsync(r => r.SurgeryBookingId == bookingId, Ct)).ShouldBe(1);
                break;
            case "recovery-record":
                (await RecoveryAsync()).Notes.ShouldBe(RecoveryNote);
                break;
            case "handover":
                (await RecoveryAsync()).ShouldSatisfyAllConditions(r => r.HandoverAt.ShouldNotBeNull(), r => r.HandoverConfirmedAtScreen.ShouldBeTrue());
                break;
            case "observation":
                (await RecoveryAsync()).Observations.Count.ShouldBe(1);
                break;
            case "discharge" or "override":
                var recovery = await RecoveryAsync();
                (recovery.Destination, recovery.OverrideReason).ShouldBe((RecoveryDestination.Ward, action == "override" ? OverrideReason : null));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }

        Task<SurgeryBooking> BookingAsync() => db.Set<SurgeryBooking>().AsNoTracking().SingleAsync(b => b.Id == bookingId, Ct);

        Task<RecoveryRecord> RecoveryAsync() => db.Set<RecoveryRecord>().AsNoTracking().SingleAsync(r => r.SurgeryBookingId == bookingId, Ct);
    }

    /// <summary>
    /// A patient's operation at the stage the action needs, taken there over the API by the theatre team (<see cref="TheatreCases"/>:
    /// the doctor operating, the second doctor giving the anaesthetic, the nurse), then the patient made restricted (VIP).
    /// </summary>
    private async Task<Record> RestrictedRecordAsync(string action)
    {
        var cases = new TheatreCases(server);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        Record record;
        switch (action)
        {
            case "consent-waiver":
                record = await EmergencyCaseAsync();
                break;
            case "plan" or "anaesthesia" or "vitals":
                record = await OfAsync(await cases.BookedAsync(Procedure));
                break;
            case "pre-op-checklist" or "add-material" or "materials" or "remove-material":
            {
                var c = await cases.InPreOpAsync(Laterality.NotApplicable, Procedure);
                var mesh = action is "materials" or "remove-material" ? await nurse.PostAsync<SurgeryMaterialDto>($"{c.Path}/materials", Mesh()) : null;
                record = (await OfAsync(c)) with { MaterialId = mesh?.Id };
                break;
            }

            case "sign-in" or "start":
            {
                var c = await cases.InPreOpAsync(Laterality.NotApplicable, Procedure);
                await cases.PreOpDoneAsync(c);
                if (action == "start")
                {
                    await cases.SignedInAndTimedOutAsync(c);
                }

                record = await OfAsync(c);
                break;
            }

            case "count" or "settle-count" or "operation-note" or "correct-material":
            {
                var c = await cases.UnderWayAsync(Laterality.NotApplicable, Procedure);
                if (action == "settle-count")
                {
                    await cases.CountedAsync(c, CountCategory.Needles, CountStage.Initial, 6);
                    await cases.CountedAsync(c, CountCategory.Needles, CountStage.Final, 5);
                }

                var mesh = action == "correct-material" ? await nurse.PostAsync<SurgeryMaterialDto>($"{c.Path}/materials", Mesh()) : null;
                record = (await OfAsync(c)) with { MaterialId = mesh?.Id };
                break;
            }

            case "complete" or "receive-in-recovery" or "recovery-record" or "handover" or "observation" or "discharge" or "override":
            {
                // Counted and signed out; then, as the action needs, completed, received in recovery, handed over (by the
                // anaesthetist from their own sign-in) and observed: 10 of 10, or 8 with the legs still numb from the spinal.
                var c = await cases.UnderWayAsync(Laterality.NotApplicable, Procedure);
                await cases.CountedAsync(c, CountCategory.Swabs, CountStage.Initial, 10);
                await cases.CountedAsync(c, CountCategory.Swabs, CountStage.Final, 10);
                await nurse.PostAsync($"{c.Path}/safety-checklist/sign-out", TheatreCases.AllDone(await nurse.GetAsync<SurgeryDetail>(c.Path), SafetyPhase.SignOut));
                var leaving = action is "discharge" or "override";
                if (leaving)
                {
                    await doctor.PostAsync($"{c.Path}/complete");
                }

                var received = action is "complete" or "receive-in-recovery"
                    ? null
                    : await nurse.PostAsync<RecoveryRecordDto>($"{c.Path}/recovery/receive", Receive());
                if (leaving)
                {
                    await (await server.SignInAsync(Users.SecondDoctor)).PostAsync<RecoveryRecordDto>($"{c.Path}/recovery/handover", new RecoveryHandoverRequest());
                    await nurse.PostAsync<RecoveryRecordDto>(
                        $"{c.Path}/recovery/observations", action == "discharge" ? Observation() : Observation() with { LimbsMoving = 0 });
                }

                record = (await OfAsync(c)) with { RecoveryVersion = received?.Version };
                break;
            }

            case "retry-charges":
            {
                // Counted, signed out and completed, its charges posted; then lost, as when Billing did not answer.
                var c = await cases.UnderWayAsync(Laterality.NotApplicable, Procedure);
                await cases.CountedAsync(c, CountCategory.Swabs, CountStage.Initial, 10);
                await cases.CountedAsync(c, CountCategory.Swabs, CountStage.Final, 10);
                await nurse.PostAsync($"{c.Path}/safety-checklist/sign-out", TheatreCases.AllDone(await nurse.GetAsync<SurgeryDetail>(c.Path), SafetyPhase.SignOut));
                await doctor.PostAsync($"{c.Path}/complete");
                record = await OfAsync(c);
                await using var scope = server.Services.CreateAsyncScope();
                var bookings = scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<SurgeryBooking>().IgnoreQueryFilters().Where(b => b.Id == record.Booking!.Id);
                (await bookings.Select(b => b.ChargeStatus).SingleAsync(Ct)).ShouldBe(ChargeStatus.Posted, "the operation's charges are posted when it is completed");
                (await bookings.ExecuteUpdateAsync(s => s.SetProperty(b => b.ChargeStatus, ChargeStatus.Failed).SetProperty(b => b.ChargeError, "Billing did not answer (test)"), Ct))
                    .ShouldBe(1);
                break;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }

        await RestrictedRecords.MakeVipAsync(server, record.PatientId);
        return record;

        async Task<Record> OfAsync(TheatreCases.Case c) => new(c.PatientId, c.Path, await doctor.GetAsync<SurgeryDetail>(c.Path));
    }

    /// <summary>
    /// An emergency operation booked for a patient at the emergency department, before any consent is taken, with a surgeon new
    /// to the run: only the operating surgeon waives consent, from their own sign-in (<see cref="SurgeryBooking.WaiveConsent"/>),
    /// so the account sent to it is made that surgeon (<see cref="ActorAsync"/>).
    /// </summary>
    private async Task<Record> EmergencyCaseAsync()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var (patientId, visit) = await EmergencyDepartmentTests.EmergencyVisitAsync(await server.SignInAsync(Users.FrontOffice));
        Guid surgeonId;
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var surgeon = new Practitioner
            {
                Code = "OTRR" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(),
                Title = "Dr.",
                FirstName = "Kiran",
                LastName = "Rao",
                DisplayName = "Dr. Kiran Rao",
                Kind = PractitionerKind.Consultant,
            };
            db.Add(surgeon);
            await db.SaveChangesAsync(Ct);
            surgeonId = surgeon.Id;
        }

        var booked = await doctor.PostAsync<SurgeryCreated>(TheatreCases.Bookings, new CreateSurgeryBookingRequest(
            PatientId: patientId, AdmissionId: null, VisitId: visit.Id, ProcedureServiceItemId: null, ProcedureCode: null,
            ProcedureName: "Laparotomy for a ruptured spleen", Laterality: Laterality.NotApplicable, Diagnosis: "Splenic injury after a road accident",
            SurgeonId: surgeonId, AssistantIds: null, AnaesthetistId: null, AnaesthesiaType: AnaesthesiaType.GA, Priority: SurgeryPriority.Emergency,
            PreferredDate: null, TheatreId: null, ScheduledStart: null, ScheduledEnd: null, Notes: null));
        var path = $"{TheatreCases.Bookings}/{booked.Id}";
        return new Record(patientId, path, await doctor.GetAsync<SurgeryDetail>(path), SurgeonId: surgeonId);
    }

    /// <summary>
    /// The account the action is sent from. For the consent waiver it is linked to the case's operating surgeon and signed in
    /// again, so that its sign-in names the practitioner as a surgeon's does; every other action needs only the permission.
    /// </summary>
    private async Task<ApiClient> ActorAsync(string action, Record record, ApiClient account)
    {
        if (action != "consent-waiver")
        {
            return account;
        }

        var me = await account.GetAsync<AuthUser>("/api/v1/auth/me");
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<User>().IgnoreQueryFilters()
                .Where(u => u.Id == me.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.PractitionerId, record.SurgeonId), Ct);
        }

        return (await server.SignInNewSessionAsync(me.UserName)).Client;
    }

    private static AddSurgeryMaterialRequest Mesh() => new(
        MaterialKind.Implant, null, "Polypropylene mesh", "Ethicon", "PM" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(), null, null, 1m, 4_500m,
        "Prolene", "Polypropylene, 15 x 15 cm", 5_200m);

    private static ReceiveInRecoveryRequest Receive() => new(AirwayDevice.None, OxygenDelivery.FaceMask, 6m, PreAnaesthesiaSystolic: 126);

    private static AddRecoveryObservationRequest Observation() => new(
        HeartRate: 82, Systolic: 122, Diastolic: 76, SpO2: 97, OnOxygen: false, RespiratoryRate: 14, TemperatureC: 36.4m,
        RecoveryConsciousness.Alert, RecoveryBreathing.DeepBreathAndCough, LimbsMoving: 4, PainScore: 2, Ponv.None);

    private sealed record Record(
        Guid PatientId, string Path, SurgeryDetail? Booking = null, Guid? MaterialId = null, uint? RecoveryVersion = null, Guid? SurgeonId = null);
}
