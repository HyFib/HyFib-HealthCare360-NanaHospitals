using System.Net;
using HyFib.HealthCare360.Modules.Inpatient;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Beds;
using HyFib.HealthCare360.Modules.Inpatient.Features.Discharge;
using HyFib.HealthCare360.Modules.Inpatient.Features.Mar;
using HyFib.HealthCare360.Modules.Inpatient.Features.Nursing;
using HyFib.HealthCare360.Modules.Inpatient.Features.Transfers;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The in-patient lists follow the restricted-record rule (IP-1, review of 2 December 2026), as the bed board and the ward
/// round do: a restricted (VIP) patient the user may not open is "Restricted patient" (on the admissions search, by the
/// initials, as the patient search shows them), and the clinical text the chart would refuse (a handover's SBAR, a dose's
/// medicine, a restraint's method, a transfer's summary, a consultant's visit notes) is left out, for a patient in a
/// sensitive category the user does not hold too; the bed and what needs doing stay. Views of a stay other than the
/// admission itself need the same access as the admission. Reading a list is audited with the patients it listed. The
/// message that tells every nurse in charge of a transfer leaves out what the transfer list leaves out for them.
/// </summary>
public sealed class WardListPrivacyTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_restricted_patient_is_not_named_on_the_ward_lists_and_their_clinical_text_is_left_out()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var (patient, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var wardId = (await doctor.GetAsync<AdmissionDetail>($"{DischargeStays.Admissions}/{stay.Id}")).WardId.ShouldNotBeNull();
        var name = await RestrictedRecords.FullNameAsync(server, patient.Id);

        // The ward's work for the patient: a handover, a dose due, a restraint, a transfer asked for, a discharge begun.
        await nurse.PostAsync<HandoverDto>($"/api/v1/nursing/admissions/{stay.Id}/handovers",
            new AddHandoverRequest("Post-operative day one, pain controlled", "Laparotomy", null, "Mobilise in the morning", "Drain output at 6 am"));
        await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/admissions/{stay.Id}/mar", new AddAdHocDoseRequest(
            null, "Paracetamol 500 mg Tablet", "1 tablet", "Oral", DateTimeOffset.UtcNow.AddMinutes(10), GivenNow: false, null, null, null, null));
        var restraint = await doctor.PostAsync<RestraintEpisodeDto>($"/api/v1/nursing/admissions/{stay.Id}/restraints", new OrderRestraintRequest(
            RestraintType.Physical, "Soft wrist holders, both wrists", "Pulling at his drain and striking out at staff",
            "Talking down, a sitter for an hour, his son at the bedside", 2, 15));
        var sideRoom = await TestBeds.AddAsync(server, "SPW");
        await nurse.PostAsync<TransferRequestDto>($"{DischargeStays.Admissions}/{stay.Id}/transfer-requests",
            new RequestTransferRequest(sideRoom.BedId, "Needs a side room", "Agitated after surgery; drain in place.", null, null, false));
        await nurse.PostAsync<DischargeResult>($"{DischargeStays.Admissions}/{stay.Id}/discharge/initiate", new InitiateDischargeRequest(null, null));

        // The record is made restricted. The ward's nurse may not open it.
        await RestrictedRecords.MakeVipAsync(server, patient.Id);
        var since = DateTimeOffset.UtcNow.AddSeconds(-5);
        try
        {
            var handover = (await nurse.GetAsync<List<WardHandoverItem>>($"/api/v1/nursing/wards/{wardId}/handovers"))
                .Single(h => h.Handover.AdmissionId == stay.Id);
            (handover.PatientName, handover.Withheld, handover.Handover.Situation, handover.Handover.PendingTasks)
                .ShouldBe(("Restricted patient", true, string.Empty, (string?)null));

            var dose = (await nurse.GetAsync<List<WardMarItem>>($"/api/v1/nursing/wards/{wardId}/mar/due?withinMinutes=60"))
                .Single(d => d.AdmissionId == stay.Id);
            (dose.PatientName, dose.DrugName, dose.Dose, dose.Withheld).ShouldBe(("Restricted patient", string.Empty, string.Empty, true));
            dose.Uhid.ShouldBe(patient.Uhid, "the bed and the UHID stay, so the dose is found");

            var restrained = (await nurse.GetAsync<List<WardRestraintItem>>($"/api/v1/nursing/wards/{wardId}/restraints"))
                .Single(r => r.EpisodeId == restraint.Id);
            (restrained.PatientName, restrained.Method, restrained.Withheld).ShouldBe(("Restricted patient", string.Empty, true));

            var transfer = (await nurse.GetAsync<List<TransferRequestDto>>($"/api/v1/inpatient/transfer-requests?wardId={wardId}"))
                .Single(t => t.AdmissionId == stay.Id);
            (transfer.PatientName, transfer.ClinicalSummary, transfer.Reason, transfer.Withheld).ShouldBe(("Restricted patient", string.Empty, string.Empty, true));

            (await nurse.GetAsync<List<PendingDischargeItem>>($"/api/v1/inpatient/discharges/pending?wardId={wardId}"))
                .Single(p => p.AdmissionId == stay.Id).PatientName.ShouldBe("Restricted patient");
            (await nurse.GetAsync<PagedResult<AdmissionListItem>>($"{DischargeStays.Admissions}?wardId={wardId}&activeOnly=true&pageSize=200"))
                .Items.Single(a => a.Id == stay.Id).PatientName.ShouldBe(PatientNames.Restricted(name), "a search tells two patients apart by the initials");
            (await nurse.GetAsync<PagedResult<BedHistoryItem>>($"/api/v1/beds/{stay.BedId}/history")).Items.Single(h => h.AdmissionId == stay.Id)
                .PatientName.ShouldBe("Restricted patient");

            // Who may open restricted records sees the name.
            (await admin.GetAsync<PagedResult<AdmissionListItem>>($"{DischargeStays.Admissions}?wardId={wardId}&activeOnly=true&pageSize=200"))
                .Items.Single(a => a.Id == stay.Id).PatientName.ShouldBe(name);

            // The stay's other views need the access the admission needs.
            foreach (var view in new[] { "bed-history", "charges", "consultant-visits", "transfer-requests", "discharge/clearance" })
            {
                (await DischargeStays.RefusalAsync(nurse, HttpMethod.Get, $"{DischargeStays.Admissions}/{stay.Id}/{view}", null))
                    .ShouldBe((HttpStatusCode.Forbidden, "patient.restricted"), view);
            }

            // Each list read is PHI access, naming the patients it listed.
            (await RestrictedRecords.AuditAsync(server, "ward.mar_due.viewed", since))
                .ShouldContain(a => a.UserName == Users.Nurse && a.Details!.Contains(patient.Id.ToString()));
            (await RestrictedRecords.AuditAsync(server, "inpatient.admissions.searched", since))
                .ShouldContain(a => a.UserName == Users.Nurse && a.Details!.Contains(patient.Id.ToString()));
        }
        finally
        {
            // The run's other tests read the same ward: the restraint ends, as a doctor ends it.
            await RestrictedRecords.MakeVipAsync(server, patient.Id, vip: false);
            await doctor.PostAsync<RestraintEpisodeDto>($"/api/v1/nursing/restraints/{restraint.Id}/release", new ReleaseRestraintRequest("Settled; holders removed"));
        }
    }

    [Fact]
    public async Task A_patient_in_a_category_the_nurse_does_not_hold_keeps_the_name_without_the_clinical_text()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (patient, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var wardId = (await doctor.GetAsync<AdmissionDetail>($"{DischargeStays.Admissions}/{stay.Id}")).WardId.ShouldNotBeNull();
        var name = await RestrictedRecords.FullNameAsync(server, patient.Id);
        await nurse.PostAsync<HandoverDto>($"/api/v1/nursing/admissions/{stay.Id}/handovers",
            new AddHandoverRequest("Day two after the procedure, bleeding settled", null, null, null, null));
        await nurse.PostAsync<MarEntryDto>($"/api/v1/nursing/admissions/{stay.Id}/mar", new AddAdHocDoseRequest(
            null, "Misoprostol 200 mcg Tablet", "1 tablet", "Oral", DateTimeOffset.UtcNow.AddMinutes(10), GivenNow: false, null, null, null, null));
        await doctor.PostAsync<ConsultantVisitDto>($"{DischargeStays.Admissions}/{stay.Id}/consultant-visits",
            new RecordConsultantVisitRequest(null, null, "Bleeding settled after the evacuation; continue observation"));

        // The record is put in the MTP category, which the ward's nurses do not hold.
        await RestrictedRecords.PutInCategoryAsync(server, patient.Id, SensitiveCategory.Mtp);

        var handover = (await nurse.GetAsync<List<WardHandoverItem>>($"/api/v1/nursing/wards/{wardId}/handovers")).Single(h => h.Handover.AdmissionId == stay.Id);
        (handover.PatientName, handover.Withheld, handover.Handover.Situation).ShouldBe((name, true, string.Empty));
        var dose = (await nurse.GetAsync<List<WardMarItem>>($"/api/v1/nursing/wards/{wardId}/mar/due?withinMinutes=60")).Single(d => d.AdmissionId == stay.Id);
        (dose.PatientName, dose.DrugName, dose.Withheld).ShouldBe((name, string.Empty, true));

        // The stay's consultant visits open for the nurse, as the admission does, without their notes.
        (await nurse.GetAsync<List<ConsultantVisitDto>>($"{DischargeStays.Admissions}/{stay.Id}/consultant-visits"))
            .ShouldHaveSingleItem().Notes.ShouldBeNull();

        // Out of the category, the sheet and the visits show it all again.
        await RestrictedRecords.PutInCategoryAsync(server, patient.Id, SensitiveCategory.None);
        (await nurse.GetAsync<List<WardHandoverItem>>($"/api/v1/nursing/wards/{wardId}/handovers")).Single(h => h.Handover.AdmissionId == stay.Id)
            .Handover.Situation.ShouldBe("Day two after the procedure, bleeding settled");
        (await nurse.GetAsync<List<ConsultantVisitDto>>($"{DischargeStays.Admissions}/{stay.Id}/consultant-visits"))
            .ShouldHaveSingleItem().Notes.ShouldBe("Bleeding settled after the evacuation; continue observation");
    }

    [Fact]
    public async Task The_nurses_in_charge_are_told_of_a_transfer_without_the_reason_the_transfer_list_leaves_out_for_them()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (patient, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var sideRoom = await TestBeds.AddAsync(server, "SPW");

        // A nurse in charge as the hospital names one: told of every transfer asked for in the facility, and holding neither
        // the restricted-read permission nor a sensitive category's.
        var inCharge = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "transfer notices", InpatientPermissions.NursingInCharge);
        var inChargeId = (await inCharge.GetAsync<AuthUser>("/api/v1/auth/me")).Id;
        try
        {
            // A restricted record: the ward's nurse breaks the glass to ask. The message keeps the UHID, the wards and the bed,
            // and leaves the reason out, as the transfer list does for the nurse in charge.
            await RestrictedRecords.MakeVipAsync(server, patient.Id);
            await RestrictedRecordActors.BreakGlassAsync(nurse, patient.Id);
            var restricted = await AskTransferAsync(nurse, stay.Id, sideRoom.BedId, "Needs barrier nursing in a side room");
            (await TransferNoticeAsync(inChargeId, restricted))
                .ShouldBe($"{patient.Uhid} from {restricted.FromWardName} to {restricted.ToWardName} bed {restricted.ToBedLabel}.");
            (await ListedForAsync(inCharge, restricted)).Reason.ShouldBeEmpty();
            await CancelTransferAsync(nurse, restricted);

            // A record in a sensitive category, which not every nurse in charge holds: the same.
            await RestrictedRecords.MakeVipAsync(server, patient.Id, vip: false);
            await RestrictedRecords.PutInCategoryAsync(server, patient.Id, SensitiveCategory.MentalHealth);
            var confidential = await AskTransferAsync(nurse, stay.Id, sideRoom.BedId, "Psychiatry review on the closed ward");
            (await TransferNoticeAsync(inChargeId, confidential))
                .ShouldBe($"{patient.Uhid} from {confidential.FromWardName} to {confidential.ToWardName} bed {confidential.ToBedLabel}.");
            (await ListedForAsync(inCharge, confidential)).Reason.ShouldBeEmpty();
            await CancelTransferAsync(nurse, confidential);

            // Any other record: the reason too, as the list shows it.
            await RestrictedRecords.PutInCategoryAsync(server, patient.Id, SensitiveCategory.None);
            var ordinary = await AskTransferAsync(nurse, stay.Id, sideRoom.BedId, "Family asked for a semi-private room");
            (await TransferNoticeAsync(inChargeId, ordinary))
                .ShouldBe($"{patient.Uhid} from {ordinary.FromWardName} to {ordinary.ToWardName} bed {ordinary.ToBedLabel}: Family asked for a semi-private room");
            (await ListedForAsync(inCharge, ordinary)).Reason.ShouldBe("Family asked for a semi-private room");
            await CancelTransferAsync(nurse, ordinary);
        }
        finally
        {
            await RestrictedRecords.MakeVipAsync(server, patient.Id, vip: false);
            await RestrictedRecords.PutInCategoryAsync(server, patient.Id, SensitiveCategory.None);
        }
    }

    private static Task<TransferRequestDto> AskTransferAsync(ApiClient nurse, Guid admissionId, Guid bedId, string reason) =>
        nurse.PostAsync<TransferRequestDto>($"{DischargeStays.Admissions}/{admissionId}/transfer-requests",
            new RequestTransferRequest(bedId, reason, "Stable; observations and medicines as charted.", null, null, false));

    private static Task<TransferRequestDto> CancelTransferAsync(ApiClient nurse, TransferRequestDto transfer) =>
        nurse.PostAsync<TransferRequestDto>($"/api/v1/inpatient/transfer-requests/{transfer.Id}/cancel", new DecideTransferRequest("Not needed now", transfer.Version));

    private static async Task<TransferRequestDto> ListedForAsync(ApiClient user, TransferRequestDto transfer) =>
        (await user.GetAsync<List<TransferRequestDto>>("/api/v1/inpatient/transfer-requests")).Single(t => t.Id == transfer.Id);

    /// <summary>The body of the one message that told the user of the transfer.</summary>
    private async Task<string?> TransferNoticeAsync(Guid userId, TransferRequestDto transfer)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var told = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<UserNotification>().AsNoTracking()
            .Where(n => n.UserId == userId && n.Link == "/inpatient/transfers" && n.CreatedAt >= transfer.RequestedAt)
            .ToListAsync(Ct);
        var notice = told.ShouldHaveSingleItem();
        notice.Title.ShouldBe($"Transfer requested to {transfer.ToWardName}");
        return notice.Body;
    }
}
