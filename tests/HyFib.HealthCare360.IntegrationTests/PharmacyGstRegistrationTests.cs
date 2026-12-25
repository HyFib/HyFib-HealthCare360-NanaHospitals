using System.Net;
using HyFib.HealthCare360.Modules.Pharmacy.Features.GstRegistration;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// What the GST registration screen of the Pharmacy menu does, over the real API: the hospital administrator plans the
/// pharmacy's registration for a later day, reads it back with its version, and cancels it before that day by saving it
/// empty; the pharmacist reads it and cannot set it. It is never in force here, so nothing of the other tests changes.
/// </summary>
public sealed class PharmacyGstRegistrationTests(HospitalServer server)
{
    private const string Path = "/api/v1/pharmacy/gst-registration";
    private static readonly DateOnly Later = new(2099, 4, 1);

    [Fact]
    public async Task The_administrator_plans_the_pharmacys_registration_and_cancels_it_before_its_day()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var facility = (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId ?? throw new InvalidOperationException("No facility.");
        var own = await SetHospitalGstinAsync(facility, "33AAACN1234F1Z4");
        try
        {
            var before = await admin.GetAsync<PharmacyGstRegistrationDto>(Path);
            (before.Registration.Gstin, before.InForce).ShouldBe((null, false), "nothing is made up");

            var planned = new PharmacyGstRegistration("33aabcp5678g1zb", "Test Pharmacy", null, Later);
            using (var notTheirs = await pharmacist.SendRawAsync(HttpMethod.Put, Path, planned))
            {
                notTheirs.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            }

            await admin.PutAsync(Path, planned with { Version = before.Registration.Version });
            var saved = await pharmacist.GetAsync<PharmacyGstRegistrationDto>(Path);
            (saved.Registration.Gstin, saved.Registration.LegalName, saved.Registration.EffectiveFrom, saved.InForce)
                .ShouldBe(("33AABCP5678G1ZB", "Test Pharmacy", Later, false));

            await admin.PutAsync(Path, new PharmacyGstRegistration(null, null, null, null) { Version = saved.Registration.Version });
            (await admin.GetAsync<PharmacyGstRegistrationDto>(Path)).Registration.Gstin.ShouldBeNull();
        }
        finally
        {
            await using var scope = server.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ISettingsService>().RemoveAsync(PharmacyGstRegistrations.SettingKey, facility, CancellationToken.None);
            await SetHospitalGstinAsync(facility, own);
        }
    }

    /// <summary>Sets the hospital's own GSTIN, which the pharmacy's is checked against, and returns the one it had.</summary>
    private async Task<string?> SetHospitalGstinAsync(Guid facilityId, string? gstin)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var facilities = db.Set<Facility>().Where(f => f.Id == facilityId);
        var had = await facilities.Select(f => f.Gstin).SingleAsync(TestContext.Current.CancellationToken);
        await facilities.ExecuteUpdateAsync(set => set.SetProperty(f => f.Gstin, gstin), CancellationToken.None);
        return had;
    }
}
