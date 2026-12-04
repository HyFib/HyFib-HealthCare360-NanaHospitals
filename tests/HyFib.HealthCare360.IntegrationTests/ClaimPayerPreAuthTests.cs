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
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A claim is its bill's payer's. It takes the pre-authorisation its bill names, and the TPA, codes and documents that come
/// with it, only when that pre-auth is the payer's, under the bill's policy. A stay's bill finalized before its pre-auth was
/// matched to its payer can name the pre-auth of the insurer the stay had before: a claim raised on it takes none of that
/// insurer's.
/// </summary>
public sealed class ClaimPayerPreAuthTests(HospitalServer server)
{
    private const string Claims = "/api/v1/insurance/claims";
    private const string Diagnosis = "S82.201A Fracture of the shaft of the right tibia";
    private const string Procedure = "Closed reduction and plaster cast of the right leg";

    private static readonly Guid Document = Guid.NewGuid();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_claim_takes_no_pre_auth_tpa_codes_or_documents_of_a_former_insurer()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var tpa = await server.CreatePayerAsync(admin, Payer(PayerCategory.Tpa, "Medi Assist"));
        var former = await server.CreatePayerAsync(admin, Payer(PayerCategory.Insurer, "Kaveri General Insurance"));
        var (bill, policy) = await CompanyBillAsync();

        // The patient's former insurer approved a pre-auth through its TPA, and the bill names it, as one finalized before a
        // stay's pre-auth was matched to its payer could.
        var formerPolicy = await PolicyAsync(bill.PatientId, former.Id, tpa.Id);
        await NamePreAuthAsync(bill, former.Id, formerPolicy.Id, tpa.Id);

        var claim = await RaiseAsync(bill);
        (claim.PayerId, claim.PolicyId, claim.PreAuthorizationId, claim.TpaId).ShouldBe((bill.PayerId!.Value, (Guid?)policy.Id, (Guid?)null, (Guid?)null));
        (claim.DiagnosisCodes, claim.ProcedureCodes).ShouldBe(((string?)null, (string?)null));
        claim.DocumentFileIds.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_claim_takes_its_payers_own_pre_auth_with_its_tpa_codes_and_documents()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var tpa = await server.CreatePayerAsync(admin, Payer(PayerCategory.Tpa, "Vidal Health"));
        var (bill, policy) = await CompanyBillAsync();
        var preAuthId = await NamePreAuthAsync(bill, bill.PayerId!.Value, policy.Id, tpa.Id);

        var claim = await RaiseAsync(bill);
        (claim.PolicyId, claim.PreAuthorizationId, claim.TpaId).ShouldBe(((Guid?)policy.Id, (Guid?)preAuthId, (Guid?)tpa.Id));
        (claim.DiagnosisCodes, claim.ProcedureCodes).ShouldBe(((string?)Diagnosis, (string?)Procedure));
        claim.DocumentFileIds.ShouldHaveSingleItem().ShouldBe(Document);
    }

    private async Task<ClaimDetail> RaiseAsync(BillDetail bill)
    {
        var desk = await server.SignInAsync(Users.InsuranceDesk);
        using var created = await desk.SendRawAsync(HttpMethod.Post, Claims, new CreateClaimRequest(bill.Id, null, null, null, null, null));
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        var id = (await created.Content.ReadFromJsonAsync<JsonObject>(ApiClient.Json, Ct))!["id"]!.GetValue<Guid>();
        return await desk.GetAsync<ClaimDetail>($"{Claims}/{id}");
    }

    /// <summary>
    /// Makes the final <paramref name="bill"/> name an approved pre-auth of <paramref name="payerId"/> under
    /// <paramref name="policyId"/>, through <paramref name="tpaId"/>, with its codes and a document: written to the database,
    /// as a bill finalized before a stay's pre-auth was matched to its payer came to name one.
    /// </summary>
    private async Task<Guid> NamePreAuthAsync(BillDetail bill, Guid payerId, Guid policyId, Guid tpaId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var approvedAt = DateTimeOffset.UtcNow.AddHours(-2);
        var preAuth = new PreAuthorization
        {
            FacilityId = bill.FacilityId,
            Number = "IT" + Digits(10),
            PatientId = bill.PatientId,
            VisitId = bill.VisitId,
            PolicyId = policyId,
            PayerId = payerId,
            TpaId = tpaId,
            RequestedAmount = bill.PayerAmount,
            DiagnosisCodes = Diagnosis,
            LegacyProcedureText = Procedure,
            DocumentFileIds = [Document],
            Status = PreAuthStatus.Approved,
            ApprovedAmount = bill.PayerAmount,
            ApprovalReference = "PA-" + Digits(8),
            SubmittedAt = approvedAt.AddHours(-1),
            ApprovedAt = approvedAt,
        };
        db.Add(preAuth);
        await db.SaveChangesAsync(Ct);
        (await db.Set<Bill>().IgnoreQueryFilters().Where(b => b.Id == bill.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.PreAuthorizationId, (Guid?)preAuth.Id), Ct)).ShouldBe(1);
        return preAuth.Id;
    }

    /// <summary>The patient's policy with <paramref name="payerId"/>, its claims handled by <paramref name="tpaId"/>.</summary>
    private async Task<PolicyDto> PolicyAsync(Guid patientId, Guid payerId, Guid tpaId)
    {
        var billing = await server.SignInAsync(Users.Billing);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        return await billing.PostAsync<PolicyDto>("/api/v1/insurance/policies", new SavePolicyRequest(
            patientId, payerId, tpaId, "POL-" + Digits(10), null, null, null, today.AddYears(-1), today.AddYears(1), 300_000m, 0m,
            IsActive: true, CardFileId: null, Notes: null, Version: null));
    }

    /// <summary>A health check-up a company pays for in full (no co-pay), finalized, and the patient's policy with the company.</summary>
    private async Task<(BillDetail Bill, PolicyDto Policy)> CompanyBillAsync()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var billing = await server.SignInAsync(Users.Billing);
        var service = await server.CreateServiceAsync(admin, new SaveServiceItemRequest(
            $"SV-{Letters(8)}", "Executive health check-up", null, ServiceCategory.HealthCheckup, null, 6_000m, 0m, null, true, false, null, true, null));
        var company = await server.CreatePayerAsync(admin, Payer(PayerCategory.Corporate, "Kaveri Textiles Ltd"));
        var patient = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mr.", FirstName: TestPatients.FirstName("Suresh"), MiddleName: null, LastName: "PreAuth" + Letters(8), Gender: Gender.Male,
            DateOfBirth: new DateOnly(1975, 1, 1).AddDays(Random.Shared.Next(365 * 20)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null,
            BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null, AbhaNumber: null,
            AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false));
        var policy = await server.VerifiedPolicyAsync(patient.Id, company.Id, 0m);
        var visit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", new CreateVisitRequest(
            patient.Id, VisitType.HealthCheckup, null, null, null, PayerType.Corporate, company.Id, ReferralSource.Corporate, null, null, false, null, null,
            TokenPriority.Normal, IssueToken: false, NotifyPatient: false));
        await billing.PostAsync<ChargeDto>("/api/v1/billing/charges", new PostChargeRequest(patient.Id, visit.Id, null, service.Id, 1m, null, null, null, null, null));
        var draft = await billing.PostAsync<BillDetail>("/api/v1/billing/bills", new CreateBillRequest(visit.Id, null, null));
        var bill = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
        (bill.PayerId, bill.PolicyId, bill.PreAuthorizationId, bill.PatientAmount).ShouldBe(((Guid?)company.Id, (Guid?)policy.Id, (Guid?)null, 0m));
        return (bill, policy);
    }

    private static SavePayerRequest Payer(PayerCategory category, string name) => new(
        $"{category.ToString()[..2].ToUpperInvariant()}{Letters(8).ToUpperInvariant()}", $"{name} {Letters(6).ToUpperInvariant()}", category, "Ravi Kumar",
        "9876543210", null, "22 Avinashi Road, Coimbatore, Tamil Nadu 641018", null, null, CreditDays: 30, DefaultCoPayPercent: 0m, PortalUrl: null,
        IsActive: true, Notes: null, Version: null);

    private static string Letters(int count) => new(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))).ToArray());

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));
}
