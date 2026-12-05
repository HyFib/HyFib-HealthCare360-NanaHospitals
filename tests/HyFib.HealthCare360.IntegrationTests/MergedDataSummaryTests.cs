using HyFib.HealthCare360.Modules.Patients.Features.FrontOffice;
using HyFib.HealthCare360.Modules.Privacy.Services;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A merge keeps some of a duplicate's records under it as they were made (each module's merge map): its WhatsApp opt-in, the
/// messages sent to it, its audit trail. The patient's DPDP data summary of the record kept counts them with its own, as it
/// counts the tests and scans Diagnostics keeps (DiagnosticsMergeTests). Before, it counted only the Diagnostics tables
/// across the merge, so the record kept's summary left the rest out.
/// </summary>
public sealed class MergedDataSummaryTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_record_kept_counts_the_whatsapp_opt_in_its_merged_duplicate_keeps()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var (kept, phone) = await FrontOfficeTestKit.RegisterAsync(frontOffice, TestPatients.FirstName("Kept"));
        var (duplicate, _) = await FrontOfficeTestKit.RegisterAsync(frontOffice, TestPatients.FirstName("Twice"));

        // The patient agreed to WhatsApp messages at the desk under the duplicate UHID.
        await frontOffice.PostAsync<WhatsAppConsentDto>($"/api/v1/patients/{duplicate.Id}/whatsapp/opt-in");
        await MakerChecker.MergeAsync(await server.SignInAsync(Users.MrdOfficer), await server.SignInAsync(Users.MrdVerifier), duplicate.Id, kept.Id,
            "Registered twice at the desk");

        // The merge keeps the opt-in under the duplicate, as it was given.
        (await OptInsAsync(duplicate.Id), await OptInsAsync(kept.Id)).ShouldBe((1, 0));

        // The record kept's summary counts it with the patient's own.
        var portal = await server.SignInToPortalAsync(phone);
        var summary = await portal.GetAsync<DataSummary>($"/api/v1/portal/privacy/summary?patientId={kept.Id}");
        summary.Categories.SelectMany(c => c.Items).Where(i => i.Key == "platform.whatsapp_opt_ins").Sum(i => i.Count).ShouldBe(1);
    }

    private async Task<int> OptInsAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<WhatsAppOptIn>().IgnoreQueryFilters()
            .CountAsync(o => o.PatientId == patientId, Ct);
    }
}
