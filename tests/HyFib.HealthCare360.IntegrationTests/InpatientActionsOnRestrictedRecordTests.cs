using System.Text.Json;
using HyFib.HealthCare360.Modules.Inpatient;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Discharge;
using HyFib.HealthCare360.Modules.Inpatient.Features.Transfers;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Acting on a restricted (VIP) patient's stay opens their record, as opening the admission does (EHR-07): changing the
/// admission, moving the patient to another bed, recording or removing a consultant's visit, starting, revoking and completing
/// the discharge, asking for a transfer to another ward and cancelling the admission are refused to a user who may not open
/// the record, and nothing of the patient's changes; a break-the-glass grant, or the restricted-read permission, lets them
/// through. The admission's own page and its other views (bed history, day charges, visits, billing clearance) already
/// checked; these nine did not when the check reached main (PatientAccessGuardTests, the baseline).
/// </summary>
public sealed class InpatientActionsOnRestrictedRecordTests(HospitalServer server)
{
    private const string Admissions = DischargeStays.Admissions;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Actions =>
        ["update", "transfer", "record-visit", "cancel-visit", "initiate", "revoke", "complete", "request-transfer", "cancel"];

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Is_refused_to_a_user_who_may_not_open_the_record_until_the_glass_is_broken_and_allowed_to_one_who_may(string action)
    {
        // Refused, with nothing of the patient's changed; let through once the user breaks the glass.
        var stay = await RestrictedStayAsync(action);
        var user = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "inpatient " + action, Permission(action));
        var before = await RestrictedRecordActors.FootprintAsync(server, stay.PatientId);

        await RestrictedRecordActors.ShouldBeRefusedAsync(user, Method(action), Path(action, stay), Body(action, stay));
        (await RestrictedRecordActors.FootprintAsync(server, stay.PatientId)).ShouldBe(before, $"a refused {action} changes nothing of the patient's");

        await RestrictedRecordActors.BreakGlassAsync(user, stay.PatientId);
        await SendAsync(user, action, stay);
        await ShouldBeDoneAsync(action, stay);

        // One who may open restricted records (patients.restricted.read) is let through at once.
        var another = await RestrictedStayAsync(action);
        var mayOpen = await RestrictedRecordActors.WhoMayOpenAsync(server, "inpatient " + action, Permission(action));
        await SendAsync(mayOpen, action, another);
        await ShouldBeDoneAsync(action, another);
    }

    private static string Permission(string action) => action switch
    {
        "update" or "cancel" => InpatientPermissions.Admit,
        "transfer" or "request-transfer" => InpatientPermissions.Transfer,
        "record-visit" or "cancel-visit" => InpatientPermissions.NursingChart,
        "initiate" or "revoke" or "complete" => InpatientPermissions.Discharge,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static HttpMethod Method(string action) => action == "update" ? HttpMethod.Put : HttpMethod.Post;

    private static string Path(string action, Stay stay) => action switch
    {
        "update" => $"{Admissions}/{stay.AdmissionId}",
        "transfer" => $"{Admissions}/{stay.AdmissionId}/transfer",
        "record-visit" => $"{Admissions}/{stay.AdmissionId}/consultant-visits",
        "cancel-visit" => $"{Admissions}/consultant-visits/{stay.VisitId}/cancel",
        "initiate" => $"{Admissions}/{stay.AdmissionId}/discharge/initiate",
        "revoke" => $"{Admissions}/{stay.AdmissionId}/discharge/revoke",
        "complete" => DischargeStays.Complete(stay.AdmissionId),
        "request-transfer" => $"/api/v1/inpatient/admissions/{stay.AdmissionId}/transfer-requests",
        "cancel" => $"{Admissions}/{stay.AdmissionId}/cancel",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static object Body(string action, Stay stay) => action switch
    {
        "update" => new UpdateAdmissionRequest(
            null, stay.ConsultantId, "Revised: lobar pneumonia", null, null, false, null, null, null, null, null, stay.Version, "Corrected after the X-ray"),
        "transfer" => new TransferPatientRequest(stay.ToBedId, "Closer to the nurses' station", null, null, null),
        "record-visit" => new RecordConsultantVisitRequest(stay.ConsultantId, null, "Reviewed; plan continued"),
        "cancel-visit" => new CancelConsultantVisitRequest("Recorded on the wrong stay"),
        "initiate" => new InitiateDischargeRequest(null, null),
        "revoke" => new RevokeDischargeRequest("The family asked to stay another day"),
        "complete" => new CompleteDischargeRequest(DischargeType.Normal, null, "Discharged home", NotifyPatient: false),
        "request-transfer" => new RequestTransferRequest(stay.ToBedId, "Needs a private room", "Stable; observations and medicines as charted.", null, null, false),
        "cancel" => new CancelAdmissionRequest("Admitted in error"),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static async Task SendAsync(ApiClient user, string action, Stay stay)
    {
        using var response = await user.SendRawAsync(Method(action), Path(action, stay), Body(action, stay));
        response.IsSuccessStatusCode.ShouldBeTrue($"{action}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    private async Task ShouldBeDoneAsync(string action, Stay stay)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var admission = await db.Set<Admission>().AsNoTracking().SingleAsync(a => a.Id == stay.AdmissionId, Ct);
        switch (action)
        {
            case "update":
                admission.ProvisionalDiagnosis.ShouldBe("Revised: lobar pneumonia");
                break;
            case "transfer":
                admission.BedId.ShouldBe(stay.ToBedId);
                break;
            case "record-visit":
                (await db.Set<ConsultantVisit>().AsNoTracking().SingleAsync(v => v.AdmissionId == stay.AdmissionId, Ct)).Notes.ShouldBe("Reviewed; plan continued");
                break;
            case "cancel-visit":
                (await db.Set<ConsultantVisit>().AsNoTracking().AnyAsync(v => v.Id == stay.VisitId, Ct)).ShouldBeFalse();
                break;
            case "initiate":
                admission.Status.ShouldBe(AdmissionStatus.DischargeInitiated);
                break;
            case "revoke":
                admission.Status.ShouldBe(AdmissionStatus.Admitted);
                break;
            case "complete":
                admission.Status.ShouldBe(AdmissionStatus.Discharged);
                break;
            case "request-transfer":
                (await db.Set<TransferRequest>().AsNoTracking().SingleAsync(t => t.AdmissionId == stay.AdmissionId, Ct)).Status.ShouldBe(TransferRequestStatus.Pending);
                break;
            case "cancel":
                admission.Status.ShouldBe(AdmissionStatus.Cancelled);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }

    /// <summary>
    /// A new patient admitted to a bed of their own and brought to the point the action starts from (the discharge started,
    /// for revoking it; started and cleared by billing, for completing it; a visit recorded, for cancelling it), then made
    /// restricted (VIP). It is built through the API, as the staff do, before the record is restricted.
    /// </summary>
    private async Task<Stay> RestrictedStayAsync(string action)
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var (patient, created) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var detail = await doctor.GetAsync<AdmissionDetail>($"{Admissions}/{created.Id}");
        var consultantId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();

        // The bed to move to: another of the same ward (a direct transfer), or one of another ward (a request).
        var toBedId = action switch
        {
            "transfer" => (await TestBeds.AddAsync(server, detail.WardId!.Value)).BedId,
            "request-transfer" => (await TestBeds.AddAsync(server, "PVT")).BedId,
            _ => Guid.Empty,
        };
        Guid? visitId = null;
        switch (action)
        {
            case "cancel-visit":
                visitId = (await doctor.PostAsync<ConsultantVisitDto>($"{Admissions}/{created.Id}/consultant-visits",
                    new RecordConsultantVisitRequest(consultantId, null, "Seen on the round"))).Id;
                break;
            case "revoke":
                await nurse.PostAsync<DischargeResult>($"{Admissions}/{created.Id}/discharge/initiate", new InitiateDischargeRequest(null, null));
                break;
            case "complete":
                await DischargeStays.InitiateAndClearAsync(server, nurse, created.Id);
                break;
        }

        await RestrictedRecords.MakeVipAsync(server, patient.Id);
        return new Stay(patient.Id, created.Id, consultantId, toBedId, visitId, detail.Version);
    }

    private sealed record Stay(Guid PatientId, Guid AdmissionId, Guid ConsultantId, Guid ToBedId, Guid? VisitId, uint Version);
}
