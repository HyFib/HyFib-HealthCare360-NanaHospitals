using System.Text.Json;
using HyFib.HealthCare360.Modules.Pharmacy;
using HyFib.HealthCare360.Modules.Pharmacy.Domain;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Adr;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Queue;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Acting on a restricted (VIP) patient's prescription, refill request, ward indent or ADR report opens their record, as
/// opening it does (EHR-07): closing a prescription, authorising its refills, rejecting a refill request, cancelling a ward
/// indent and sending an ADR report are refused to a user who may not open the record, and nothing of the patient's changes;
/// a break-the-glass grant, or the restricted-read permission, lets them through. Their siblings (opening the prescription,
/// approving a refill, raising an indent, correcting a report) already checked; these five did not when the check reached main
/// (PatientAccessGuardTests, the baseline).
/// </summary>
public sealed class PharmacyActionsOnRestrictedRecordTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Actions => ["close", "refills", "reject", "cancel-indent", "submit"];

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Is_refused_to_a_user_who_may_not_open_the_record_until_the_glass_is_broken_and_allowed_to_one_who_may(string action)
    {
        // Refused, with nothing of the patient's changed; let through once the user breaks the glass.
        var record = await RestrictedRecordAsync();
        var user = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "pharmacy " + action, Permission(action));
        var before = await RestrictedRecordActors.FootprintAsync(server, record.PatientId);

        await RestrictedRecordActors.ShouldBeRefusedAsync(user, HttpMethod.Post, Path(action, record), Body(action, record));
        (await RestrictedRecordActors.FootprintAsync(server, record.PatientId)).ShouldBe(before, $"a refused {action} changes nothing of the patient's");

        await RestrictedRecordActors.BreakGlassAsync(user, record.PatientId);
        await user.PostAsync(Path(action, record), Body(action, record));
        await ShouldBeDoneAsync(action, record);

        // One who may open restricted records (patients.restricted.read) is let through at once.
        var another = await RestrictedRecordAsync();
        var mayOpen = await RestrictedRecordActors.WhoMayOpenAsync(server, "pharmacy " + action, Permission(action));
        await mayOpen.PostAsync(Path(action, another), Body(action, another));
        await ShouldBeDoneAsync(action, another);
    }

    private static string Permission(string action) => action switch
    {
        "close" => PharmacyPermissions.Dispense,
        "refills" or "reject" => PharmacyPermissions.Refills,
        "cancel-indent" => PharmacyPermissions.IpIssue,
        "submit" => PharmacyPermissions.AdrManage,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static string Path(string action, Record record) => action switch
    {
        "close" => $"/api/v1/pharmacy/queue/{record.EntryId}/close",
        "refills" => $"/api/v1/pharmacy/queue/{record.EntryId}/refills",
        "reject" => $"/api/v1/pharmacy/refills/{record.RefillId}/reject",
        "cancel-indent" => $"/api/v1/pharmacy/ward-indents/{record.IndentId}/cancel",
        "submit" => $"/api/v1/pharmacy/adr/{record.Adr.Id}/submit",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static object Body(string action, Record record) => action switch
    {
        "close" => new CloseQueueEntryRequest("The patient will buy it outside"),
        "refills" => new AuthorizeRefillsRequest(2, Today().AddDays(30), "Two refills for the month"),
        "reject" => new PharmacyReasonRequest("Seen in clinic; a new prescription follows"),
        "cancel-indent" => new PharmacyReasonRequest("Shifted to oral medicines"),
        "submit" => new SubmitAdrReportRequest(WhoUmcCausality.Probable, Today(), "AMC-RR-1", record.Adr.Version),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private async Task ShouldBeDoneAsync(string action, Record record)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        switch (action)
        {
            case "close":
                (await db.Set<PharmacyQueueEntry>().AsNoTracking().SingleAsync(e => e.Id == record.EntryId, Ct)).Status.ShouldBe(QueueEntryStatus.Cancelled);
                break;
            case "refills":
                (await db.Set<PharmacyQueueEntry>().AsNoTracking().SingleAsync(e => e.Id == record.EntryId, Ct)).RefillsAuthorized.ShouldBe(2);
                break;
            case "reject":
                (await db.Set<RefillRequest>().AsNoTracking().SingleAsync(r => r.Id == record.RefillId, Ct)).Status.ShouldBe(RefillStatus.Rejected);
                break;
            case "cancel-indent":
                (await db.Set<WardIndent>().AsNoTracking().SingleAsync(i => i.Id == record.IndentId, Ct)).Status.ShouldBe(WardIndentStatus.Cancelled);
                break;
            case "submit":
                (await db.Set<AdrReport>().AsNoTracking().SingleAsync(r => r.Id == record.Adr.Id, Ct)).Status.ShouldBe(AdrReportStatus.Submitted);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }

    /// <summary>
    /// A patient with an out-patient prescription in the queue, a refill request of it, a ward indent and an ADR report a nurse
    /// made, then made restricted (VIP). The pharmacy's documents are written straight to the database, as the pharmacy keeps
    /// them (<see cref="PharmacyRestrictedNameTests"/>); the report through the API, before the record is restricted.
    /// </summary>
    private async Task<Record> RestrictedRecordAsync()
    {
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var facilityId = await ClinicalRecordTestData.FacilityAsync(nurse);
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var now = DateTimeOffset.UtcNow;
        var entry = new PharmacyQueueEntry
        {
            FacilityId = facilityId,
            PrescriptionId = Guid.CreateVersion7(),
            PrescriptionNumber = "RXRR" + Digits(9),
            PatientId = patient.Id,
            PractitionerId = practitionerId,
            SignedAt = now,
            ReceivedAt = now,
        };
        var refill = new RefillRequest
        {
            FacilityId = facilityId,
            Number = "RFRR" + Digits(9),
            QueueEntryId = entry.Id,
            PatientId = patient.Id,
            Channel = RefillChannel.Staff,
            RequestedAt = now,
        };
        var indent = new WardIndent
        {
            FacilityId = facilityId,
            Number = "WIRR" + Digits(9),
            PatientId = patient.Id,
            AdmissionId = Guid.CreateVersion7(),
            WardName = "General Ward",
            BedLabel = "GW-01",
            RaisedAt = now,
        };
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            db.AddRange(entry, refill, indent);
            await db.SaveChangesAsync(Ct);
        }

        var today = Today();
        var suspect = new AdrDrug(
            "Ceftriaxone 1 g Injection", "Lupin", "CT2407", new DateOnly(2027, 6, 30), "1 g", "IV", "Twice a day", today.AddDays(-2), today,
            "Pneumonia", Suspected: true, AdrActionTaken.Withdrawn, ChallengeResult.Yes, ChallengeResult.NotApplicable);
        var adr = await nurse.PostAsync<AdrReportDto>("/api/v1/pharmacy/adr", new SaveAdrReportRequest(
            patient.Id, null, today, "Generalised urticaria 20 minutes after the second dose", today, null,
            AdrSeriousness.RequiredIntervention, AdrOutcome.Recovering, 62m, null, null, [suspect], "Staff nurse, ward 3"));

        await RestrictedRecords.MakeVipAsync(server, patient.Id);
        return new Record(patient.Id, entry.Id, refill.Id, indent.Id, adr);
    }

    private sealed record Record(Guid PatientId, Guid EntryId, Guid RefillId, Guid IndentId, AdrReportDto Adr);

    private static DateOnly Today() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(i => i == 0 ? Random.Shared.Next(1, 10) : Random.Shared.Next(10)));
}
