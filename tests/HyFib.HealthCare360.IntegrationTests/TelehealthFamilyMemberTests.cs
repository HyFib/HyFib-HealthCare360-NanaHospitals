using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.FrontOffice;
using HyFib.HealthCare360.Modules.VirtualCare.Domain;
using HyFib.HealthCare360.Modules.VirtualCare.Features.Telehealth;
using HyFib.HealthCare360.Modules.VirtualCare.Hubs;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A son whose portal account reaches his mother's record through a family link, from a mobile number of his own, opens
/// her video consultation from the portal (review IV-9). He is not the patient: he joins as a guest under his own account's
/// name, never hers, waits for the doctor as anyone the link reaches does, and the doctor can remove him from the call.
/// The mother, signed in from her own number, joins as the patient.
/// </summary>
public sealed class TelehealthFamilyMemberTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_family_member_on_a_number_of_their_own_joins_as_a_guest_by_their_own_name_and_can_be_removed()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var registration = AbdmExportTests.Registration(AbdmExportTests.NewAbha(), null);
        var mother = await TestPatients.RegisterAsync(frontOffice, registration);
        var sonPhone = "9" + string.Concat(Enumerable.Range(0, 9).Select(_ => (char)('0' + Random.Shared.Next(10))));
        await LinkAsync(sonPhone, mother.Id);
        var sessionId = await VideoConsultationNowAsync(frontOffice, doctor, mother.Id);
        var motherName = await FullNameAsync(mother.Id);

        await using var doctorHub = await LongPollingHub.ConnectAsync(doctor, TelehealthHub.Path);
        (await doctorHub.InvokeAsync("JoinAsClinician", sessionId)).ShouldBeNull();

        // The son, from his own number: a guest, by his own account's name, waiting for the doctor.
        var son = await server.SignInToPortalAsync(sonPhone);
        await using var sonsCall = await LongPollingHub.ConnectAsync(son, TelehealthHub.Path);
        var joined = await sonsCall.InvokeForResultAsync("JoinAsPatient", sessionId);
        joined.GetProperty("role").GetString().ShouldBe(nameof(TelehealthRole.Guest));
        joined.GetProperty("admitted").GetBoolean().ShouldBeFalse("he waits for the doctor like anyone the link reaches");
        var seat = joined.GetProperty("participantId").GetGuid();
        var waiting = (await doctorHub.InvokeForResultAsync("Refresh", sessionId)).GetProperty("waiting").EnumerateArray()
            .Single(w => w.GetProperty("participantId").GetGuid() == seat);
        var shownAs = waiting.GetProperty("displayName").GetString()!;
        shownAs.ShouldNotBe(motherName, "the doctor must not take him for the patient");
        shownAs.ShouldNotContain(motherName);
        shownAs.ShouldEndWith("(family member)");

        // Admitted by mistake, he is removed from the call: his screen is told, and he does not come back by himself.
        (await doctorHub.InvokeAsync("Admit", sessionId, seat)).ShouldBeNull();
        (await doctorHub.InvokeAsync("Decline", sessionId, seat, true)).ShouldBeNull();
        (await sonsCall.EventAsync("declined")).GetProperty("arguments")[0].GetProperty("removed").GetBoolean().ShouldBeTrue();
        await using var again = await LongPollingHub.ConnectAsync(son, TelehealthHub.Path);
        (await again.InvokeForResultAsync("JoinAsPatient", sessionId)).GetProperty("admitted").GetBoolean().ShouldBeFalse(
            "a family member removed from the call waits for the doctor again");

        // The mother, from her own number, is the patient.
        var herself = await server.SignInToPortalAsync(registration.Phone!);
        await using var hers = await LongPollingHub.ConnectAsync(herself, TelehealthHub.Path);
        var patient = await hers.InvokeForResultAsync("JoinAsPatient", sessionId);
        (patient.GetProperty("role").GetString(), patient.GetProperty("patientName").GetString()).ShouldBe((nameof(TelehealthRole.Patient), motherName));
    }

    /// <summary>The son's number gets a family link to his mother's record, as the front desk makes one (the code part is PortalFamilyTests').</summary>
    private async Task LinkAsync(string accountPhone, Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var linkedAt = DateTimeOffset.UtcNow;
        db.Add(new PortalFamilyLink
        {
            AccountPhone = Phone.Normalize(accountPhone)!,
            PatientId = patientId,
            Relation = FamilyRelation.Parent,
            Source = FamilyLinkSource.FrontDesk,
            LinkedAt = linkedAt,
            ConsentGivenBy = "Patient",
            // In force: the desk proved the son's number his own with a code sent to it (PortalFamilyLink.InForce).
            AccountPhoneConfirmedAt = linkedAt,
        });
        await db.SaveChangesAsync(Ct);
    }

    private async Task<string> FullNameAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Patient>().AsNoTracking()
            .Where(p => p.Id == patientId).Select(p => p.FullName).SingleAsync(Ct);
    }

    /// <summary>A video consultation starting now, with the patient's consent to be seen by video on record.</summary>
    private static async Task<Guid> VideoConsultationNowAsync(ApiClient frontOffice, ApiClient doctor, Guid patientId)
    {
        var practitionerId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        await frontOffice.PostAsync<JsonElement>($"/api/v1/patients/{patientId}/consents",
            new CaptureConsentRequest(ConsentType.Telehealth, null, true, null, null, null, null, "Agreed on the phone"));
        var link = await frontOffice.PostAsync<TelehealthLinkIssued>("/api/v1/telehealth/sessions", new CreateTelehealthSessionRequest(
            AppointmentId: null, patientId, practitionerId, DateTimeOffset.UtcNow, DurationMinutes: 15, SendLink: false));
        return link.SessionId;
    }
}
