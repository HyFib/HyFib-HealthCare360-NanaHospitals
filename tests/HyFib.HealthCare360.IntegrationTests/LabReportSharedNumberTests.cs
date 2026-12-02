using HyFib.HealthCare360.Modules.Diagnostics.Features.LabOrders;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabReports;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Modules.Diagnostics.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// DX-2: a released reactive HIV result puts the record in the HIV category in the same save that queues the "report
/// ready" message. The message was decided on the record as saved before, with no category, and went to the number the
/// patient shares with family, by SMS and by WhatsApp, with the report's PDF where the WhatsApp template has a document
/// header. The record is now read as the save holds it: on a shared number, no SMS or WhatsApp goes, on release or on an
/// amendment to reactive.
/// </summary>
public sealed class LabReportSharedNumberTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_first_reactive_hiv_report_is_not_sent_to_a_number_another_patient_shares()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var phone = NewMobile();
        var mother = await RegisterAsync(frontOffice, "Lakshmi", phone);
        var son = await RegisterAsync(frontOffice, "Arun", phone);

        // A verified number carries the report's PDF, and the WhatsApp template sends it in its document header.
        await server.VerifyPatientPhonesAsync(phone);
        await using (await DocumentHeaderAsync())
        {
            await ReleasedAsync(son, "LAB-HBSAG", "Non-reactive");
            (await MessagesAsync(son, ReportDelivery.ReportReadyTemplate)).ShouldBe([NotificationChannel.Sms, NotificationChannel.WhatsApp], ignoreOrder: true,
                "an ordinary report goes to the number as before");

            await ReleasedAsync(mother, "LAB-HIV", "Reactive");

            (await CategoriesAsync(admin, mother)).ShouldBe([SensitiveCategory.Hiv]);
            (await MessagesAsync(mother, ReportDelivery.ReportReadyTemplate)).ShouldBeEmpty(
                "the record went into the HIV category with this release and her number is her son's too: neither SMS nor WhatsApp, with or without the PDF");
        }
    }

    [Fact]
    public async Task A_report_amended_to_reactive_is_not_sent_to_a_number_another_patient_shares()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.Admin);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var phone = NewMobile();
        var wife = await RegisterAsync(frontOffice, "Selvi", phone);
        await RegisterAsync(frontOffice, "Murugan", phone);
        await server.VerifyPatientPhonesAsync(phone);
        await using (await DocumentHeaderAsync())
        {
            var screened = await ReleasedAsync(wife, "LAB-HIV", "Non-reactive");
            (await MessagesAsync(wife, ReportDelivery.ReportReadyTemplate)).ShouldBe([NotificationChannel.Sms, NotificationChannel.WhatsApp], ignoreOrder: true,
                "a non-reactive screen changes nothing");

            await pathologist.PostAsync($"/api/v1/lab/reports/{screened.ReportId}/amend", new AmendReportRequest(
                "Transcription error: the analyser printout reads reactive", [new AmendmentChange(screened.ResultId, "Reactive", null, null, null)], null));

            (await CategoriesAsync(admin, wife)).ShouldBe([SensitiveCategory.Hiv]);
            (await MessagesAsync(wife, ReportDelivery.ReportAmendedTemplate)).ShouldBeEmpty(
                "the correction put the record in the HIV category, and her number is her husband's too");
        }
    }

    /// <summary>A test of the patient, drawn on their consent, entered as <paramref name="answer"/>, verified and released at once.</summary>
    private async Task<(Guid ReportId, Guid ResultId)> ReleasedAsync(Guid patientId, string testCode, string answer)
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var tube = await LabVerificationTests.ReceivedSampleAsync(server, testCode, patientId, consented: true);
        var lines = await LabVerificationTests.EnterAsync(lab, tube, new Dictionary<string, string> { [testCode] = answer });
        var released = await pathologist.PostAsync<VerificationOutcome>("/api/v1/lab/results/verify", new VerifyResultsRequest(lines.AsSeen(), null, null, Release: true));
        released.ReleasedItemIds.ShouldHaveSingleItem();
        var sheet = await lab.GetAsync<ResultSheet>($"/api/v1/lab/samples/{tube.Id}/results");
        var order = await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{sheet.LabOrderId}");
        return (order.ReportId.ShouldNotBeNull(), lines[0].ResultId);
    }

    /// <summary>The "report ready" and "report amended" WhatsApp templates send the report in a document header; disposing restores them.</summary>
    private async Task<IAsyncDisposable> DocumentHeaderAsync()
    {
        string[] keys = [ReportDelivery.ReportReadyTemplate, ReportDelivery.ReportAmendedTemplate];
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var before = await db.Set<NotificationTemplate>().AsNoTracking()
            .Where(t => keys.Contains(t.Key) && t.Channel == NotificationChannel.WhatsApp)
            .Select(t => new { t.Id, t.WhatsAppDocumentHeader })
            .ToListAsync(Ct);
        before.ShouldNotBeEmpty();
        await db.Set<NotificationTemplate>().Where(t => keys.Contains(t.Key) && t.Channel == NotificationChannel.WhatsApp)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.WhatsAppDocumentHeader, true), Ct);
        return new Restore(async () =>
        {
            await using var restoring = server.Services.CreateAsyncScope();
            var templates = restoring.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<NotificationTemplate>();
            foreach (var template in before)
            {
                await templates.Where(t => t.Id == template.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.WhatsAppDocumentHeader, template.WhatsAppDocumentHeader), Ct);
            }
        });
    }

    private static async Task<Guid> RegisterAsync(ApiClient frontOffice, string firstName, string phone) =>
        (await TestPatients.RegisterAsync(frontOffice, new RegisterPatientRequest(
            Title: null, FirstName: firstName, MiddleName: null, LastName: "Family" + Letters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1960, 1, 1).AddDays(Random.Shared.Next(15000)), AgeYears: null, AgeMonths: null,
            Phone: phone, AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: true, NotDuplicateReason: TestPatients.NotDuplicateReason))).Id;

    private static async Task<IReadOnlyList<SensitiveCategory>> CategoriesAsync(ApiClient admin, Guid patientId) =>
        (await admin.GetAsync<SensitiveCategoriesDto>($"/api/v1/patients/{patientId}/sensitive-categories")).Categories;

    /// <summary>The channel of each message of a template queued for the patient.</summary>
    private async Task<List<NotificationChannel>> MessagesAsync(Guid patientId, string template)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<NotificationLog>().AsNoTracking()
            .Where(l => l.PatientId == patientId && l.TemplateKey == template)
            .Select(l => l.Channel)
            .ToListAsync(Ct);
    }

    private static string NewMobile() => "9" + Digits(9);

    private static string Digits(int length) => new([.. Enumerable.Range(0, length).Select(_ => (char)('0' + Random.Shared.Next(10)))]);

    private static string Letters(int length) => new([.. Enumerable.Range(0, length).Select(_ => (char)('a' + Random.Shared.Next(26)))]);

    private sealed class Restore(Func<Task> restore) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await restore();
    }
}
