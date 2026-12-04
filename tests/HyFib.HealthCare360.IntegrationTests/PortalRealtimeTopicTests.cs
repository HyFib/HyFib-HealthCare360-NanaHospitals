using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Realtime;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static HyFib.HealthCare360.IntegrationTests.FrontOfficeTestKit;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A portal account follows a patient's realtime topic (<c>patient:{id}</c>, which says when the patient's vitals or
/// alerts change) only for a record the portal shows it, by the rules of every portal request (PortalPatientScope, ID-6):
/// its own number once verified, and a family link in force, whose family member's number was proved (FO-1). The
/// account's patient claim is not enough: a crafted client, on the staff app's address where the events hub is served,
/// asks for a topic the portal would never show it, and is refused.
/// </summary>
public sealed class PortalRealtimeTopicTests(HospitalServer server)
{
    private const string HubPath = "/hubs/events";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_portal_account_follows_the_patients_the_portal_shows_it_and_no_others()
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var (mother, _) = await RegisterAsync(desk, "Vasantha");
        var (stranger, _) = await RegisterAsync(desk, "Rajalakshmi");
        var (aunt, _) = await RegisterAsync(desk, "Kamala");
        var sonPhone = NewMobile();
        await FamilyDeskLinks.LinkAsync(server, desk, mother.Id, new LinkFamilyMemberRequest(sonPhone, FamilyRelation.Parent, "Patient", true));
        await AddUnprovedLinkAsync(aunt.Id, sonPhone);

        var son = server.OnStaffAddress(await server.SignInToPortalAsync(sonPhone));
        await using var hub = await LongPollingHub.ConnectAsync(son, HubPath);

        (await SubscribeAsync(hub, mother.Id)).ShouldBeNull("the family link is in force: the portal shows the son his mother");
        (await SubscribeAsync(hub, stranger.Id)).ShouldNotBeNull().ShouldContain("Subscription not allowed");
        (await SubscribeAsync(hub, aunt.Id)).ShouldNotBeNull("a link whose number was never proved shows nothing")
            .ShouldContain("Subscription not allowed");
    }

    [Fact]
    public async Task A_number_its_patient_has_left_follows_nothing_of_theirs_whatever_its_patient_claim()
    {
        var desk = await server.SignInAsync(Users.FrontOffice);
        var (patient, oldPhone) = await RegisterAsync(desk, "Meenakshi");

        // Signed in with the patient's verified number, the account is the patient's (its patient claim) and follows them.
        var before = server.OnStaffAddress(await server.SignInToPortalAsync(oldPhone));
        await using (var hub = await LongPollingHub.ConnectAsync(before, HubPath))
        {
            (await SubscribeAsync(hub, patient.Id)).ShouldBeNull();
        }

        // The patient moves to a new number, and the telco gives the old one to someone else, whose sign-in is the same
        // portal account, with the same patient claim. The portal shows that number nothing of the patient's now.
        var newPhone = Phone.Normalize(NewMobile())!;
        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Patient>().Where(p => p.Id == patient.Id)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(p => p.Phone, newPhone)
                    .SetProperty(p => p.PhoneVerifiedNumber, newPhone)
                    .SetProperty(p => p.PhoneVerifiedAt, DateTimeOffset.UtcNow), Ct);
        }

        var stranger = server.OnStaffAddress(await server.SignInToPortalAsync(oldPhone, numberVerified: false));
        await using (var hub = await LongPollingHub.ConnectAsync(stranger, HubPath))
        {
            (await SubscribeAsync(hub, patient.Id)).ShouldNotBeNull("the old number's holder is not the patient").ShouldContain("Subscription not allowed");
        }
    }

    private static Task<string?> SubscribeAsync(LongPollingHub hub, Guid patientId) =>
        hub.InvokeAsync(nameof(EventsHub.Subscribe), Topics.Patient(patientId));

    /// <summary>A link the desk made before the second code was asked for: not ended, but its number never proved.</summary>
    private async Task AddUnprovedLinkAsync(Guid patientId, string accountPhone)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        db.Add(new PortalFamilyLink
        {
            AccountPhone = Phone.Normalize(accountPhone)!,
            PatientId = patientId,
            Relation = FamilyRelation.Sibling,
            Source = FamilyLinkSource.FrontDesk,
            LinkedAt = DateTimeOffset.UtcNow.AddDays(-30),
            ConsentGivenBy = "the patient",
        });
        await db.SaveChangesAsync(Ct);
    }
}
