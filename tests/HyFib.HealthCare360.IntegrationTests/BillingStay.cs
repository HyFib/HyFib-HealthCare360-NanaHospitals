using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Features.Insurance;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Beds;
using HyFib.HealthCare360.Modules.Inpatient.Features.Masters;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A stay the in-patient billing tests bill: a new patient admitted by the front office to a bed of their own on the payer
/// asked, with the stay's IP account. When the test ends the stay is cancelled and the nurse cleans the bed it left, as the
/// run's other tests read the same ward.
/// </summary>
internal sealed class BillingStay(
    HospitalServer server, ApiClient frontOffice, Guid wardId, VisitAndQueuePrivacyTests.Registered patient, Guid admissionId) : IAsyncDisposable
{
    private const string Accounts = "/api/v1/billing/ip-accounts";

    public Guid PatientId => patient.Id;

    /// <summary>The patient admitted, as registered: their UHID, full name and last name.</summary>
    public VisitAndQueuePrivacyTests.Registered Patient => patient;

    public Guid AdmissionId => admissionId;

    /// <summary>
    /// A new patient admitted to a new bed of the men's general ward, paying for himself, or on a third party
    /// (<paramref name="payerType"/>, <paramref name="payerId"/>) whose cover <paramref name="covered"/> verifies first; a
    /// restricted (VIP) patient when <paramref name="vip"/>.
    /// </summary>
    public static async Task<BillingStay> AdmitAsync(
        HospitalServer server, PayerType payerType = PayerType.Self, Guid? payerId = null, Func<Guid, Task>? covered = null, bool vip = false)
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Arjun", "Stay" + Letters(8), isVip: vip);
        if (covered is not null)
        {
            await covered(patient.Id);
        }

        var consultantId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var ward = (await frontOffice.GetAsync<List<WardDto>>("/api/v1/inpatient/wards")).Single(w => w.Code == "GWM");
        var bed = await TestBeds.AddAsync(server, ward.Id);
        var admission = await frontOffice.PostAsync<AdmissionCreated>("/api/v1/inpatient/admissions", new AdmitPatientRequest(
            PatientId: patient.Id, BedId: bed.BedId, Type: AdmissionType.Elective, Source: AdmissionSource.OutPatient, SourceVisitId: null,
            DepartmentId: null, AdmittingPractitionerId: consultantId, ConsultantPractitionerId: consultantId,
            ProvisionalDiagnosis: "Cellulitis of the right leg", ReferredBy: null, PayerType: payerType, PayerId: payerId, PolicyNumber: null,
            IsMlc: false, MlcNumber: null, ExpectedDischargeDate: null, AttendantName: null, AttendantRelation: null, AttendantPhone: null,
            AdmittedAt: null, Notes: null));
        return new BillingStay(server, frontOffice, ward.Id, patient, admission.Id);
    }

    /// <summary>The stay's IP account as the billing desk reads it now.</summary>
    public async Task<IpAccountDetail> AccountAsync(ApiClient billing) =>
        await billing.GetAsync<IpAccountDetail>($"{Accounts}/by-admission/{admissionId}");

    /// <summary>The billing desk charges the service to the stay (a manual charge).</summary>
    public async Task<ChargeDto> ChargeAsync(ApiClient billing, Guid serviceItemId, decimal quantity = 1m) =>
        await billing.PostAsync<ChargeDto>("/api/v1/billing/charges", new PostChargeRequest(patient.Id, null, admissionId, serviceItemId, quantity, null, null, null, null, null));

    /// <summary>A procedure at this base price, in use (its price approved by the other administrator).</summary>
    public static async Task<ServiceItemDto> ServiceAsync(HospitalServer server, string name, decimal price, ServiceCategory category = ServiceCategory.Procedure)
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        return await server.CreateServiceAsync(admin, new SaveServiceItemRequest(
            "SV-" + Letters(8).ToUpperInvariant(), name, null, category, null, price, 0m, "999312", IsDiscountAllowed: true, IsPriceEditable: false,
            Description: null, IsActive: true, Version: null));
    }

    /// <summary>An insurer of the payer master, in use (its terms approved by the other administrator), on its type's plan.</summary>
    public static async Task<PayerDetail> InsurerAsync(HospitalServer server, string name)
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        return await server.CreatePayerAsync(admin, new SavePayerRequest(
            "IN" + Letters(8).ToUpperInvariant(), $"{name} {Letters(4).ToUpperInvariant()}", PayerCategory.Insurer, "Claims desk", "9876543210", null, null, null,
            null, CreditDays: 30, DefaultCoPayPercent: 0m, PortalUrl: null, IsActive: true, Notes: null, Version: null));
    }

    public async ValueTask DisposeAsync()
    {
        (await frontOffice.SendRawAsync(HttpMethod.Post, $"/api/v1/inpatient/admissions/{admissionId}/cancel",
            new CancelAdmissionRequest("Admitted for a billing test"))).Dispose();
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        foreach (var task in (await nurse.GetAsync<List<HousekeepingTaskDto>>($"/api/v1/beds/housekeeping?wardId={wardId}"))
                 .Where(t => t.AdmissionId == admissionId && t.Status == HousekeepingStatus.Pending))
        {
            await nurse.PostAsync<HousekeepingTaskDto>($"/api/v1/beds/housekeeping/{task.Id}/start");
            await nurse.PostAsync<HousekeepingTaskDto>($"/api/v1/beds/housekeeping/{task.Id}/complete", new BedNoteRequest("Cleaned after the stay"));
        }
    }

    internal static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
