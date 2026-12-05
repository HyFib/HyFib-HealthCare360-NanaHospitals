using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Privacy.Domain;
using HyFib.HealthCare360.Modules.Privacy.Services;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Records that a merge of two patient records left on the merged-away UHID go to the record kept (review of 4 December 2026,
/// found by the coverage test PatientMergeCoverageTests): the patient's data protection nominee, and a front desk enquiry.
/// A patient has one nominee: when the record kept has its own, it stands, and the audit says the duplicate's was left.
/// </summary>
public sealed class PatientMergeGapTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_duplicates_nominee_and_enquiry_move_to_the_record_kept()
    {
        var (duplicateId, keptId) = await TwoRecordsAsync();
        var nominee = await AddNomineeAsync(duplicateId, "Lakshmi Raman");
        var enquiry = await AddEnquiryAsync(duplicateId);

        await MergeAsync(duplicateId, keptId);

        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        (await db.Set<Nominee>().IgnoreQueryFilters().SingleAsync(n => n.Id == nominee, Ct)).PatientId.ShouldBe(keptId);
        (await db.Set<Enquiry>().IgnoreQueryFilters().SingleAsync(e => e.Id == enquiry, Ct)).PatientId.ShouldBe(keptId);
    }

    [Fact]
    public async Task The_kept_records_nominee_stands_and_the_audit_says_the_duplicates_was_left()
    {
        var (duplicateId, keptId) = await TwoRecordsAsync();
        var theirs = await AddNomineeAsync(duplicateId, "Lakshmi Raman");
        var ours = await AddNomineeAsync(keptId, "Suresh Raman");

        await MergeAsync(duplicateId, keptId);

        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        (await db.Set<Nominee>().IgnoreQueryFilters().SingleAsync(n => n.Id == ours, Ct)).PatientId.ShouldBe(keptId);
        (await db.Set<Nominee>().IgnoreQueryFilters().SingleAsync(n => n.Id == theirs, Ct)).PatientId.ShouldBe(duplicateId);
        var moved = await db.Set<AuditEvent>().AsNoTracking()
            .SingleAsync(a => a.Action == PrivacyPatientsMergedHandler.RecordsMovedAction && a.PatientId == keptId, Ct);
        moved.Severity.ShouldBe(AuditSeverity.Warning);
        moved.Summary.ShouldNotBeNull().ShouldContain("nominee was left");
    }

    private async Task<(Guid Duplicate, Guid Kept)> TwoRecordsAsync()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var kept = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var duplicate = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        return (duplicate.Id, kept.Id);
    }

    private async Task MergeAsync(Guid duplicateId, Guid keptId) =>
        await MakerChecker.MergeAsync(await server.SignInAsync(Users.MrdOfficer), await server.SignInAsync(Users.MrdVerifier), duplicateId, keptId,
            "Registered twice at the front desk");

    private async Task<Guid> AddNomineeAsync(Guid patientId, string name)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var nominee = new Nominee { PatientId = patientId, Name = name, Relationship = "Daughter", RecordedVia = DataRequestChannel.FrontDesk };
        db.Add(nominee);
        await db.SaveChangesAsync(Ct);
        return nominee.Id;
    }

    private async Task<Guid> AddEnquiryAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var facilityId = await db.Set<Facility>().IgnoreQueryFilters().OrderBy(f => f.CreatedAt).Select(f => f.Id).FirstAsync(Ct);
        var enquiry = new Enquiry { FacilityId = facilityId, Name = "Walk-in", Details = "Asked about the cardiology OPD timings", PatientId = patientId };
        db.Add(enquiry);
        await db.SaveChangesAsync(Ct);
        return enquiry.Id;
    }
}
