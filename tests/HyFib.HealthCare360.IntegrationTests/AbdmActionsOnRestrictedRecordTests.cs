using HyFib.HealthCare360.Modules.Interop.Domain;
using HyFib.HealthCare360.Modules.Interop.Services;
using HyFib.HealthCare360.Modules.Patients;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Features;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A profile shared at the desk (scan and share) is the patient's own, pushed from their ABHA app, and is not the record. But
/// the share shows the patient on record it matched, by name and UHID: a restricted (VIP) patient shows there as initials to a
/// user who may not open the record, and the UHID stays; a break-the-glass grant, or the restricted-read permission, shows the
/// name. The front office, which registers patients from shares, may not open a restricted record. A share showed the name in
/// full when the restricted-record check reached main (PatientAccessGuardTests, the baseline).
/// </summary>
[Collection(FeatureSwitchCollection.Name)]
public sealed class AbdmActionsOnRestrictedRecordTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_share_matched_to_a_restricted_patient_names_them_by_initials_until_the_glass_is_broken_and_by_name_to_one_who_may_open_the_record()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        (await admin.SetFeatureAsync(FeatureKeys.Abdm, new SetFeatureRequest(true))).Enabled.ShouldBeTrue();
        try
        {
            var patient = await LabVerificationTests.RegisterPatientAsync(server);
            var share = await ShareAsync(patient.Id);
            await RestrictedRecords.MakeVipAsync(server, patient.Id);
            var fullName = await RestrictedRecords.FullNameAsync(server, patient.Id);

            async Task<(string? Detail, string? Queue)> NamesAsync(ApiClient user)
            {
                var detail = await user.GetAsync<AbdmShareDetail>($"/api/v1/abdm/shares/{share.Id}");
                var row = (await user.GetAsync<List<AbdmShareRow>>("/api/v1/abdm/shares")).Single(r => r.Id == share.Id);
                detail.Patient.ShouldNotBeNull().Uhid.ShouldBe(patient.Uhid);
                row.Patient.ShouldNotBeNull().Uhid.ShouldBe(patient.Uhid);
                return (detail.Patient.FullName, row.Patient.FullName);
            }

            var desk = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "abdm shares", PatientsPermissions.Register, PatientsPermissions.ContactRead);
            (await NamesAsync(desk)).ShouldBe((PatientNames.Restricted(fullName), PatientNames.Restricted(fullName)));

            await RestrictedRecordActors.BreakGlassAsync(desk, patient.Id);
            (await NamesAsync(desk)).ShouldBe((fullName, fullName));

            var mayOpen = await RestrictedRecordActors.WhoMayOpenAsync(server, "abdm shares", PatientsPermissions.Register, PatientsPermissions.ContactRead);
            (await NamesAsync(mayOpen)).ShouldBe((fullName, fullName));
        }
        finally
        {
            await admin.SetFeatureAsync(FeatureKeys.Abdm, new SetFeatureRequest(false));
        }
    }

    /// <summary>A waiting share of today's queue, matched to the patient as the gateway's share is (by ABHA address).</summary>
    private async Task<AbdmShareRow> ShareAsync(Guid patientId)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var now = DateTimeOffset.UtcNow;
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var share = new AbdmProfileShare
        {
            HipId = "IT-HIP-" + suffix,
            Context = "REG-1",
            TokenDate = DateOnly.FromDateTime(now.AddHours(5.5).DateTime),
            TokenNumber = 1,
            AbhaAddress = $"vip.{suffix}@sbx",
            Name = "Shared Profile",
            SharedAt = now,
            ExpiresAt = now.AddHours(1),
            Status = AbdmShareStatus.Waiting,
            PatientId = patientId,
            MatchedBy = "ABHA_ADDRESS",
        };
        db.Add(share);
        await db.SaveChangesAsync(Ct);
        return new AbdmShareRow(share.Id, 1, share.Context, share.Name, null, null, share.AbhaAddress, null, null, share.Status, share.SharedAt, share.ExpiresAt, null, share.MatchedBy);
    }
}
