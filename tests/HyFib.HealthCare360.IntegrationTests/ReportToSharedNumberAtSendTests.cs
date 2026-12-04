using HyFib.HealthCare360.Modules.Diagnostics.Features.LabOrders;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Modules.Diagnostics.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A protected record's news is kept from a number another patient also has as the message goes, not only as it is queued
/// (review of 2 December 2026, DX-2). A blood sugar is released on an accession and its report-ready message waits (here,
/// held, as after a restore, or for the internet); an HIV result on the same accession is then released reactive, which
/// puts the record in the HIV category. The report's PDF is made only as the message goes, with every result released by
/// then, so the first message would carry the HIV result to the family's phone. Neither message goes to the number.
/// </summary>
public sealed class ReportToSharedNumberAtSendTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_report_queued_before_a_reactive_hiv_result_on_its_accession_does_not_go_to_a_shared_number()
    {
        var lab = await server.SignInAsync(Users.Lab);
        var pathologist = await server.SignInAsync(Users.Pathologist);
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var phone = "9" + Random.Shared.Next(100_000_000, 999_999_999);
        var patient = await RegisterAsync(frontOffice, "Meena", phone);
        await RegisterAsync(frontOffice, "Selvam", phone);
        await server.VerifyPatientPhonesAsync(phone);
        var tubes = await LabVerificationTests.ReceivedSamplesAsync(server, ["LAB-FBS", "LAB-HIV"], patient, consented: true);
        var sugar = tubes.Single(t => t.Tests.Any(test => test.Contains("Glucose", StringComparison.OrdinalIgnoreCase)));
        var hiv = tubes.Single(t => t != sugar);

        // Held: every message queued from now until the test ends waits, as after a restore.
        await SetHoldAsync(new OutboxHold("IT report test", DateTimeOffset.UtcNow.AddHours(1), null));
        try
        {
            await ReleaseAsync(lab, pathologist, sugar, "LAB-FBS", "92");
            (await MessagesAsync(patient)).ShouldContain(m => m.TemplateKey == ReportDelivery.ReportReadyTemplate && m.Status == NotificationStatus.Queued,
                "the blood sugar's report-ready message waits, the record not yet in a protected category");

            await ReleaseAsync(lab, pathologist, hiv, "LAB-HIV", "Reactive");
            var doctor = await server.SignInAsync(Users.Doctor);
            (await doctor.GetAsync<SensitiveCategoriesDto>($"/api/v1/patients/{patient}/sensitive-categories")).Categories.ShouldBe([SensitiveCategory.Hiv]);
        }
        finally
        {
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().RemoveAsync(OutboxHold.SettingKey, null, CancellationToken.None);
        }

        // The outbox sends what waited: nothing goes to the shared number.
        var deadline = DateTime.UtcNow.AddSeconds(90);
        List<NotificationLog> messages;
        while ((messages = await MessagesAsync(patient)).Any(m => m.Status == NotificationStatus.Queued))
        {
            DateTime.UtcNow.ShouldBeLessThan(deadline, "the outbox takes the messages once they are no longer held");
            await Task.Delay(250, Ct);
        }

        messages.Count.ShouldBeGreaterThanOrEqualTo(2, "the blood sugar's report, by SMS and by WhatsApp");
        messages.ShouldAllBe(m => m.Status == NotificationStatus.Suppressed && m.Error == PatientNumberChecks.WithheldReason,
            "the record is in the HIV category and another patient has the number: the report is given in person");
    }

    /// <summary>The technician enters the tube's result, and the pathologist verifies and releases it.</summary>
    private static async Task ReleaseAsync(ApiClient lab, ApiClient pathologist, CreatedSample tube, string test, string value)
    {
        var lines = await LabVerificationTests.EnterAsync(lab, tube, new Dictionary<string, string> { [test] = value });
        var released = await pathologist.PostAsync<VerificationOutcome>("/api/v1/lab/results/verify", new VerifyResultsRequest(lines.AsSeen(), null, null, Release: true));
        released.ReleasedItemIds.ShouldHaveSingleItem();
    }

    /// <summary>
    /// The patient's report messages by SMS and WhatsApp, as the notification log has them. (A critical result also goes to
    /// the doctor's phone, with the patient's id: that one goes.)
    /// </summary>
    private async Task<List<NotificationLog>> MessagesAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<NotificationLog>().AsNoTracking()
            .Where(l => l.PatientId == patientId && (l.Channel == NotificationChannel.Sms || l.Channel == NotificationChannel.WhatsApp)
                        && (l.TemplateKey == ReportDelivery.ReportReadyTemplate || l.TemplateKey == ReportDelivery.ReportAmendedTemplate))
            .ToListAsync(Ct);
    }

    private async Task SetHoldAsync(OutboxHold hold)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ISettingsService>().SetAsync(OutboxHold.SettingKey, hold, cancellationToken: Ct);
    }

    private static async Task<Guid> RegisterAsync(ApiClient frontOffice, string firstName, string phone) =>
        (await TestPatients.RegisterAsync(frontOffice, new RegisterPatientRequest(
            Title: null, FirstName: firstName, MiddleName: null, LastName: TestPatients.FirstName("Family"), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1960, 1, 1).AddDays(Random.Shared.Next(18000)), AgeYears: null, AgeMonths: null,
            Phone: phone, AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: true, NotDuplicateReason: TestPatients.NotDuplicateReason))).Id;
}
