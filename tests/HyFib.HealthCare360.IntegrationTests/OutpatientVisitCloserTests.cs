using HyFib.HealthCare360.Modules.Clinical.Features.Encounters;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Queue;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Sales;
using HyFib.HealthCare360.Platform.Contracts;
using Microsoft.Extensions.DependencyInjection;
using PharmacyPaymentMode = HyFib.HealthCare360.Modules.Pharmacy.Domain.PaymentMode;
using PharmacyPaymentRequest = HyFib.HealthCare360.Modules.Pharmacy.Features.Sales.CollectPaymentRequest;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// An out-patient visit whose steps are enforced completes by itself once the doctor is done and the pharmacy and both bills
/// are settled (SRS OPW-07), over the real API and PostgreSQL: while either bill is open the closer leaves it alone, and once
/// nothing is outstanding one run completes it with its token. A visit whose doctor has not finished is not touched.
/// </summary>
public sealed class OutpatientVisitCloserTests(HospitalServer server)
{
    private const string Visits = "/api/v1/visits";
    private const string Encounters = "/api/v1/emr/encounters";
    private const string Prescriptions = "/api/v1/clinical/prescriptions";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_visit_stays_open_while_the_pharmacy_bill_is_pending_and_completes_once_it_is_paid()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var billing = await server.SignInAsync(Users.Billing);
        await using var on = await OutpatientJourneyGateTests.StepsMandatoryAsync(server, frontOffice);
        var medicineName = $"Opw Closer Tablet {OutpatientJourneyGateTests.Letters(6)}";
        var medicine = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 10m, name: medicineName);
        var (visit, signed) = await DoctorFinishesAsync(frontOffice, doctor, nurse, medicineName);

        await CloseAsync();
        (await VisitAsync(frontOffice, visit)).Status.ShouldBe(VisitStatus.InProgress, "the pharmacy and the bills are still open");

        var sale = await OutpatientJourneyGateTests.DispenseAsync(pharmacist, medicine, signed, paidNow: 50m);
        await OutpatientJourneyGateTests.BillAndCollectAsync(billing, visit.Id);
        await CloseAsync();
        (await VisitAsync(frontOffice, visit)).Status.ShouldBe(VisitStatus.InProgress, "the pharmacy bill still has a balance");

        await pharmacist.PostAsync($"/api/v1/pharmacy/sales/{sale.Id}/payments", new PharmacyPaymentRequest(PharmacyPaymentMode.Cash, sale.DueAmount, null));
        await CloseAsync();
        var closed = await VisitAsync(frontOffice, visit);
        closed.Status.ShouldBe(VisitStatus.Completed);
        closed.CompletedAt.ShouldNotBeNull();
        closed.Token.ShouldNotBeNull().Status.ShouldBe(TokenStatus.Completed);
        (await CloseAsync()).ShouldBe(0, "a completed visit is not looked at again");
    }

    [Fact]
    public async Task A_visit_stays_open_while_the_consultation_bill_is_pending_and_completes_once_it_is_paid()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var billing = await server.SignInAsync(Users.Billing);
        await using var on = await OutpatientJourneyGateTests.StepsMandatoryAsync(server, frontOffice);
        var medicineName = $"Opw Closer Tablet {OutpatientJourneyGateTests.Letters(6)}";
        var medicine = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 10m, name: medicineName);
        var (visit, signed) = await DoctorFinishesAsync(frontOffice, doctor, nurse, medicineName);

        var sale = await OutpatientJourneyGateTests.DispenseAsync(pharmacist, medicine, signed, paidNow: 50m);
        await pharmacist.PostAsync($"/api/v1/pharmacy/sales/{sale.Id}/payments", new PharmacyPaymentRequest(PharmacyPaymentMode.Cash, sale.DueAmount, null));
        await CloseAsync();
        (await VisitAsync(frontOffice, visit)).Status.ShouldBe(VisitStatus.InProgress, "the consultation is not billed yet");

        await OutpatientJourneyGateTests.BillAndCollectAsync(billing, visit.Id);
        await CloseAsync();
        var closed = await VisitAsync(frontOffice, visit);
        (closed.Status, closed.CompletedAt is not null, closed.Token?.Status).ShouldBe((VisitStatus.Completed, true, (TokenStatus?)TokenStatus.Completed));
    }

    [Fact]
    public async Task A_visit_whose_doctor_has_not_finished_is_left_alone()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var nurse = await server.SignInAsync(Users.Nurse);
        await using var on = await OutpatientJourneyGateTests.StepsMandatoryAsync(server, frontOffice);
        var desk = await OutpatientJourneyGateTests.DoctorAsync(frontOffice, doctor);
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var visit = await frontOffice.PostAsync<VisitDetail>(Visits, OutpatientJourneyGateTests.WalkIn(patient.Id, desk));
        await nurse.PostAsync<HyFib.HealthCare360.Modules.Clinical.Features.Vitals.VitalsDto>(
            $"/api/v1/emr/patients/{patient.Id}/vitals", OutpatientJourneyGateTests.Vitals(visit.Id));
        await doctor.PostAsync<QueueTokenDto>($"/api/v1/queue/{visit.Token!.Id}/call", new CallTokenRequest("Room 4"));
        await doctor.PostAsync<EncounterDetail>(Encounters, OutpatientJourneyGateTests.Start(visit));

        await CloseAsync();

        var after = await VisitAsync(frontOffice, visit);
        (after.Status, after.CompletedAt, after.Token!.Status).ShouldBe((VisitStatus.InProgress, null, TokenStatus.InService));
    }

    [Fact]
    public void The_doctor_is_done_when_the_token_is_completed_or_a_visit_without_one_has_its_consultation_outcome()
    {
        IReadOnlyList<JourneyStep> Steps(OutpatientStepStatus consultation) =>
        [
            .. Enum.GetValues<OutpatientStep>().Select(step =>
            {
                var status = step == OutpatientStep.Consultation ? consultation : OutpatientStepStatus.Done;
                return new JourneyStep(step, status, step == OutpatientStep.Consultation && status == OutpatientStepStatus.Pending
                    ? OutpatientStepReport.Pending(step, "opd.consultation_outcome_required", "No outcome yet")
                    : OutpatientStepReport.Done(step, "Done", null, DateTimeOffset.UnixEpoch), null);
            }),
        ];

        OutpatientVisitCloser.DoctorDone(TokenStatus.Completed, Steps(OutpatientStepStatus.Pending)).ShouldBeTrue();
        OutpatientVisitCloser.DoctorDone(TokenStatus.InService, Steps(OutpatientStepStatus.Done)).ShouldBeFalse();
        OutpatientVisitCloser.DoctorDone(null, Steps(OutpatientStepStatus.Done)).ShouldBeTrue();
        OutpatientVisitCloser.DoctorDone(null, Steps(OutpatientStepStatus.Overridden)).ShouldBeTrue();
        OutpatientVisitCloser.DoctorDone(null, Steps(OutpatientStepStatus.Pending)).ShouldBeFalse();
    }

    /// <summary>A walk-in with its vital signs, seen by the doctor, who signs a prescription for the medicine and finishes the token.</summary>
    private async Task<(VisitDetail Visit, PrescriptionDto Prescription)> DoctorFinishesAsync(ApiClient frontOffice, ApiClient doctor, ApiClient nurse, string medicineName)
    {
        var desk = await OutpatientJourneyGateTests.DoctorAsync(frontOffice, doctor);
        var patient = await TeleconsultationJourneyTests.RegisterPatientAsync(frontOffice);
        var visit = await frontOffice.PostAsync<VisitDetail>(Visits, OutpatientJourneyGateTests.WalkIn(patient.Id, desk));
        var token = visit.Token.ShouldNotBeNull();
        await nurse.PostAsync<HyFib.HealthCare360.Modules.Clinical.Features.Vitals.VitalsDto>(
            $"/api/v1/emr/patients/{patient.Id}/vitals", OutpatientJourneyGateTests.Vitals(visit.Id));
        await doctor.PostAsync<QueueTokenDto>($"/api/v1/queue/{token.Id}/call", new CallTokenRequest("Room 4"));
        var encounter = await doctor.PostAsync<EncounterDetail>(Encounters, OutpatientJourneyGateTests.Start(visit));
        var drug = (await doctor.GetAsync<List<PrescribableDrug>>($"/api/v1/emr/drugs?search={Uri.EscapeDataString(medicineName)}")).Single();
        var draft = await doctor.PostAsync<PrescriptionDto>(Prescriptions, OutpatientJourneyGateTests.Prescription(patient.Id, encounter.Id, drug));
        var signed = await OutpatientJourneyGateTests.SignAsync(doctor, draft);
        (await doctor.PostAsync<QueueTokenDto>($"/api/v1/queue/{token.Id}/complete")).Status.ShouldBe(TokenStatus.Completed);
        return (visit, signed);
    }

    private static Task<VisitDetail> VisitAsync(ApiClient api, VisitDetail visit) => api.GetAsync<VisitDetail>($"{Visits}/{visit.Id}");

    private async Task<int> CloseAsync()
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OutpatientVisitCloser>().RunOnceAsync(Ct);
    }
}
