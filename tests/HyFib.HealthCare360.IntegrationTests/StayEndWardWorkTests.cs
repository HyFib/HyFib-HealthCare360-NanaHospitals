using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.Vitals;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Beds;
using HyFib.HealthCare360.Modules.Inpatient.Features.EarlyWarning;
using HyFib.HealthCare360.Modules.Inpatient.Features.Transfers;
using HyFib.HealthCare360.Platform.Contracts;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// What waits on the ward follows the patient, and goes when the stay ends: an open early-warning escalation is on the list
/// of the ward the patient is in now, and is closed once the stay ends (IP-4, review of 2 December 2026); a transfer still
/// waiting for the receiving ward is cancelled when the stay ends, and the bed it held is free at once (IP-6).
/// </summary>
public sealed class StayEndWardWorkTests(HospitalServer server)
{
    [Fact]
    public async Task An_open_escalation_follows_the_patient_to_the_new_ward_and_is_closed_when_the_stay_ends()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (patient, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);
        var fromWard = (await doctor.GetAsync<AdmissionDetail>($"{DischargeStays.Admissions}/{stay.Id}")).WardId.ShouldNotBeNull();

        // NEWS2 10 opens an emergency escalation on the men's general ward; nobody answers it.
        await nurse.PostAsync<VitalsDto>($"/api/v1/emr/patients/{patient.Id}/vitals", new RecordVitalsRequest(
            null, null, 38.4m, TemperatureUnit.Celsius, 112, 24, 104, 64, 93, true, null, null, null, null, GlucoseTiming.Random, null, null,
            Consciousness.Alert, SpO2Scale.Scale1));
        var escalation = (await nurse.GetAsync<List<EscalationDto>>($"/api/v1/nursing/admissions/{stay.Id}/escalations")).ShouldHaveSingleItem();
        (await OpenOnWardAsync(nurse, fromWard)).ShouldContain(e => e.Id == escalation.Id);

        // He moves to the semi-private ward: the escalation is the receiving ward's now, at his new bed.
        var bed = await TestBeds.AddAsync(server, "SPW");
        var moved = await TestTransfers.MoveAsync(server, nurse, stay.Id, bed.BedId, "Needs a side room");
        (await OpenOnWardAsync(nurse, fromWard)).ShouldNotContain(e => e.Id == escalation.Id);
        var followed = (await OpenOnWardAsync(nurse, moved.ToWardId)).Single(e => e.Id == escalation.Id);
        (followed.WardId, followed.BedLabel).ShouldBe(((Guid?)moved.ToWardId, bed.Label));

        // The admission turns out to have been made in error: the stay ends, and the escalation with it.
        await frontOffice.PostAsync($"{DischargeStays.Admissions}/{stay.Id}/cancel", new CancelAdmissionRequest("Admitted under the wrong patient's record"));
        (await OpenOnWardAsync(nurse, moved.ToWardId)).ShouldNotContain(e => e.Id == escalation.Id);
        var closed = (await nurse.GetAsync<List<EscalationDto>>($"/api/v1/nursing/admissions/{stay.Id}/escalations")).ShouldHaveSingleItem();
        (closed.Status, closed.Response).ShouldBe((EscalationStatus.StayEnded, "Closed with no response recorded: the admission was cancelled."));
    }

    [Fact]
    public async Task A_transfer_still_waiting_is_cancelled_when_the_stay_ends_and_its_bed_is_free_at_once()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (_, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);

        // A move to the semi-private ward is asked for: the bed is held for him.
        var bed = await TestBeds.AddAsync(server, "SPW");
        var asked = await nurse.PostAsync<TransferRequestDto>($"{DischargeStays.Admissions}/{stay.Id}/transfer-requests",
            new RequestTransferRequest(bed.BedId, "Needs a side room", "Stable; observations and medicines as charted.", null, null, false));
        (await BedAsync(nurse, bed.BedId)).Status.ShouldBe(BedStatus.Reserved);

        // The stay ends before the receiving ward decides: the request is cancelled, and the bed is free now, not in 12 hours.
        await frontOffice.PostAsync($"{DischargeStays.Admissions}/{stay.Id}/cancel", new CancelAdmissionRequest("Admitted under the wrong patient's record"));
        var cancelled = (await nurse.GetAsync<List<TransferRequestDto>>($"/api/v1/inpatient/transfer-requests?openOnly=false&wardId={asked.ToWardId}"))
            .Single(t => t.Id == asked.Id);
        (cancelled.Status, cancelled.DecisionNote).ShouldBe((TransferRequestStatus.Cancelled, "the admission was cancelled"));
        (await BedAsync(nurse, bed.BedId)).Status.ShouldBe(BedStatus.Vacant);
    }

    [Fact]
    public async Task An_urgent_move_whose_acceptance_was_never_recorded_is_closed_when_the_stay_ends()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var (_, stay) = await DischargeStays.AdmitAsync(server, frontOffice, doctor);

        // A step-up to the ICU, moved at once: the ICU is to record its acceptance within the hour.
        var icu = await TestBeds.AddAsync(server, "ICU");
        var moved = await nurse.PostAsync<TransferRequestDto>($"{DischargeStays.Admissions}/{stay.Id}/transfer-requests",
            new RequestTransferRequest(icu.BedId, "NEWS2 9: septic shock", "Hypotensive despite 2 L fluids; noradrenaline needed.", null, null, true));
        moved.Status.ShouldBe(TransferRequestStatus.MovedAwaitingAcceptance);
        (await OpenTransfersAsync(nurse, moved.ToWardId)).ShouldContain(t => t.Id == moved.Id);

        // The stay ends before anyone records the acceptance: the move leaves the ICU's open list, closed with the reason.
        await frontOffice.PostAsync($"{DischargeStays.Admissions}/{stay.Id}/cancel", new CancelAdmissionRequest("Admitted under the wrong patient's record"));
        (await OpenTransfersAsync(nurse, moved.ToWardId)).ShouldNotContain(t => t.Id == moved.Id);
        var closed = (await nurse.GetAsync<List<TransferRequestDto>>($"/api/v1/inpatient/transfer-requests?openOnly=false&wardId={moved.ToWardId}"))
            .Single(t => t.Id == moved.Id);
        (closed.Status, closed.DecisionNote, closed.IsAcceptanceOverdue).ShouldBe(
            (TransferRequestStatus.StayEnded, "Closed with no acceptance recorded: the admission was cancelled.", false));
    }

    private static async Task<List<TransferRequestDto>> OpenTransfersAsync(ApiClient nurse, Guid wardId) =>
        await nurse.GetAsync<List<TransferRequestDto>>($"/api/v1/inpatient/transfer-requests?wardId={wardId}");

    private static async Task<List<EscalationDto>> OpenOnWardAsync(ApiClient nurse, Guid wardId) =>
        await nurse.GetAsync<List<EscalationDto>>($"/api/v1/nursing/escalations?wardId={wardId}");

    private static async Task<BedDto> BedAsync(ApiClient nurse, Guid bedId) => await nurse.GetAsync<BedDto>($"/api/v1/beds/{bedId}");
}
