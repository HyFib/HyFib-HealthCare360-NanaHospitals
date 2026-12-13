using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Billing.Features.Insurance;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.MedicalRecords;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The diagnosis codes the insurance desk adds to a pre-authorisation or a claim, and a claim's procedure codes, are of the
/// hospital's catalogues, as the codes Medical records' coding saves are (gap G15 of
/// <c>docs/design/insurance-claim-documents.md</c>), so that a claim's primary code can be the discharge summary's (check C7).
/// A code that is not is refused, naming it, and nothing is saved. Codes of the catalogues save as before, and a record saved
/// before the check keeps the codes it has. The judge is Medical records' own coding: what it takes, the desk takes.
/// </summary>
public sealed class InsuranceCodeCatalogueTests(HospitalServer server)
{
    private const string PreAuths = "/api/v1/insurance/preauths";
    private const string Claims = "/api/v1/insurance/claims";
    private const string Codings = "/api/v1/mrd/codings";
    private const string Cellulitis = "L03.1 Cellulitis of other parts of limb (right leg)";

    /// <summary>The US edition's code for cellulitis of the right leg, which the WHO's ICD-10 codes as L03.1.</summary>
    private const string UsCellulitis = "L03.115 Cellulitis of right lower limb";

    private const string CheckUp = "Z00.0 General medical examination; E78.5 Hyperlipidaemia, unspecified";
    private const string CheckUpProcedures = "4A02X4Z Electrocardiogram; BW03ZZZ Chest X-ray; BW40ZZZ Ultrasonography of abdomen";

    /// <summary>The title of this test's ICD-11 code, with a semicolon of its own, as Medical records may give a title.</summary>
    private const string Icd11Title = "Test condition (ICD-11); unspecified";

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
            "procedureCodes", "71046 is not in the hospital's procedure catalogue or the PM-JAY HBP master.");

        // Codes of the catalogues raise the claim as before: the refused requests raised none, or the bill would have its claim.
        var id = (await desk.PostAsync<JsonElement>(Claims, NewClaim(billId, CheckUp, CheckUpProcedures))).GetProperty("id").GetGuid();
        var claim = await desk.GetAsync<ClaimDetail>($"{Claims}/{id}");
        (claim.DiagnosisCodes, claim.ProcedureCodes).ShouldBe(((string?)CheckUp, (string?)CheckUpProcedures));

        // Recoding is checked the same way, and a refused change leaves the claim's codes as they were.
        await RefusedAsync(desk, HttpMethod.Put, $"{Claims}/{id}/coding", Coding(claim, $"{CheckUp}; E11 Non-insulin-dependent diabetes mellitus", CheckUpProcedures),
            "diagnosisCodes", "E11 is a category with subdivisions; choose the specific code.");
        await RefusedAsync(desk, HttpMethod.Put, $"{Claims}/{id}/coding", Coding(claim, CheckUp, $"{CheckUpProcedures}; 0ZZZZZZ Treadmill test"),
            "procedureCodes", "0ZZZZZZ is not in the hospital's procedure catalogue or the PM-JAY HBP master.");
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

    /// <summary>
    /// The claim screen's "Use these codes" puts Medical records' verified coding on the claim, each code with its catalogue
    /// title. A title with a semicolon of its own cuts its entry in two, the rest starting with no code: the claim takes it
    /// with the coding all the same. An entry with no code that the desk adds is still refused.
    /// </summary>
    [Fact]
    public async Task A_claim_takes_medical_records_verified_coding_though_a_title_has_a_semicolon()
    {
        await using var restore = await CatalogueState.TakeAsync(server);
        var mrd = await server.SignInAsync(Users.MrdOfficer);
        var desk = await server.SignInAsync(Users.InsuranceDesk);
        var probe = await ProbeCodesAsync(mrd);
        try
        {
            var (id, patientId, visitId) = await CheckUpClaimAsync();
            await VerifiedCodingAsync(mrd, patientId, visitId,
            [
                new(CodingEntryKind.Diagnosis, "Z00.0", IsPrimary: true),
                new(CodingEntryKind.Diagnosis, probe.Icd11, IsPrimary: false),
                new(CodingEntryKind.Procedure, "4A02X4Z", IsPrimary: false),
            ]);

            var claim = await desk.GetAsync<ClaimDetail>($"{Claims}/{id}");
            var verified = claim.VerifiedCoding.ShouldNotBeNull();
            verified.DiagnosisCodes.ShouldNotBeNull().ShouldEndWith($"; {probe.Icd11} {Icd11Title}");
            await desk.PutAsync($"{Claims}/{id}/coding", Coding(claim, verified.DiagnosisCodes, verified.ProcedureCodes));
            claim = await desk.GetAsync<ClaimDetail>($"{Claims}/{id}");
            (claim.DiagnosisCodes, claim.ProcedureCodes).ShouldBe((verified.DiagnosisCodes, verified.ProcedureCodes));

            await RefusedAsync(desk, HttpMethod.Put, $"{Claims}/{id}/coding", Coding(claim, $"{verified.DiagnosisCodes}; Obesity", verified.ProcedureCodes),
                "diagnosisCodes",
                "\"Obesity\" does not start with an ICD-10 code. Write each diagnosis as its code and description, as in \"K35.8 Acute appendicitis\", and separate them with \";\".");
        }
        finally
        {
            await RemoveProbeCodesAsync(probe);
        }
    }

    /// <summary>
    /// Each probe is coded by Medical records and saved by the insurance desk: its diagnoses on a pre-authorisation, its
    /// procedures on a claim. Both take it, or both refuse it naming the code: a code of the catalogue in any case, of ICD-10
    /// or ICD-11, or of another procedure system Medical records added; not a code the catalogue lacks (another edition's,
    /// or one typed without its dot), one no longer in use, a category with subdivisions, or an asterisk code as the primary
    /// diagnosis. (A claim also takes the PM-JAY HBP master's procedures, from its pre-authorisation, which Medical records
    /// do not code.)
    /// </summary>
    [Fact]
    public async Task The_desk_takes_the_codes_medical_records_coding_takes_and_refuses_the_others()
    {
        await using var restore = await CatalogueState.TakeAsync(server);
        var mrd = await server.SignInAsync(Users.MrdOfficer);
        var desk = await server.SignInAsync(Users.InsuranceDesk);
        var probe = await ProbeCodesAsync(mrd);
        try
        {
            var (patientId, policyId) = await PolicyAsync();
            (string[] Codes, string Named, bool Taken)[] diagnoses =
            [
                (["L03.1"], "L03.1", true),
                (["l03.1"], "L03.1", true),
                ([probe.Icd11], probe.Icd11, true),
                (["L03.1", probe.Asterisk], probe.Asterisk, true),
                (["L03.115"], "L03.115", false),
                (["K358"], "K358", false),
                (["E11"], "E11", false),
                ([probe.SwitchedOffDiagnosis], probe.SwitchedOffDiagnosis, false),
                ([probe.Asterisk, "L03.1"], probe.Asterisk, false),
            ];
            foreach (var (codes, named, taken) in diagnoses)
            {
                CodingLineRequest[] lines = [.. codes.Select((c, i) => new CodingLineRequest(CodingEntryKind.Diagnosis, c, IsPrimary: i == 0))];
                var text = string.Join("; ", codes.Select(c => $"{c} Test diagnosis"));
                (await CodedAsync(mrd, patientId, lines, named), await TakenAsync(desk, HttpMethod.Post, PreAuths, PreAuth(policyId, text, null), named))
                    .ShouldBe((taken, taken), text);
            }

            var billId = await CompanyBillAsync();
            var claimId = (await desk.PostAsync<JsonElement>(Claims, NewClaim(billId, CheckUp, null))).GetProperty("id").GetGuid();
            (string Code, bool Taken)[] procedures =
            [
                ("0ZZZZZZ", false),
                (probe.SwitchedOffProcedure, false),
                (probe.OtherSystem, true),
                ("4A02X4Z", true),
            ];
            foreach (var (code, taken) in procedures)
            {
                CodingLineRequest[] lines = [new(CodingEntryKind.Diagnosis, "Z00.0", IsPrimary: true), new(CodingEntryKind.Procedure, code, IsPrimary: false)];
                var claim = await desk.GetAsync<ClaimDetail>($"{Claims}/{claimId}");
                var recoding = Coding(claim, CheckUp, $"{code} Test procedure");
                (await CodedAsync(mrd, patientId, lines, code), await TakenAsync(desk, HttpMethod.Put, $"{Claims}/{claimId}/coding", recoding, code))
                    .ShouldBe((taken, taken), code);
            }
        }
        finally
        {
            await RemoveProbeCodesAsync(probe);
        }
    }

    /// <summary>
    /// The read-only query the TPA desk runs for records saved before the check
    /// (<c>docs/design/insurance-claim-documents/codes-outside-the-catalogues.sql</c>) lists each code of an open record that
    /// the desk could not type today, as the server reads and judges it, with the nearest WHO code for one the catalogue
    /// lacks. It leaves out what the server keeps (what a claim's episode's verified coding holds: its codes, and the rest
    /// of a title cut at its semicolon), closed records, and records whose codes are all in the catalogues.
    /// </summary>
    [Fact]
    public async Task The_query_for_records_saved_before_the_check_lists_the_codes_the_desk_could_not_type_today()
    {
        await using var restore = await CatalogueState.TakeAsync(server);
        var mrd = await server.SignInAsync(Users.MrdOfficer);
        var desk = await server.SignInAsync(Users.InsuranceDesk);
        var probe = await ProbeCodesAsync(mrd);
        try
        {
            // Pre-authorisations saved with the catalogue's code, then given texts they could have had before the check.
            var (_, policyId) = await PolicyAsync();
            async Task<string> PreAuthSavedAsync(string diagnoses, PreAuthStatus status)
            {
                var id = (await desk.PostAsync<JsonElement>(PreAuths, PreAuth(policyId, Cellulitis, null))).GetProperty("id").GetGuid();
                await using var scope = server.Services.CreateAsyncScope();
                (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PreAuthorization>().Where(p => p.Id == id)
                    .ExecuteUpdateAsync(p => p.SetProperty(x => x.DiagnosisCodes, diagnoses).SetProperty(x => x.Status, status), Ct)).ShouldBe(1);
                return (await desk.GetAsync<PreAuthDetail>($"{PreAuths}/{id}")).Number;
            }

            var mixed = await PreAuthSavedAsync(
                $"• {UsCellulitis}, K358 Acute appendicitis; Hypertension\n2. E11 Type 2 diabetes mellitus; {probe.SwitchedOffDiagnosis} Test condition",
                PreAuthStatus.Submitted);
            var asteriskFirst = await PreAuthSavedAsync($"{probe.Asterisk} Test manifestation; {Cellulitis}", PreAuthStatus.Draft);
            var inCatalogue = await PreAuthSavedAsync($"{Cellulitis}, I10 Essential (primary) hypertension", PreAuthStatus.Approved);
            var rejected = await PreAuthSavedAsync(UsCellulitis, PreAuthStatus.Rejected);

            // A claim on a check-up Medical records coded and verified, two of whose codes were switched off since: it keeps
            // those, and the rest of their title cut at its semicolon. Beside them, a diagnosis typed without a code, a code
            // of another edition, a CPT code and a procedure switched off before it was coded.
            var (claim, patientId, visitId) = await ClaimSavedAsync(
                $"{CheckUp}; {probe.Icd11} {Icd11Title}; Obesity; E78.00 Pure hypercholesterolemia",
                $"4A02X4Z Electrocardiogram; {probe.OtherSystem} Test procedure; {await HbpProcedureAsync()} Health check-up package; "
                + $"71046 Chest X-ray, 2 views; {probe.SwitchedOffProcedure} Test procedure",
                ClaimStatus.Submitted);
            await VerifiedCodingAsync(mrd, patientId, visitId,
            [
                new(CodingEntryKind.Diagnosis, "Z00.0", IsPrimary: true),
                new(CodingEntryKind.Diagnosis, probe.Icd11, IsPrimary: false),
                new(CodingEntryKind.Procedure, probe.OtherSystem, IsPrimary: false),
            ]);
            await using (var scope = server.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
                (await db.Set<IcdCode>().Where(c => c.Code == probe.Icd11).ExecuteUpdateAsync(c => c.SetProperty(x => x.IsActive, false), Ct)).ShouldBe(1);
                (await db.Set<ProcedureCode>().Where(c => c.Code == probe.OtherSystem).ExecuteUpdateAsync(c => c.SetProperty(x => x.IsActive, false), Ct)).ShouldBe(1);
            }

            var (settled, _, _) = await ClaimSavedAsync(UsCellulitis, "71046 Chest X-ray, 2 views", ClaimStatus.Settled);

            var ours = new[] { mixed, asteriskFirst, inCatalogue, rejected, claim, settled };
            (await CodesOutsideTheCataloguesAsync()).Where(r => ours.Contains(r.Number)).ShouldBe(
            [
                (mixed, "diagnoses", "L03.115", "not in the hospital's ICD catalogue", "L03.1 Cellulitis of other parts of limb"),
                (mixed, "diagnoses", "K358", "not in the hospital's ICD catalogue", "K35.8 Acute appendicitis, other and unspecified"),
                (mixed, "diagnoses", null, "does not start with a code", null),
                (mixed, "diagnoses", "E11", "a category with subdivisions", null),
                (mixed, "diagnoses", probe.SwitchedOffDiagnosis, "no longer in use in the ICD catalogue", null),
                (asteriskFirst, "diagnoses", probe.Asterisk, "an asterisk code as the primary diagnosis", null),
                (claim, "diagnoses", null, "does not start with a code", null),
                (claim, "diagnoses", "E78.00", "not in the hospital's ICD catalogue", "E78.0 Pure hypercholesterolaemia"),
                (claim, "procedures", "71046", "not in the hospital's procedure catalogue or the PM-JAY HBP master", null),
                (claim, "procedures", probe.SwitchedOffProcedure, "no longer in use in the procedure catalogue or the HBP master", null),
            ]);
        }
        finally
        {
            await RemoveProbeCodesAsync(probe);
        }
    }

    /// <summary>Refused as a field of the form (400), with <paramref name="message"/> under <paramref name="field"/>.</summary>
    private static async Task RefusedAsync(ApiClient client, HttpMethod method, string path, object body, string field, string message)
    {
        using var response = await client.SendRawAsync(method, path, body);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, problem.ToString());
        problem.GetProperty("errors").GetProperty(field).EnumerateArray().Select(e => e.GetString()).ShouldBe([message]);
    }

    /// <summary>Whether Medical records' coding takes the lines, on a new coding of the patient's.</summary>
    private static async Task<bool> CodedAsync(ApiClient mrd, Guid patientId, CodingLineRequest[] lines, string named)
    {
        var coding = await mrd.PostAsync<CodingDto>(Codings, new CreateCodingRequest(patientId, null, Guid.CreateVersion7(), null, null, null));
        return await TakenAsync(mrd, HttpMethod.Put, $"{Codings}/{coding.Id}", new SaveCodingRequest(lines, null, coding.Version), named);
    }

    /// <summary>Whether the request was taken; if not, it was refused as a field of the form (400), naming <paramref name="named"/>.</summary>
    private static async Task<bool> TakenAsync(ApiClient client, HttpMethod method, string path, object body, string named)
    {
        using var response = await client.SendRawAsync(method, path, body);
        if (response.IsSuccessStatusCode)
        {
            return true;
        }

        var problem = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, problem);
        problem.ShouldContain(named);
        return false;
    }

    /// <summary>Codes this test adds to the catalogues, as Medical records would, and removes after it.</summary>
    private sealed record ProbeCodes(string SwitchedOffDiagnosis, string Asterisk, string Icd11, string SwitchedOffProcedure, string OtherSystem);

    private async Task<ProbeCodes> ProbeCodesAsync(ApiClient mrd)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var taken = (await db.Set<IcdCode>().IgnoreQueryFilters().Select(c => c.Code).ToListAsync(Ct))
            .Concat(await db.Set<ProcedureCode>().IgnoreQueryFilters().Select(c => c.Code).ToListAsync(Ct))
            .ToHashSet(StringComparer.Ordinal);
        string Unused(Func<string> next)
        {
            var code = next();
            while (!taken.Add(code))
            {
                code = next();
            }

            return code;
        }

        char Digit() => (char)('0' + Random.Shared.Next(10));
        var probe = new ProbeCodes(
            SwitchedOffDiagnosis: Unused(() => $"U8{Digit()}.{Digit()}"),
            Asterisk: Unused(() => $"U8{Digit()}.{Digit()}"),
            Icd11: Unused(() => $"1Z{Digit()}{Digit()}"),
            SwitchedOffProcedure: Unused(() => $"0ZZ{Digit()}{Digit()}{Digit()}Z"),
            OtherSystem: Unused(() => $"8{Digit()}.{Digit()}{Digit()}"));

        // Medical records adds a code and switches it off, caches an ICD-11 code (titled with a semicolon), and adds procedures
        // of ICD-10-PCS (switched off) and of ICD-9-CM. An asterisk code comes only from an imported WHO file: it is written to the catalogue.
        await mrd.PostAsync<IcdCodeDto>("/api/v1/mrd/icd-codes", new SaveIcdCodeRequest(
            probe.SwitchedOffDiagnosis, "Test condition (switched off)", CodeReleases.Icd10, IsBillable: true, null, FromOnlineLookup: false, IsActive: false));
        await mrd.PostAsync<IcdCodeDto>("/api/v1/mrd/icd-codes", new SaveIcdCodeRequest(
            probe.Icd11, Icd11Title, CodeReleases.Icd11, IsBillable: true, null, FromOnlineLookup: false, IsActive: true));
        await mrd.PostAsync<ProcedureCodeDto>("/api/v1/mrd/procedure-codes", new SaveProcedureCodeRequest(
            probe.SwitchedOffProcedure, "Test procedure (switched off)", CodeReleases.Icd10Pcs, null, null, IsActive: false));
        await mrd.PostAsync<ProcedureCodeDto>("/api/v1/mrd/procedure-codes", new SaveProcedureCodeRequest(
            probe.OtherSystem, "Test procedure (ICD-9-CM)", "ICD-9-CM", null, null, IsActive: true));
        var asterisk = new IcdCode
        {
            Code = probe.Asterisk,
            Title = "Test manifestation in diseases classified elsewhere",
            Release = CodeReleases.Icd10,
            Usage = IcdUsage.Asterisk,
            Source = CodeSource.Import,
        };
        asterisk.RefreshSearchText();
        db.Add(asterisk);
        await db.SaveChangesAsync(Ct);
        return probe;
    }

    /// <summary>Removes the probe codes the catalogue snapshot does not put back: the ICD-11 code and the procedures.</summary>
    private async Task RemoveProbeCodesAsync(ProbeCodes probe)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await db.Set<IcdCode>().IgnoreQueryFilters().Where(c => c.Code == probe.Icd11 && c.Release == CodeReleases.Icd11).ExecuteDeleteAsync(Ct);
        await db.Set<ProcedureCode>().IgnoreQueryFilters()
            .Where(c => c.Code == probe.SwitchedOffProcedure || c.Code == probe.OtherSystem).ExecuteDeleteAsync(Ct);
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

    /// <summary>A claim raised with the catalogue's codes on a new check-up bill; its id, and the patient and visit its bill is for.</summary>
    private async Task<(Guid Id, Guid PatientId, Guid VisitId)> CheckUpClaimAsync()
    {
        var billId = await CompanyBillAsync();
        var desk = await server.SignInAsync(Users.InsuranceDesk);
        var id = (await desk.PostAsync<JsonElement>(Claims, NewClaim(billId, CheckUp, CheckUpProcedures))).GetProperty("id").GetGuid();
        await using var scope = server.Services.CreateAsyncScope();
        var bill = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Bill>().IgnoreQueryFilters()
            .Where(b => b.Id == billId).Select(b => new { b.PatientId, b.VisitId }).SingleAsync(Ct);
        return (id, bill.PatientId, bill.VisitId!.Value);
    }

    /// <summary>
    /// A claim raised with the catalogue's codes on a new check-up bill, then given texts and a status it could have had
    /// before the check; its number, and the patient and visit its bill is for.
    /// </summary>
    private async Task<(string Number, Guid PatientId, Guid VisitId)> ClaimSavedAsync(string diagnoses, string procedures, ClaimStatus status)
    {
        var (id, patientId, visitId) = await CheckUpClaimAsync();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<InsuranceClaim>().IgnoreQueryFilters().Where(c => c.Id == id)
                .ExecuteUpdateAsync(c => c.SetProperty(x => x.DiagnosisCodes, diagnoses).SetProperty(x => x.ProcedureCodes, procedures)
                    .SetProperty(x => x.Status, status), Ct)).ShouldBe(1);
        }

        var desk = await server.SignInAsync(Users.InsuranceDesk);
        return ((await desk.GetAsync<ClaimDetail>($"{Claims}/{id}")).ClaimNumber, patientId, visitId);
    }

    /// <summary>Medical records' coding of a check-up visit, saved by a coder and verified by a second.</summary>
    private async Task VerifiedCodingAsync(ApiClient mrd, Guid patientId, Guid visitId, CodingLineRequest[] lines)
    {
        var coding = await mrd.PostAsync<CodingDto>(Codings, new CreateCodingRequest(patientId, Guid.CreateVersion7(), null, visitId, null, null));
        coding = await mrd.PutAsync<CodingDto>($"{Codings}/{coding.Id}", new SaveCodingRequest(lines, null, coding.Version));
        var verifier = await server.SignInAsync(Users.MrdVerifier);
        (await verifier.PostAsync<CodingDto>($"{Codings}/{coding.Id}/verify", new VerifyCodingRequest(coding.Version))).Status.ShouldBe(CodingStatus.Verified);
    }

    /// <summary>
    /// The rows of the TPA desk's query for codes outside the catalogues, run as a person would run the file: whole, in its
    /// own read-only transaction.
    /// </summary>
    private async Task<List<(string Number, string Codes, string? Code, string Problem, string? Suggestion)>> CodesOutsideTheCataloguesAsync()
    {
        var sql = await File.ReadAllTextAsync(
            Path.Combine(RepositoryRoot(), "docs", "design", "insurance-claim-documents", "codes-outside-the-catalogues.sql"), Ct);
        await using var connection = new NpgsqlConnection(server.DatabaseConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<(string, string, string?, string, string?)>();
        do
        {
            // The transaction's begin, its settings and its rollback return no rows.
            if (reader.FieldCount == 0)
            {
                continue;
            }

            while (await reader.ReadAsync(Ct))
            {
                string? Text(string column) => reader.IsDBNull(reader.GetOrdinal(column)) ? null : reader.GetString(reader.GetOrdinal(column));
                rows.Add((Text("number")!, Text("codes")!, Text("code"), Text("problem")!, Text("suggestion")));
            }
        }
        while (await reader.NextResultAsync(Ct));

        return rows;
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "HyFib.HealthCare360.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The repository root (HyFib.HealthCare360.slnx) was not found above the test's folder.");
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
