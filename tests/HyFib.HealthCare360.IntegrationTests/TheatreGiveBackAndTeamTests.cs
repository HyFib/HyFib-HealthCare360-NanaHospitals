using System.Net;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Common;
using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.OperationTheatre;
using HyFib.HealthCare360.Modules.SpecialtyCare.Features.Ot;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.SharedKernel;
using BillingChargeStatus = HyFib.HealthCare360.Modules.Billing.Domain.ChargeStatus;
using OtChargeStatus = HyFib.HealthCare360.Modules.SpecialtyCare.Domain.Common.ChargeStatus;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The operation that does not take place gives back what was recorded for it, and the whole team is booked, over the real
/// API. An implant recorded in pre-op is no longer charged, nor listed, once the operation is cancelled or postponed. And a
/// doctor already assisting in one theatre is not booked to operate in another at the same time.
/// </summary>
public sealed class TheatreGiveBackAndTeamTests(HospitalServer server)
{
    private const string Bookings = "/api/v1/ot/bookings";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_implant_recorded_in_pre_op_is_given_back_when_the_operation_is_cancelled_or_postponed()
    {
        var cases = new TheatreCases(server);
        var nurse = await server.SignInAsync(Users.Nurse);
        var doctor = await server.SignInAsync(Users.Doctor);
        var billing = await server.SignInAsync(Users.Billing);

        foreach (var (laterality, call, reason) in new[]
                 {
                     (Laterality.Right, "cancel", "Chest infection: unfit for anaesthesia today"),
                     (Laterality.Left, "postpone", "The list overran: moved to the next list"),
                 })
        {
            // In pre-op the nurse records the mesh, brought on consignment: it is charged at once.
            var c = await cases.InPreOpAsync(laterality);
            (await nurse.PostAsync<SurgeryMaterialDto>($"{c.Path}/materials", Mesh())).ChargeStatus.ShouldBe(OtChargeStatus.Posted);
            (await OtChargesAsync(billing, c.PatientId)).ShouldHaveSingleItem();

            // The operation does not take place: the mesh goes back, and so does its charge.
            await doctor.PostAsync($"{c.Path}/{call}", new SurgeryReasonRequest(reason));
            (await nurse.GetAsync<List<SurgeryMaterialDto>>($"{c.Path}/materials")).ShouldBeEmpty(call);
            (await OtChargesAsync(billing, c.PatientId)).ShouldBeEmpty(call);
            (await doctor.GetAsync<SurgeryDetail>(c.Path)).Status.ShouldBe(call == "cancel" ? SurgeryStatus.Cancelled : SurgeryStatus.Postponed);
        }
    }

    [Fact]
    public async Task A_doctor_assisting_in_one_theatre_is_not_booked_to_operate_in_another_at_the_same_time()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var surgeonId = (await doctor.GetAsync<AuthUser>("/api/v1/auth/me")).PractitionerId.ShouldNotBeNull();
        var assistantId = (await (await server.SignInAsync(Users.ThirdDoctor)).GetAsync<AuthUser>("/api/v1/auth/me")).PractitionerId.ShouldNotBeNull();
        var theatres = await doctor.GetAsync<List<TheatreDto>>("/api/v1/ot/theatres");
        theatres.Count.ShouldBeGreaterThan(1);
        var first = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Prakash", "Theatre" + Letters(8), isVip: false);
        var second = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Mohan", "Theatre" + Letters(8), isVip: false);

        // The doctor operates in the first theatre, the third doctor assisting.
        SurgeryCreated? assisted = null;
        DateTimeOffset start = default;
        for (var attempt = 0; assisted is null; attempt++)
        {
            start = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(400 + Random.Shared.Next(1500)).AddMinutes(30 * Random.Shared.Next(40)), TimeSpan.Zero);
            using var response = await doctor.SendRawAsync(HttpMethod.Post, Bookings, Booking(first.Id, surgeonId, [assistantId], theatres[0].Id, start));
            if (response.StatusCode == HttpStatusCode.Conflict && attempt < 5)
            {
                continue;
            }

            assisted = await ApiClient.ReadAsync<SurgeryCreated>(response, HttpMethod.Post, Bookings);
        }

        // Half an hour in, the third doctor is booked to operate in the second theatre: refused, as he is in the first.
        using (var clash = await doctor.SendRawAsync(HttpMethod.Post, Bookings, Booking(second.Id, assistantId, null, theatres[1].Id, start.AddMinutes(30))))
        {
            var text = await clash.Content.ReadAsStringAsync(Ct);
            clash.StatusCode.ShouldBe(HttpStatusCode.Conflict, text);
            text.ShouldContain("surgery.slot_conflict");
            text.ShouldContain("the surgeon is already operating");
        }

        await doctor.PostAsync($"{Bookings}/{assisted.Id}/cancel", new SurgeryReasonRequest("Booked only for a test of the team"));
    }

    private static CreateSurgeryBookingRequest Booking(Guid patientId, Guid surgeonId, IReadOnlyList<Guid>? assistants, Guid theatreId, DateTimeOffset start) => new(
        PatientId: patientId, AdmissionId: null, VisitId: null, ProcedureServiceItemId: null, ProcedureCode: null, ProcedureName: "Excision of ganglion",
        Laterality: Laterality.Right, Diagnosis: "Ganglion of the right wrist", SurgeonId: surgeonId, AssistantIds: assistants, AnaesthetistId: null,
        AnaesthesiaType: AnaesthesiaType.Local, Priority: SurgeryPriority.Elective, PreferredDate: null, TheatreId: theatreId, ScheduledStart: start,
        ScheduledEnd: start.AddHours(1), Notes: null);

    private static AddSurgeryMaterialRequest Mesh() => new(
        MaterialKind.Implant, null, "Polypropylene mesh", "Ethicon", "PM" + Letters(6).ToUpperInvariant(), null, null, 1m, 4_500m, "Prolene",
        "Polypropylene, 15 x 15 cm", 5_200m);

    /// <summary>The patient's theatre charges still standing (not withdrawn), as the billing desk sees them.</summary>
    private static async Task<List<ChargeDto>> OtChargesAsync(ApiClient billing, Guid patientId) =>
        (await billing.GetAsync<PagedResult<ChargeDto>>($"/api/v1/billing/charges?patientId={patientId}&pageSize=200")).Items
            .Where(c => c.SourceModule == ChargeSources.Ot && c.Status != BillingChargeStatus.Cancelled)
            .ToList();

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
