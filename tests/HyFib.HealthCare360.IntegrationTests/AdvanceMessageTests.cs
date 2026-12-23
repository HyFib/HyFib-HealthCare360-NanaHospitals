using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Features.Payments;
using HyFib.HealthCare360.Modules.Billing.Features.Shifts;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Beds;
using HyFib.HealthCare360.Modules.Inpatient.Features.Masters;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PaymentMode = HyFib.HealthCare360.Modules.Billing.Domain.PaymentMode;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The receipt of an in-patient advance goes by SMS when the money is taken, and on WhatsApp only once someone else has
/// checked it. Every hour the people who check are told how many wait.
/// </summary>
public sealed class AdvanceMessageTests(HospitalServer server)
{
    private const string Messages = "/api/v1/billing/ip-advances/messages";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_advance_receipt_waits_for_someone_to_check_it_before_it_goes_on_whatsapp()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var (patientId, accountId) = await AdmittedAsync(frontOffice, doctor, billing);
        if (await StatusAsync(billing, HttpMethod.Get, "/api/v1/billing/shifts/current") == HttpStatusCode.NoContent)
        {
            await billing.PostAsync<ShiftDto>("/api/v1/billing/shifts/open", new OpenShiftRequest("IP billing", 0m));
        }

        // Until WhatsApp is switched on for receipts, nothing waits.
        var before = await AdvanceAsync(billing, accountId, 1_000m);
        (await admin.GetAsync<IpAdvanceMessageList>($"{Messages}?pageSize=200")).Items.ShouldNotContain(m => m.Advance.Id == before.Id);

        var facilityId = await SwitchOnAsync(before.Id);
        try
        {
            var first = await AdvanceAsync(billing, accountId, 5_000m);
            var second = await AdvanceAsync(billing, accountId, 2_500m);
            (await SentAsync(patientId)).ShouldBe((3, 1), "the SMS of each advance, and no WhatsApp message of these two");

            // The billing desk sees on the advance list that they wait, but does not check its own work.
            (await ListedAsync(billing, first.Id)).Message.ShouldBe(AdvanceMessageStatus.Waiting);
            (await ListedAsync(billing, before.Id)).Message.ShouldBeNull();
            (await StatusAsync(billing, HttpMethod.Get, Messages)).ShouldBe(HttpStatusCode.Forbidden);
            (await StatusAsync(billing, HttpMethod.Post, $"{Messages}/send", new SendAdvanceMessagesRequest([first.Id]))).ShouldBe(HttpStatusCode.Forbidden);

            var waiting = await admin.GetAsync<IpAdvanceMessageList>($"{Messages}?pageSize=200");
            (waiting.InUse, waiting.EveryMinutes).ShouldBe((true, 60));
            var item = waiting.Items.Single(m => m.Advance.Id == first.Id);
            (item.Advance.Amount, item.TakenByMe).ShouldBe((5_000m, false));
            item.Phone.ShouldNotBeNull().ShouldContain("******");

            await RemindedOnceAnHourAsync(admin, facilityId, first.Id);

            // One is held back, with the reason; the other goes. Sent again, it is refused and nothing goes twice.
            (await StatusAsync(admin, HttpMethod.Post, $"{Messages}/{second.Id}/hold", new HoldAdvanceMessageRequest(" "))).ShouldBe(HttpStatusCode.BadRequest);
            await admin.PostAsync($"{Messages}/{second.Id}/hold", new HoldAdvanceMessageRequest("Amount to be confirmed with the cashier"));
            var sent = await admin.PostAsync<AdvanceMessagesSent>($"{Messages}/send", new SendAdvanceMessagesRequest([first.Id]));
            (sent.Sent, sent.NotSent.Count).ShouldBe((1, 0));
            (await SentAsync(patientId)).ShouldBe((3, 2));
            var again = await admin.PostAsync<AdvanceMessagesSent>($"{Messages}/send", new SendAdvanceMessagesRequest([first.Id]));
            again.Sent.ShouldBe(0);
            again.NotSent.ShouldHaveSingleItem().Reason.ShouldContain("already sent");
            (await SentAsync(patientId)).ShouldBe((3, 2));

            var held = (await admin.GetAsync<IpAdvanceMessageList>($"{Messages}?status=Held&pageSize=200")).Items.Single(m => m.Advance.Id == second.Id);
            held.HeldReason.ShouldBe("Amount to be confirmed with the cashier");
            held.DecidedByName.ShouldNotBeNullOrEmpty();

            // Once confirmed, the one held back can go too.
            (await admin.PostAsync<AdvanceMessagesSent>($"{Messages}/send", new SendAdvanceMessagesRequest([second.Id]))).Sent.ShouldBe(1);
            (await SentAsync(patientId)).ShouldBe((3, 3));
            (await ListedAsync(billing, second.Id)).Message.ShouldBe(AdvanceMessageStatus.Sent);
        }
        finally
        {
            await SwitchOffAsync(facilityId);
        }
    }

    private async Task RemindedOnceAnHourAsync(ApiClient admin, Guid facilityId, Guid receiptId)
    {
        (await StatusAsync(admin, HttpMethod.Put, $"{Messages}/interval", new AdvanceMessageIntervalRequest(7, null))).ShouldBe(HttpStatusCode.BadRequest);
        var asRead = (await admin.GetAsync<IpAdvanceMessageList>(Messages)).IntervalVersion;
        await admin.PutAsync($"{Messages}/interval", new AdvanceMessageIntervalRequest(120, asRead));
        var changed = await admin.GetAsync<IpAdvanceMessageList>(Messages);
        changed.EveryMinutes.ShouldBe(120);
        (await StatusAsync(admin, HttpMethod.Put, $"{Messages}/interval", new AdvanceMessageIntervalRequest(30, asRead))).ShouldBe(HttpStatusCode.Conflict);
        await admin.PutAsync($"{Messages}/interval", new AdvanceMessageIntervalRequest(60, changed.IntervalVersion));

        // As if it had waited for over an hour. Asked again (a second server, a restart), the job queues nothing more.
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await db.Set<AdvanceMessage>().Where(m => m.ReceiptId == receiptId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, DateTimeOffset.UtcNow.AddMinutes(-61)), Ct);
        var job = server.Services.GetServices<IHostedService>().OfType<AdvanceMessageReminderJob>().Single();
        await job.QueueAsync(DateTimeOffset.UtcNow, Ct);
        (await job.QueueAsync(DateTimeOffset.UtcNow, Ct)).ShouldBe(0);
        (await db.Set<OutboxMessage>().CountAsync(m => m.Type == AdvanceMessageReminderHandler.MessageType && m.FacilityId == facilityId, Ct)).ShouldBe(1);
        (await scope.ServiceProvider.GetRequiredService<AdvanceMessageService>().RemindAsync(facilityId, Ct)).ShouldBeGreaterThanOrEqualTo(2);
        (await admin.GetAsync<JsonElement>("/api/v1/notifications?pageSize=100")).GetProperty("items").EnumerateArray()
            .ShouldContain(n => n.GetProperty("link").GetString() == "/billing/advances?view=whatsapp");
    }

    /// <summary>The hospital switches the WhatsApp receipt on, as an administrator does in Notification templates.</summary>
    private async Task<Guid> SwitchOnAsync(Guid receiptId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var facilityId = await db.Set<Receipt>().IgnoreQueryFilters().Where(r => r.Id == receiptId).Select(r => r.FacilityId).SingleAsync(Ct);
        db.Add(new NotificationTemplate
        {
            FacilityId = facilityId,
            Key = AdvanceMessageService.Template,
            Channel = NotificationChannel.WhatsApp,
            Body = "Dear {{name}}, we have received Rs.{{amount}} for {{billNumber}} (receipt {{receiptNumber}}).",
        });
        await db.SaveChangesAsync(Ct);
        return facilityId;
    }

    private async Task SwitchOffAsync(Guid facilityId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<NotificationTemplate>().IgnoreQueryFilters()
            .Where(t => t.FacilityId == facilityId && t.Key == AdvanceMessageService.Template && t.Channel == NotificationChannel.WhatsApp)
            .ExecuteDeleteAsync(CancellationToken.None);
    }

    private static async Task<ReceiptDto> AdvanceAsync(ApiClient billing, Guid accountId, decimal amount) =>
        await billing.PostAsync<ReceiptDto>($"/api/v1/billing/ip-accounts/{accountId}/deposits",
            new CollectDepositRequest([new PaymentLineInput(PaymentMode.Cash, amount, null, null, null, null, null, null)], null));

    private async Task<IpAdvanceListItem> ListedAsync(ApiClient billing, Guid receiptId) =>
        (await billing.GetAsync<IpAdvanceList>($"/api/v1/billing/ip-advances?from={server.Today:yyyy-MM-dd}&to={server.Today:yyyy-MM-dd}&pageSize=200"))
            .Items.Single(a => a.Id == receiptId);

    /// <summary>
    /// How many receipt messages were queued for the patient on each channel. The first advance's WhatsApp message is one of
    /// them: queued while the message is not in use, it is skipped when it is due to go out.
    /// </summary>
    private async Task<(int Sms, int WhatsApp)> SentAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var channels = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<NotificationLog>().AsNoTracking()
            .Where(l => l.PatientId == patientId && l.TemplateKey == AdvanceMessageService.Template)
            .Select(l => l.Channel).ToListAsync(Ct);
        return (channels.Count(c => c == NotificationChannel.Sms), channels.Count(c => c == NotificationChannel.WhatsApp));
    }

    private async Task<(Guid PatientId, Guid AccountId)> AdmittedAsync(ApiClient frontOffice, ApiClient doctor, ApiClient billing)
    {
        var surname = new string([.. Enumerable.Range(0, 8).Select(_ => (char)('a' + Random.Shared.Next(26)))]);
        var patient = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mrs.", FirstName: TestPatients.FirstName("Meena"), MiddleName: null, LastName: char.ToUpperInvariant(surname[0]) + surname[1..], Gender: Gender.Female,
            DateOfBirth: new DateOnly(1960, 1, 1).AddDays(Random.Shared.Next(365 * 10)), AgeYears: null, AgeMonths: null,
            Phone: string.Concat("9", string.Concat(Enumerable.Range(0, 9).Select(_ => Random.Shared.Next(10)))), AlternatePhone: null, Email: null, Address: null,
            BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null, AbhaNumber: null,
            AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false));
        var consultantId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var ward = (await frontOffice.GetAsync<List<WardDto>>("/api/v1/inpatient/wards")).Single(w => w.Code == "GWF");
        var bed = await TestBeds.AddAsync(server, ward.Id);
        var admission = await frontOffice.PostAsync<AdmissionCreated>("/api/v1/inpatient/admissions", new AdmitPatientRequest(
            PatientId: patient.Id, BedId: bed.BedId, Type: AdmissionType.Elective, Source: AdmissionSource.OutPatient, SourceVisitId: null,
            DepartmentId: null, AdmittingPractitionerId: consultantId, ConsultantPractitionerId: consultantId,
            ProvisionalDiagnosis: "Gallstones", ReferredBy: null, PayerType: PayerType.Self, PayerId: null, PolicyNumber: null,
            IsMlc: false, MlcNumber: null, ExpectedDischargeDate: null, AttendantName: null, AttendantRelation: null, AttendantPhone: null,
            AdmittedAt: null, Notes: null));
        var account = await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/by-admission/{admission.Id}");
        return (patient.Id, account.Id);
    }

    private static async Task<HttpStatusCode> StatusAsync(ApiClient client, HttpMethod method, string path, object? body = null)
    {
        using var response = await client.SendRawAsync(method, path, body);
        return response.StatusCode;
    }
}
