using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Discharge;
using HyFib.HealthCare360.Modules.Inpatient.Features.Masters;
using HyFib.HealthCare360.Modules.Inpatient.Services;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RoomCharge = HyFib.HealthCare360.Platform.Contracts.RoomCharge;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The day charges follow a discharge or transfer recorded after the hourly job with an earlier time (IP-3, review of 2
/// December 2026): a night the stay no longer owes is reversed, and a night charged at the old bed class is charged again
/// at the one the patient was in. A night on a finalized bill is credited there instead of reversed, and a night the
/// billing desk waived stays waived. The days are posted as the hourly job (<see cref="BedDayChargeJob"/>) posts them.
/// </summary>
public sealed class BedDayCorrectionTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_night_charged_at_the_old_bed_class_is_charged_again_after_a_transfer_recorded_with_an_earlier_time()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var billing = await server.SignInAsync(Users.Billing);
        var general = await WardAsync(admin, await BedServiceAsync(admin, 1500m));
        var highDependency = await WardAsync(admin, await BedServiceAsync(admin, 4500m));
        var today = server.Today;
        var stay = await AdmitAsync(general, IndiaClock.AtLocal(today.AddDays(-1), new TimeOnly(9, 0)));

        // The job charges last night at the general ward's bed class.
        await PostDueBedDaysAsync(stay.Id);
        (await BedChargesAsync(billing, stay.Id, today.AddDays(-1))).Select(c => c.ServiceItemId).ShouldBe([general.BedServiceItemId!.Value]);

        // In the morning the ward records that the patient was moved to high dependency at 22:00 last night.
        var bed = await TestBeds.AddAsync(admin, highDependency.Id);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<AdmissionService>().TransferAsync(stay.Id, new TransferPatientRequest(
                bed.BedId, "Stepped up to high dependency", null, null, IndiaClock.AtLocal(today.AddDays(-1), new TimeOnly(22, 0))), Ct)).IsSuccess.ShouldBeTrue();
        }

        // The next run charges the night again, at high dependency's bed class, and only once.
        await PostDueBedDaysAsync(stay.Id);
        await PostDueBedDaysAsync(stay.Id);
        (await BedChargesAsync(billing, stay.Id, today.AddDays(-1))).Select(c => c.ServiceItemId).ShouldBe([highDependency.BedServiceItemId!.Value]);
        var ledger = await LedgerAsync(stay.Id, today.AddDays(-1), DailyChargeKind.Bed);
        (ledger.ServiceItemId, ledger.CancelledAt, ledger.SourceReference).ShouldBe(
            (highDependency.BedServiceItemId!.Value, (DateTimeOffset?)null, DailyChargeKeys.For(stay.Id, today.AddDays(-1), revision: 2)));
    }

    [Fact]
    public async Task A_night_after_the_stay_ended_is_reversed_when_the_end_is_recorded_with_an_earlier_time()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var billing = await server.SignInAsync(Users.Billing);
        var nurse = await server.SignInAsync(Users.Nurse);
        var ward = await WardAsync(admin, await BedServiceAsync(admin, 1500m));
        var today = server.Today;
        var stay = await AdmitAsync(ward, IndiaClock.AtLocal(today.AddDays(-2), new TimeOnly(9, 0)));

        // The job charges two nights, bed and nursing.
        await PostDueBedDaysAsync(stay.Id);
        (await BedChargesAsync(billing, stay.Id, today.AddDays(-2))).Count.ShouldBe(1);
        (await BedChargesAsync(billing, stay.Id, today.AddDays(-1))).Count.ShouldBe(1);

        // The patient was found to have left the ward at 20:00 yesterday, before last night's census; the stay is closed so.
        var left = IndiaClock.AtLocal(today.AddDays(-1), new TimeOnly(20, 0));
        var asked = await DischargeStays.AcceptedAsync(nurse, HttpMethod.Post, DischargeStays.Complete(stay.Id), new CompleteDischargeRequest(
            DischargeType.Absconded, left, "Not in the ward at the 8 pm round", NotifyPatient: false,
            Absconded: new AbscondedReport(left.AddMinutes(-30), "Ward staff and security searched the floor and the grounds", PoliceInformed: false,
                PoliceStation: null, PoliceReference: null, RelativesInformed: true, RelativeInformed: "The patient's son, by phone")));
        await server.ApproveRecordChangeAsync(asked.Id);

        // Last night is no longer owed: its bed and nursing charges are reversed; the night before stays.
        (await BedChargesAsync(billing, stay.Id, today.AddDays(-1))).ShouldBeEmpty();
        (await LedgerAsync(stay.Id, today.AddDays(-1), DailyChargeKind.Bed)).CancelledAt.ShouldNotBeNull();
        (await LedgerAsync(stay.Id, today.AddDays(-1), DailyChargeKind.Nursing)).CancelledAt.ShouldNotBeNull();
        (await BedChargesAsync(billing, stay.Id, today.AddDays(-2))).Count.ShouldBe(1);

        // Another run changes nothing.
        await PostDueBedDaysAsync(stay.Id);
        (await BedChargesAsync(billing, stay.Id, today.AddDays(-1))).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_night_on_a_finalized_bill_charged_at_the_old_bed_class_is_credited_there_and_charged_again()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var billing = await server.SignInAsync(Users.Billing);
        var general = await WardAsync(admin, await BedServiceAsync(admin, 1500m));
        var highDependency = await WardAsync(admin, await BedServiceAsync(admin, 4500m));
        var today = server.Today;
        var night = today.AddDays(-1);
        var stay = await AdmitAsync(general, IndiaClock.AtLocal(night, new TimeOnly(9, 0)));
        await PostDueBedDaysAsync(stay.Id);

        // The desk bills last night on an interim bill, and finalizes it.
        var account = await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/by-admission/{stay.Id}");
        var interim = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/interim-bills", new CreateInterimBillRequest(night));
        await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{interim.Id}/finalize", new BillVersionRequest(interim.Version));

        // In the morning the ward records that the patient was moved to high dependency at 22:00 last night.
        await TransferAsync(stay.Id, await TestBeds.AddAsync(admin, highDependency.Id), IndiaClock.AtLocal(night, new TimeOnly(22, 0)));
        await PostDueBedDaysAsync(stay.Id);
        await PostDueBedDaysAsync(stay.Id);

        // The night at the general ward stays on the finalized bill and is credited, once; it is charged again at high dependency.
        var first = DailyChargeKeys.For(stay.Id, night);
        var charges = await NightAsync(billing, stay.Id, night);
        charges.Single(c => c.SourceReference == first).ShouldSatisfyAllConditions(
            c => c.Status.ShouldNotBe(ChargeStatus.Cancelled), c => c.BillId.ShouldBe(interim.Id));
        charges.Single(c => c.SourceReference == DailyChargeKeys.CreditOf(first)).ShouldSatisfyAllConditions(
            c => c.Quantity.ShouldBe(-1m), c => c.ServiceItemId.ShouldBe(general.BedServiceItemId!.Value), c => c.Status.ShouldNotBe(ChargeStatus.Cancelled));
        charges.Single(c => c.SourceReference == DailyChargeKeys.For(stay.Id, night, revision: 2)).ServiceItemId.ShouldBe(highDependency.BedServiceItemId!.Value);
        (await LedgerAsync(stay.Id, night, DailyChargeKind.Bed)).SourceReference.ShouldBe(DailyChargeKeys.For(stay.Id, night, revision: 2));

        // The credit is room rent of the kind the night was charged as (a general ward's room), for the room-rent figures.
        (await RoomsAsync(stay.Id, [DailyChargeKeys.CreditOf(first)])).ShouldHaveSingleItem().Room.ShouldBe(RoomCharge.Room);
    }

    [Fact]
    public async Task A_night_the_billing_desk_waived_is_not_charged_again_when_its_bed_class_changes()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var billing = await server.SignInAsync(Users.Billing);
        var general = await WardAsync(admin, await BedServiceAsync(admin, 1500m));
        var highDependency = await WardAsync(admin, await BedServiceAsync(admin, 4500m));
        var today = server.Today;
        var night = today.AddDays(-1);
        var stay = await AdmitAsync(general, IndiaClock.AtLocal(night, new TimeOnly(9, 0)));
        await PostDueBedDaysAsync(stay.Id);

        // The desk takes last night's bed charge off the bill, with the accountant's approval.
        var charged = (await BedChargesAsync(billing, stay.Id, night)).ShouldHaveSingleItem();
        await server.CancelChargeAsync(billing, charged.Id, "Waived: the bed was not ready until after midnight");

        // The step-up to high dependency at 22:00 last night is recorded in the morning: the waived night stays waived.
        await TransferAsync(stay.Id, await TestBeds.AddAsync(admin, highDependency.Id), IndiaClock.AtLocal(night, new TimeOnly(22, 0)));
        await PostDueBedDaysAsync(stay.Id);
        (await BedChargesAsync(billing, stay.Id, night)).ShouldBeEmpty();
        var ledger = await LedgerAsync(stay.Id, night, DailyChargeKind.Bed);
        (ledger.SourceReference, ledger.ServiceItemId, ledger.CancelledAt).ShouldBe((DailyChargeKeys.For(stay.Id, night), general.BedServiceItemId!.Value, (DateTimeOffset?)null));
    }

    // ------------------------------------------------------------------ steps

    /// <summary>A transfer recorded now, with the time the patient moved.</summary>
    private async Task TransferAsync(Guid admissionId, TestBed bed, DateTimeOffset movedAt)
    {
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<AdmissionService>().TransferAsync(admissionId, new TransferPatientRequest(
            bed.BedId, "Stepped up to high dependency", null, null, movedAt), Ct)).IsSuccess.ShouldBeTrue();
    }

    /// <summary>Every bed charge of the stay for the night, credits and cancelled ones too.</summary>
    private static async Task<List<ChargeDto>> NightAsync(ApiClient billing, Guid admissionId, DateOnly day) =>
        (await billing.GetAsync<PagedResult<ChargeDto>>($"/api/v1/billing/charges?admissionId={admissionId}&pageSize=200"))
        .Items.Where(c => c.SourceModule == DailyChargeKeys.BedSource && BillingTime.LocalDate(c.ServiceDate) == day)
        .ToList();

    private async Task PostDueBedDaysAsync(Guid admissionId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<InpatientChargeService>().PostDueBedDaysAsync(admissionId, null, Ct);
    }

    /// <summary>The stay's bed charges of a day that are not cancelled.</summary>
    private static async Task<List<ChargeDto>> BedChargesAsync(ApiClient billing, Guid admissionId, DateOnly day) =>
        (await billing.GetAsync<PagedResult<ChargeDto>>($"/api/v1/billing/charges?admissionId={admissionId}&pageSize=200"))
        .Items.Where(c => c.Status != ChargeStatus.Cancelled && c.SourceModule == DailyChargeKeys.BedSource && BillingTime.LocalDate(c.ServiceDate) == day)
        .ToList();

    /// <summary>The kind of room each charge of the stay under these keys was charged as.</summary>
    private async Task<List<(string Reference, RoomCharge? Room)>> RoomsAsync(Guid admissionId, string[] references)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var rows = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Charge>().IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.AdmissionId == admissionId && references.Contains(c.SourceReference))
            .Select(c => new { c.SourceReference, c.Room })
            .ToListAsync(Ct);
        return [.. rows.Select(r => (r.SourceReference, r.Room))];
    }

    private async Task<BedDayCharge> LedgerAsync(Guid admissionId, DateOnly day, DailyChargeKind kind)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<BedDayCharge>().IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(c => c.AdmissionId == admissionId && c.ChargeDate == day && c.Kind == kind, Ct);
    }

    /// <summary>A bed charge of the test's own, in use at the price given (its price approved by the other administrator).</summary>
    private async Task<ServiceItemDto> BedServiceAsync(ApiClient admin, decimal price)
    {
        var tag = Tag();
        return await server.CreateServiceAsync(admin, new SaveServiceItemRequest(
            "BED-" + tag, $"Bed class {tag}", null, ServiceCategory.BedCharge, null, price, 0m, null,
            IsDiscountAllowed: false, IsPriceEditable: false, Description: null, IsActive: true, Version: null));
    }

    /// <summary>A general ward of the test's own, its beds charged by the service.</summary>
    private static async Task<WardDto> WardAsync(ApiClient admin, ServiceItemDto bedCharge)
    {
        var tag = Tag();
        var created = await admin.PostAsync<JsonElement>("/api/v1/inpatient/wards", new SaveWardRequest(
            "W" + tag, $"Ward {tag}", WardType.General, null, null, WardGenderPolicy.Any, null, null, null, bedCharge.Id, 99, true, null, null));
        return await admin.GetAsync<WardDto>($"/api/v1/inpatient/wards/{created.GetProperty("id").GetGuid()}");
    }

    /// <summary>A new patient admitted to a new bed of the ward at <paramref name="admittedAt"/> (a late entry).</summary>
    private async Task<AdmissionCreated> AdmitAsync(WardDto ward, DateTimeOffset admittedAt)
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var consultantId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var bed = await TestBeds.AddAsync(server, ward.Id);
        return await frontOffice.PostAsync<AdmissionCreated>(DischargeStays.Admissions, new AdmitPatientRequest(
            PatientId: patient.Id, BedId: bed.BedId, Type: AdmissionType.Elective, Source: AdmissionSource.OutPatient, SourceVisitId: null,
            DepartmentId: null, AdmittingPractitionerId: consultantId, ConsultantPractitionerId: consultantId,
            ProvisionalDiagnosis: "Community-acquired pneumonia", ReferredBy: null, PayerType: PayerType.Self, PayerId: null, PolicyNumber: null,
            IsMlc: false, MlcNumber: null, ExpectedDischargeDate: null, AttendantName: null, AttendantRelation: null, AttendantPhone: null,
            AdmittedAt: admittedAt, Notes: null));
    }

    private static string Tag() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
}
