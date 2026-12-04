using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Billing.Features.Insurance;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A restricted (VIP) patient's discount requests and insurance claims name the patient only by initials to staff who may
/// not open the record, as the bills list does (R-3). Raising or changing such a claim needs the record open, as viewing
/// it does, and each is recorded in the PHI access audit.
/// </summary>
public sealed class RestrictedClaimsAndDiscountsTests(HospitalServer server)
{
    private const string Bills = "/api/v1/billing/bills";
    private const string Claims = "/api/v1/insurance/claims";
    private const string DiscountApprovals = "/api/v1/billing/discount-approvals?pageSize=200";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_restricted_patients_discount_request_shows_initials_to_an_approver_who_may_not_open_the_record()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var billing = await server.SignInAsync(Users.Billing);
        var accountant = await server.SignInAsync(Users.Accountant);
        var patient = await PatientAsync("Kavitha", "Discount");
        var service = await ServiceAsync(admin, ServiceCategory.Miscellaneous, 1_000m);
        var draft = await billing.PostAsync<BillDetail>(Bills, new CreateBillRequest(null, patient.Id, null));
        draft = await billing.PostAsync<BillDetail>($"{Bills}/{draft.Id}/lines", new AddBillLineRequest(service.Id, 1m, null, null, null, null, draft.Version));
        var asked = await billing.PostAsync<DiscountOutcome>($"{Bills}/{draft.Id}/discount", new ApplyDiscountRequest(90m, null, null, "Hospital staff's parent", draft.Version));
        var approvalId = asked.ApprovalId.ShouldNotBeNull();
        var name = await RestrictAsync(patient.Id);

        // The accountant approves discounts but may not open restricted records: initials, and the UHID to tell the rows apart.
        var masked = (await accountant.GetAsync<PagedResult<DiscountApprovalDto>>(DiscountApprovals)).Items.Single(a => a.Id == approvalId);
        (masked.PatientName, masked.Uhid).ShouldBe((PatientNames.Restricted(name), patient.Uhid));

        // The hospital administrator may open them, and sees the name.
        (await admin.GetAsync<PagedResult<DiscountApprovalDto>>(DiscountApprovals)).Items.Single(a => a.Id == approvalId).PatientName.ShouldBe(name);

        // Nor may the accountant decide it; the administrator may, and the decision is recorded as an access to the record.
        var decide = $"/api/v1/billing/discount-approvals/{approvalId}/approve";
        using (var refused = await accountant.SendRawAsync(HttpMethod.Post, decide, new DecideDiscountRequest("Agreed")))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await refused.Content.ReadAsStringAsync(Ct));
        }

        using (var approved = await admin.SendRawAsync(HttpMethod.Post, decide, new DecideDiscountRequest("Agreed")))
        {
            approved.StatusCode.ShouldBe(HttpStatusCode.NoContent, await approved.Content.ReadAsStringAsync(Ct));
        }

        (await AccessesAsync(patient.Id)).ShouldContain("Approved a discount on bill (draft)");
    }

    [Fact]
    public async Task A_restricted_patients_claim_shows_initials_and_is_raised_and_changed_only_by_those_who_may_open_the_record()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var desk = await server.SignInAsync(Users.InsuranceDesk);
        var patient = await PatientAsync("Ganesh", "Claim");
        var bill = await CompanyBillAsync(admin, patient.Id);
        var name = await RestrictAsync(patient.Id);

        // The insurance desk may not open restricted records: it may not raise the bill's claim. The hospital administrator
        // may, and the access is recorded.
        (await RaiseAsync(desk, bill.Id)).Status.ShouldBe(HttpStatusCode.Forbidden);
        var raised = await RaiseAsync(admin, bill.Id);
        raised.Status.ShouldBe(HttpStatusCode.Created);
        var claim = await admin.GetAsync<ClaimDetail>($"{Claims}/{raised.Id}");
        (await AccessesAsync(patient.Id)).ShouldContain($"Raised insurance claim {claim.ClaimNumber}");

        // The claims list shows the desk the patient's initials and UHID; the administrator, the name.
        var listed = (await desk.GetAsync<PagedResult<ClaimListItem>>($"{Claims}?patientId={patient.Id}")).Items.ShouldHaveSingleItem();
        (listed.Id, listed.PatientName, listed.Uhid).ShouldBe((claim.Id, PatientNames.Restricted(name), patient.Uhid));
        (await admin.GetAsync<PagedResult<ClaimListItem>>($"{Claims}?patientId={patient.Id}")).Items.ShouldHaveSingleItem().PatientName.ShouldBe(name);

        // The desk may not change the claim either; the administrator may, and that is recorded too.
        var query = new ClaimTextRequest("The insurer asks for the discharge summary.");
        using (var refused = await desk.SendRawAsync(HttpMethod.Post, $"{Claims}/{claim.Id}/query", query))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await refused.Content.ReadAsStringAsync(Ct));
        }

        (await admin.GetAsync<ClaimDetail>($"{Claims}/{claim.Id}")).Status.ShouldBe(ClaimStatus.Submitted);
        using (var asked = await admin.SendRawAsync(HttpMethod.Post, $"{Claims}/{claim.Id}/query", query))
        {
            asked.StatusCode.ShouldBe(HttpStatusCode.NoContent, await asked.Content.ReadAsStringAsync(Ct));
        }

        (await admin.GetAsync<ClaimDetail>($"{Claims}/{claim.Id}")).QueryText.ShouldBe(query.Text);
        (await AccessesAsync(patient.Id)).ShouldContain($"Recorded the payer's query on insurance claim {claim.ClaimNumber}");
    }

    private static async Task<(HttpStatusCode Status, Guid? Id)> RaiseAsync(ApiClient client, Guid billId)
    {
        using var response = await client.SendRawAsync(HttpMethod.Post, Claims, new CreateClaimRequest(billId, null, null, null, null, null));
        return response.StatusCode == HttpStatusCode.Created
            ? (response.StatusCode, (await response.Content.ReadFromJsonAsync<JsonObject>(ApiClient.Json, Ct))!["id"]!.GetValue<Guid>())
            : (response.StatusCode, null);
    }

    /// <summary>Makes the patient's record restricted (VIP), as an administrator may once it is in use; the patient's name.</summary>
    private async Task<string> RestrictAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var patients = scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Patient>().IgnoreQueryFilters().Where(p => p.Id == patientId);
        (await patients.ExecuteUpdateAsync(s => s.SetProperty(p => p.IsVip, true), Ct)).ShouldBe(1);
        return await patients.Select(p => p.FullName).SingleAsync(Ct);
    }

    /// <summary>What the PHI access audit says was done with the patient's record.</summary>
    private async Task<List<string>> AccessesAsync(Guid patientId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
            .Where(e => e.PatientId == patientId && e.Action == "patient.accessed")
            .Select(e => e.Summary ?? string.Empty)
            .ToListAsync(Ct);
    }

    private async Task<PatientCreated> PatientAsync(string firstName, string lastName)
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        return await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mr.", FirstName: TestPatients.FirstName(firstName), MiddleName: null, LastName: lastName + Letters(8), Gender: Gender.Male,
            DateOfBirth: new DateOnly(1970, 1, 1).AddDays(Random.Shared.Next(365 * 20)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null,
            BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null, AbhaNumber: null,
            AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false));
    }

    private Task<ServiceItemDto> ServiceAsync(ApiClient admin, ServiceCategory category, decimal price) =>
        server.CreateServiceAsync(admin, new SaveServiceItemRequest(
            $"SV-{Letters(8)}", "Executive health check-up", null, category, null, price, 0m, null, true, false, null, true, null));

    /// <summary>A health check-up of the patient that a company pays for in full, finalized.</summary>
    private async Task<BillDetail> CompanyBillAsync(ApiClient admin, Guid patientId)
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var billing = await server.SignInAsync(Users.Billing);
        var service = await ServiceAsync(admin, ServiceCategory.HealthCheckup, 5_000m);
        var company = await server.CreatePayerAsync(admin, new SavePayerRequest(
            $"CO{Letters(8).ToUpperInvariant()}", $"Kaveri Textiles {Letters(6).ToUpperInvariant()} Ltd", PayerCategory.Corporate, "Ravi Kumar", "9876543210",
            null, "22 Avinashi Road, Coimbatore, Tamil Nadu 641018", null, null, CreditDays: 30, DefaultCoPayPercent: 0m, PortalUrl: null,
            IsActive: true, Notes: null, Version: null));
        await server.VerifiedPolicyAsync(patientId, company.Id, 0m);
        var visit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", new CreateVisitRequest(
            patientId, VisitType.HealthCheckup, null, null, null, PayerType.Corporate, company.Id, ReferralSource.Corporate, null, null, false, null, null,
            TokenPriority.Normal, IssueToken: false, NotifyPatient: false));
        await billing.PostAsync<ChargeDto>("/api/v1/billing/charges", new PostChargeRequest(patientId, visit.Id, null, service.Id, 1m, null, null, null, null, null));
        var draft = await billing.PostAsync<BillDetail>(Bills, new CreateBillRequest(visit.Id, null, null));
        var bill = await billing.PostAsync<BillDetail>($"{Bills}/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
        bill.PayerAmount.ShouldBeGreaterThan(0m);
        return bill;
    }

    private static string Letters(int count) => new(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))).ToArray());

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));
}
