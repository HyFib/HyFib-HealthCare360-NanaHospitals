using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Insurance;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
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
    private const string Cellulitis = "L03.1 Cellulitis of other parts of limb (right leg)";

    /// <summary>The US edition's code for cellulitis of the right leg, which the WHO's ICD-10 codes as L03.1.</summary>
    private const string UsCellulitis = "L03.115 Cellulitis of right lower limb";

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

    /// <summary>A new patient with a verified policy of the STAR insurer.</summary>
    private async Task<(Guid PatientId, Guid PolicyId)> PolicyAsync()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var billing = await server.SignInAsync(Users.Billing);
        var insurer = (await billing.GetAsync<List<PayerListItem>>("/api/v1/insurance/payers")).Single(p => p.Code == "STAR");
        var patientId = (await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mr.", FirstName: TestPatients.FirstName("Murugan"), MiddleName: null, LastName: "Coded" + Letters(8), Gender: Gender.Male,
            DateOfBirth: new DateOnly(1970, 1, 1).AddDays(Random.Shared.Next(365 * 20)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null,
            BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null,
            AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false))).Id;
        return (patientId, (await server.VerifiedPolicyAsync(patientId, insurer.Id)).Id);
    }

    private static string Letters(int count) => new([.. Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26)))]);

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));
}
