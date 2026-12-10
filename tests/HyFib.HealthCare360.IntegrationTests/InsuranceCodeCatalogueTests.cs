using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
/// The diagnosis codes the insurance desk adds to a pre-authorisation or a claim, and a claim's procedure codes, are of the
/// hospital's catalogues, as the codes Medical records' coding saves are (gap G15 of
/// <c>docs/design/insurance-claim-documents.md</c>), so that a claim's primary code can be the discharge summary's (check C7).
/// A code that is not is refused, naming it, and nothing is saved. Codes of the catalogues save as before, and a record saved
/// before the check keeps the codes it has.
/// </summary>
public sealed class InsuranceCodeCatalogueTests(HospitalServer server)
{
    private const string PreAuths = "/api/v1/insurance/preauths";
    private const string Claims = "/api/v1/insurance/claims";
    private const string Cellulitis = "L03.1 Cellulitis of other parts of limb (right leg)";

    /// <summary>The US edition's code for cellulitis of the right leg, which the WHO's ICD-10 codes as L03.1.</summary>
    private const string UsCellulitis = "L03.115 Cellulitis of right lower limb";

    private const string CheckUp = "Z00.0 General medical examination; E78.5 Hyperlipidaemia, unspecified";
    private const string CheckUpProcedures = "4A02X4Z Electrocardiogram; BW03ZZZ Chest X-ray; BW40ZZZ Ultrasonography of abdomen";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_pre_authorisation_is_refused_a_diagnosis_code_that_is_not_in_the_ICD_catalogue()
    {
        var desk = await server.SignInAsync(Users.InsuranceDesk);
        var (patientId, policyId) = await PolicyAsync();

        // The US edition's code is refused with the WHO code Medical records would code it as; nothing is saved.
        await RefusedAsync(desk, HttpMethod.Post, PreAuths, PreAuth(policyId, UsCellulitis, null),
            "diagnosisCodes", "L03.115 is not in the hospital's ICD catalogue. Did you mean L03.1 Cellulitis of other parts of limb?");
        (await desk.GetAsync<PagedResult<PreAuthListItem>>($"{PreAuths}?patientId={patientId}")).Items.ShouldBeEmpty();

        // The catalogue's code saves as before.
        var id = (await desk.PostAsync<JsonElement>(PreAuths, PreAuth(policyId, Cellulitis, null))).GetProperty("id").GetGuid();
        var saved = await desk.GetAsync<PreAuthDetail>($"{PreAuths}/{id}");
        saved.DiagnosisCodes.ShouldBe(Cellulitis);

        // An edit is checked too: a category with subdivisions is refused, and the request keeps its codes.
        await RefusedAsync(desk, HttpMethod.Put, $"{PreAuths}/{id}", PreAuth(policyId, $"{Cellulitis}; E11 Type 2 diabetes mellitus", saved.Version),
            "diagnosisCodes", "E11 is a category with subdivisions; choose the specific code.");
        (await desk.GetAsync<PreAuthDetail>($"{PreAuths}/{id}")).DiagnosisCodes.ShouldBe(Cellulitis);

        const string withDiabetes = $"{Cellulitis}; E11.9 Type 2 diabetes mellitus without complications";
        await desk.PutAsync($"{PreAuths}/{id}", PreAuth(policyId, withDiabetes, saved.Version));
        (await desk.GetAsync<PreAuthDetail>($"{PreAuths}/{id}")).DiagnosisCodes.ShouldBe(withDiabetes);
    }

    [Fact]
    public async Task A_pre_authorisation_saved_before_the_check_keeps_the_codes_it_has()
    {
        var desk = await server.SignInAsync(Users.InsuranceDesk);
        var (_, policyId) = await PolicyAsync();
        var id = (await desk.PostAsync<JsonElement>(PreAuths, PreAuth(policyId, Cellulitis, null))).GetProperty("id").GetGuid();

        // As a request saved before the check could be: with the US edition's code, written to the database.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PreAuthorization>().Where(p => p.Id == id)
                .ExecuteUpdateAsync(p => p.SetProperty(x => x.DiagnosisCodes, UsCellulitis), Ct)).ShouldBe(1);
        }

        // It saves again with that code, as it is or beside a code of the catalogue.
        var saved = await desk.GetAsync<PreAuthDetail>($"{PreAuths}/{id}");
        await desk.PutAsync($"{PreAuths}/{id}", PreAuth(policyId, UsCellulitis, saved.Version) with { RequestedAmount = 45_000m });
        saved = await desk.GetAsync<PreAuthDetail>($"{PreAuths}/{id}");
        (saved.DiagnosisCodes, saved.RequestedAmount).ShouldBe((UsCellulitis, 45_000m));

        // A code it did not have is checked.
        await RefusedAsync(desk, HttpMethod.Put, $"{PreAuths}/{id}", PreAuth(policyId, $"{UsCellulitis}; L03.116 Cellulitis of left lower limb", saved.Version),
            "diagnosisCodes", "L03.116 is not in the hospital's ICD catalogue. Did you mean L03.1 Cellulitis of other parts of limb?");

        const string withHypertension = $"{UsCellulitis}; I10 Essential (primary) hypertension";
        await desk.PutAsync($"{PreAuths}/{id}", PreAuth(policyId, withHypertension, saved.Version));
        (await desk.GetAsync<PreAuthDetail>($"{PreAuths}/{id}")).DiagnosisCodes.ShouldBe(withHypertension);
    }

    [Fact]
    public async Task A_claim_is_refused_codes_that_are_not_in_the_catalogues_when_raised_or_recoded()
    {
        var billId = await CompanyBillAsync();
        var desk = await server.SignInAsync(Users.InsuranceDesk);

        // A US edition diagnosis code, and a CPT procedure code, are refused naming the code.
        await RefusedAsync(desk, HttpMethod.Post, Claims, NewClaim(billId, "Z00.0 General medical examination; E78.00 Pure hypercholesterolemia, unspecified", CheckUpProcedures),
            "diagnosisCodes", "E78.00 is not in the hospital's ICD catalogue. Did you mean E78.0 Pure hypercholesterolaemia?");
        await RefusedAsync(desk, HttpMethod.Post, Claims, NewClaim(billId, CheckUp, "4A02X4Z Electrocardiogram; 71046 Chest X-ray, 2 views"),
            "procedureCodes", "71046 is not an ICD-10-PCS code of the hospital's procedure catalogue or a procedure of the PM-JAY HBP master.");

        // Codes of the catalogues raise the claim as before: the refused requests raised none, or the bill would have its claim.
        var id = (await desk.PostAsync<JsonElement>(Claims, NewClaim(billId, CheckUp, CheckUpProcedures))).GetProperty("id").GetGuid();
        var claim = await desk.GetAsync<ClaimDetail>($"{Claims}/{id}");
        (claim.DiagnosisCodes, claim.ProcedureCodes).ShouldBe(((string?)CheckUp, (string?)CheckUpProcedures));

        // Recoding is checked the same way, and a refused change leaves the claim's codes as they were.
        await RefusedAsync(desk, HttpMethod.Put, $"{Claims}/{id}/coding", Coding(claim, $"{CheckUp}; E11 Non-insulin-dependent diabetes mellitus", CheckUpProcedures),
            "diagnosisCodes", "E11 is a category with subdivisions; choose the specific code.");
        await RefusedAsync(desk, HttpMethod.Put, $"{Claims}/{id}/coding", Coding(claim, CheckUp, $"{CheckUpProcedures}; 0ZZZZZZ Treadmill test"),
            "procedureCodes", "0ZZZZZZ is not an ICD-10-PCS code of the hospital's procedure catalogue or a procedure of the PM-JAY HBP master.");
        claim = await desk.GetAsync<ClaimDetail>($"{Claims}/{id}");
        (claim.DiagnosisCodes, claim.ProcedureCodes).ShouldBe(((string?)CheckUp, (string?)CheckUpProcedures));

        // A procedure of the PM-JAY HBP master is a claim's procedure too, as it is a pre-authorisation's.
        var hbp = await HbpProcedureAsync();
        const string withDiabetes = $"{CheckUp}; E11.9 Non-insulin-dependent diabetes mellitus without complications";
        var withPackage = $"{CheckUpProcedures}; {hbp} Executive health check-up package (test)";
        await desk.PutAsync($"{Claims}/{id}/coding", Coding(claim, withDiabetes, withPackage));
        claim = await desk.GetAsync<ClaimDetail>($"{Claims}/{id}");
        (claim.DiagnosisCodes, claim.ProcedureCodes).ShouldBe(((string?)withDiabetes, (string?)withPackage));
    }

    [Fact]
    public async Task A_claim_saved_before_the_check_keeps_the_codes_it_has()
    {
        var billId = await CompanyBillAsync();
        var desk = await server.SignInAsync(Users.InsuranceDesk);
        var id = (await desk.PostAsync<JsonElement>(Claims, NewClaim(billId, CheckUp, CheckUpProcedures))).GetProperty("id").GetGuid();

        // As a claim saved before the check could be: a US edition code, and procedures typed without codes.
        const string diagnoses = "Z00.00 Encounter for general adult medical examination without abnormal findings";
        const string procedures = "ECG, chest X-ray and ultrasound of the abdomen";
        await using (var scope = server.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<InsuranceClaim>().IgnoreQueryFilters().Where(c => c.Id == id)
                .ExecuteUpdateAsync(c => c.SetProperty(x => x.DiagnosisCodes, diagnoses).SetProperty(x => x.ProcedureCodes, procedures), Ct)).ShouldBe(1);
        }

        // It saves again with them: as they are, with the insurer's reference, and beside a code of the catalogue.
        var claim = await desk.GetAsync<ClaimDetail>($"{Claims}/{id}");
        var reference = "CLM-" + Digits(8);
        await desk.PutAsync($"{Claims}/{id}/coding", new UpdateClaimCodingRequest(diagnoses, procedures, null, reference, claim.Version));
        claim = await desk.GetAsync<ClaimDetail>($"{Claims}/{id}");
        (claim.DiagnosisCodes, claim.ProcedureCodes, claim.PayerClaimReference).ShouldBe(((string?)diagnoses, (string?)procedures, (string?)reference));

        // A code it did not have is checked.
        await RefusedAsync(desk, HttpMethod.Put, $"{Claims}/{id}/coding", Coding(claim, $"{diagnoses}; E78.00 Pure hypercholesterolemia, unspecified", procedures),
            "diagnosisCodes", "E78.00 is not in the hospital's ICD catalogue. Did you mean E78.0 Pure hypercholesterolaemia?");

        const string withLipids = $"{diagnoses}; E78.5 Hyperlipidaemia, unspecified";
        await desk.PutAsync($"{Claims}/{id}/coding", Coding(claim, withLipids, procedures));
        claim = await desk.GetAsync<ClaimDetail>($"{Claims}/{id}");
        (claim.DiagnosisCodes, claim.ProcedureCodes).ShouldBe(((string?)withLipids, (string?)procedures));
    }

    /// <summary>Refused as a field of the form (400), with <paramref name="message"/> under <paramref name="field"/>.</summary>
    private static async Task RefusedAsync(ApiClient client, HttpMethod method, string path, object body, string field, string message)
    {
        using var response = await client.SendRawAsync(method, path, body);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, problem.ToString());
        problem.GetProperty("errors").GetProperty(field).EnumerateArray().Select(e => e.GetString()).ShouldBe([message]);
    }

    private static SavePreAuthRequest PreAuth(Guid policyId, string diagnosisCodes, uint? version) => new(
        policyId, null, null, 40_000m, diagnosisCodes, null, "Cellulitis of the right leg; IV antibiotics and limb elevation.", 3, null, version);

    private static CreateClaimRequest NewClaim(Guid billId, string? diagnosisCodes, string? procedureCodes) =>
        new(billId, null, diagnosisCodes, procedureCodes, null, null);

    private static UpdateClaimCodingRequest Coding(ClaimDetail claim, string? diagnosisCodes, string? procedureCodes) =>
        new(diagnosisCodes, procedureCodes, null, null, claim.Version);

    /// <summary>An active procedure of the HBP master, this test's own, written to the master directly.</summary>
    private async Task<string> HbpProcedureAsync()
    {
        var code = $"{new string([.. Enumerable.Range(0, 2).Select(_ => (char)('Q' + Random.Shared.Next(8)))])}{Random.Shared.Next(100, 999)}A";
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        db.Add(new HbpProcedure
        {
            Code = code,
            PackageCode = code[..5],
            SpecialtyCode = code[..2],
            ProcedureName = "Executive health check-up package (test)",
            Rate = 6_000m,
            MasterVersion = "HBP test",
            IsActive = true,
        });
        await db.SaveChangesAsync(Ct);
        return code;
    }

    /// <summary>An executive health check-up a company pays for in full, its bill finalized: the bill a claim is raised on.</summary>
    private async Task<Guid> CompanyBillAsync()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var billing = await server.SignInAsync(Users.Billing);
        var service = await server.CreateServiceAsync(admin, new SaveServiceItemRequest(
            $"SV-{Letters(8)}", "Executive health check-up", null, ServiceCategory.HealthCheckup, null, 6_000m, 0m, null, true, false, null, true, null));
        var company = await server.CreatePayerAsync(admin, new SavePayerRequest(
            $"CO{Letters(8).ToUpperInvariant()}", $"Kaveri Textiles {Letters(6).ToUpperInvariant()} Ltd", PayerCategory.Corporate, "Ravi Kumar", "9876543210",
            null, "22 Avinashi Road, Coimbatore, Tamil Nadu 641018", null, null, CreditDays: 30, DefaultCoPayPercent: 0m, PortalUrl: null,
            IsActive: true, Notes: null, Version: null));
        var patientId = await PatientAsync(frontOffice, "Senthil");
        await server.VerifiedPolicyAsync(patientId, company.Id, 0m);
        var visit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", new CreateVisitRequest(
            patientId, VisitType.HealthCheckup, null, null, null, PayerType.Corporate, company.Id, ReferralSource.Corporate, null, null, false, null, null,
            TokenPriority.Normal, IssueToken: false, NotifyPatient: false));
        await billing.PostAsync<ChargeDto>("/api/v1/billing/charges", new PostChargeRequest(patientId, visit.Id, null, service.Id, 1m, null, null, null, null, null));
        var draft = await billing.PostAsync<BillDetail>("/api/v1/billing/bills", new CreateBillRequest(visit.Id, null, null));
        var bill = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
        bill.PayerAmount.ShouldBeGreaterThan(0m);
        return bill.Id;
    }

    /// <summary>A new patient with a verified policy of the STAR insurer.</summary>
    private async Task<(Guid PatientId, Guid PolicyId)> PolicyAsync()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var billing = await server.SignInAsync(Users.Billing);
        var insurer = (await billing.GetAsync<List<PayerListItem>>("/api/v1/insurance/payers")).Single(p => p.Code == "STAR");
        var patientId = await PatientAsync(frontOffice, "Murugan");
        return (patientId, (await server.VerifiedPolicyAsync(patientId, insurer.Id)).Id);
    }

    /// <summary>A new patient; the random surname, date of birth and mobile number keep the duplicate check quiet.</summary>
    private static async Task<Guid> PatientAsync(ApiClient frontOffice, string firstName) =>
        (await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mr.", FirstName: TestPatients.FirstName(firstName), MiddleName: null, LastName: "Coded" + Letters(8), Gender: Gender.Male,
            DateOfBirth: new DateOnly(1970, 1, 1).AddDays(Random.Shared.Next(365 * 20)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null,
            BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null,
            AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false))).Id;

    private static string Letters(int count) => new([.. Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26)))]);

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));
}
