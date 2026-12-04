using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Server.Persistence.Migrations;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A family link shows a patient's records only to a number proved to be the family member's (FO-1). The desk types the
/// number, and any number can sign in to the portal: with one digit typed wrong, a stranger would see the patient's reports,
/// prescriptions, bills and discharge summaries. So the desk sends a second code, to that number, and makes the link only
/// when the family member reads it out; a link whose number was never proved gives its account nothing. And a portal code
/// goes only to a patient's number verified as theirs (FO-7).
/// </summary>
public sealed class FamilyMemberNumberTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_desk_link_is_made_only_with_the_code_sent_to_the_family_members_number()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var (patient, _) = await RegisterAsync(frontOffice, "Janaki");
        var familyPhone = NewMobile();
        var path = $"/api/v1/patients/{patient.Id}/portal-family";

        var sent = await frontOffice.PostAsync<FamilyDeskCodeSent>(path, new LinkFamilyMemberRequest(familyPhone, FamilyRelation.Child, "Patient", true));
        sent.MemberSentTo.ShouldBe(Phone.Mask(Phone.Normalize(familyPhone)!));
        var toFamily = (await FamilyDeskLinks.MessagesToAsync(server, familyPhone)).ShouldHaveSingleItem();
        toFamily.TemplateKey.ShouldBe(PortalFamilyService.MemberCodeTemplate);
        toFamily.Values.Keys.ShouldBe(["code", "minutes"], ignoreOrder: true, "it names neither the patient nor the records");
        var patientCode = await server.DeskFamilyCodeAsync(patient.Id);
        var memberCode = toFamily.Values["code"];
        var confirm = $"{path}/codes/{sent.CodeId}/confirm";

        // The patient's code alone shares nothing: the family member's is asked for too.
        using (var alone = await frontOffice.SendRawAsync(HttpMethod.Post, confirm, new ConfirmFamilyLinkRequest(patientCode, "Patient")))
        {
            alone.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            FieldsOf(await ProblemOf(alone)).ShouldBe(["memberCode"]);
        }

        // A wrong family member's code is named, and counts as a try.
        using (var wrong = await frontOffice.SendRawAsync(HttpMethod.Post, confirm, new ConfirmFamilyLinkRequest(patientCode, "Patient", Other(memberCode))))
        {
            wrong.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
            FieldsOf(await ProblemOf(wrong)).ShouldBe(["memberCode"]);
        }

        (await CodeAsync(sent.CodeId)).Attempts.ShouldBe(1);
        (await frontOffice.GetAsync<PatientPortalAccessDto>(path)).Links.ShouldBeEmpty();

        // Both codes, entered right, make the link, in force at once.
        var link = await frontOffice.PostAsync<FamilyLinkCreated>(confirm, new ConfirmFamilyLinkRequest(patientCode, "Patient", memberCode));
        (await LinkAsync(link.Id)).AccountPhoneConfirmedAt.ShouldNotBeNull();
        var family = await server.SignInToPortalAsync(familyPhone);
        (await family.GetAsync<List<PatientSummary>>("/api/v1/portal/profiles")).ShouldContain(p => p.Id == patient.Id);
    }

    [Fact]
    public async Task A_number_typed_wrong_at_the_desk_shares_nothing_with_whoever_holds_it()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var (patient, _) = await RegisterAsync(frontOffice, "Shanthi");
        var typedWrong = NewMobile();
        var path = $"/api/v1/patients/{patient.Id}/portal-family";

        // The family member at the desk never gets the code sent to the number typed wrong: whatever they read out is wrong.
        var sent = await frontOffice.PostAsync<FamilyDeskCodeSent>(path, new LinkFamilyMemberRequest(typedWrong, FamilyRelation.Spouse, "Patient", true));
        var patientCode = await server.DeskFamilyCodeAsync(patient.Id);
        var strangersCode = await FamilyDeskLinks.MemberCodeAsync(server, typedWrong);
        for (var attempt = 1; attempt <= PortalFamilyCode.MaxAttempts; attempt++)
        {
            using var refused = await frontOffice.SendRawAsync(HttpMethod.Post, $"{path}/codes/{sent.CodeId}/confirm",
                new ConfirmFamilyLinkRequest(patientCode, "Patient", Other(strangersCode)));
            refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest, $"try {attempt}");
        }

        using (var spent = await frontOffice.SendRawAsync(HttpMethod.Post, $"{path}/codes/{sent.CodeId}/confirm",
                   new ConfirmFamilyLinkRequest(patientCode, "Patient", strangersCode)))
        {
            spent.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, "five tries spend both codes");
            (await ProblemOf(spent)).GetProperty("code").GetString().ShouldBe("portal.family_code_expired");
        }

        var stranger = await server.SignInToPortalAsync(typedWrong);
        (await stranger.GetAsync<List<PatientSummary>>("/api/v1/portal/profiles")).ShouldNotContain(p => p.Id == patient.Id);
        (await stranger.GetAsync<PortalFamilyDto>("/api/v1/portal/family")).Linked.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_link_whose_family_members_number_was_never_proved_shows_nothing()
    {
        // As a link the desk made before the second code was asked for: not ended, but its number never proved.
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var (patient, patientPhone) = await RegisterAsync(frontOffice, "Kamakshi");
        var strangerPhone = NewMobile();
        var link = await AddUnprovedLinkAsync(patient.Id, strangerPhone);

        var stranger = await server.SignInToPortalAsync(strangerPhone);
        (await stranger.GetAsync<List<PatientSummary>>("/api/v1/portal/profiles")).ShouldNotContain(p => p.Id == patient.Id);
        using (var record = await stranger.SendRawAsync(HttpMethod.Get, $"/api/v1/portal/health-records?patientId={patient.Id}"))
        {
            record.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        (await stranger.GetAsync<PortalFamilyDto>("/api/v1/portal/family")).Linked.ShouldBeEmpty("not even the patient's name");
        var own = await server.SignInToPortalAsync(patientPhone);
        (await own.GetAsync<PortalFamilyDto>("/api/v1/portal/family")).SharedWith.ShouldNotContain(s => s.LinkId == link);
    }

    [Fact]
    public async Task A_link_never_proved_is_proved_when_its_account_enters_a_code_the_patient_passed_on()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var (patient, patientPhone) = await RegisterAsync(frontOffice, "Bhavani");
        await server.VerifyPatientPhonesAsync(patientPhone);
        var sonPhone = NewMobile();
        var link = await AddUnprovedLinkAsync(patient.Id, sonPhone);
        var son = await server.SignInToPortalAsync(sonPhone);

        var sent = await son.PostAsync<FamilyCodeSent>("/api/v1/portal/family/codes", new RequestFamilyCodeRequest(patient.Uhid, patientPhone, FamilyRelation.Parent));
        var code = (await FamilyDeskLinks.MessagesToAsync(server, patientPhone)).First(d => d.TemplateKey == "portal.family_code").Values["code"];
        var relative = await son.PostAsync<PortalLinkedRelativeDto>($"/api/v1/portal/family/codes/{sent.CodeId}/verify", new VerifyFamilyCodeRequest(code));

        relative.LinkId.ShouldBe(link, "the link the account had is proved, not doubled");
        (await LinkAsync(link)).AccountPhoneConfirmedAt.ShouldNotBeNull();
        (await son.GetAsync<List<PatientSummary>>("/api/v1/portal/profiles")).ShouldContain(p => p.Id == patient.Id);
    }

    [Fact]
    public async Task A_portal_code_goes_only_to_a_number_verified_as_the_patients()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var (patient, patientPhone) = await RegisterAsync(frontOffice, "Ponni");
        var account = await server.SignInToPortalAsync(NewMobile());
        var request = new RequestFamilyCodeRequest(patient.Uhid, patientPhone, FamilyRelation.Sibling);

        // The number is the patient's on the record, but nobody has verified it: it may be a digit typed wrong, so its
        // holder gets no code (the answer is the same, so the page still says nothing about whose number it is).
        var unverified = await account.PostAsync<FamilyCodeSent>("/api/v1/portal/family/codes", request);
        unverified.ExpiresAt.ShouldBeGreaterThan(DateTimeOffset.UtcNow);
        (await FamilyCodesToAsync(patientPhone)).ShouldBeEmpty();

        await server.VerifyPatientPhonesAsync(patientPhone);
        await account.PostAsync<FamilyCodeSent>("/api/v1/portal/family/codes", request);
        (await FamilyCodesToAsync(patientPhone)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task The_upgrade_ends_the_desk_links_never_proved_and_proves_those_made_in_the_portal()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var (patient, _) = await RegisterAsync(frontOffice, "Saraswathi");
        var deskLink = await AddUnprovedLinkAsync(patient.Id, NewMobile());
        var portalLink = await AddUnprovedLinkAsync(patient.Id, NewMobile(), FamilyLinkSource.PortalCode);

        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Database.ExecuteSqlRawAsync(ProveFamilyMembersNumber.Sql, Ct);
        }

        var ended = await LinkAsync(deskLink);
        ended.RevokedAt.ShouldNotBeNull();
        ended.RevokedReason.ShouldBe("Ended: the family member's number was never confirmed with a code sent to it. Share the records again at the front desk.");
        var proved = await LinkAsync(portalLink);
        proved.RevokedAt.ShouldBeNull();
        proved.AccountPhoneConfirmedAt.ShouldBe(proved.LinkedAt, "its account holder signed in with the number when the link was made");

        // Each link ended is on the patient's audit trail, so the front office can find the families to share with again.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var events = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking()
                .Where(e => e.Action == "portal.family.ended" && (e.EntityId == deskLink.ToString() || e.EntityId == portalLink.ToString()))
                .ToListAsync(Ct);
            var ended1 = events.ShouldHaveSingleItem();
            (ended1.EntityId, ended1.PatientId, ended1.Severity).ShouldBe((deskLink.ToString(), (Guid?)patient.Id, AuditSeverity.Warning));
        }
    }

    private async Task<Guid> AddUnprovedLinkAsync(Guid patientId, string accountPhone, FamilyLinkSource source = FamilyLinkSource.FrontDesk)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var link = new PortalFamilyLink
        {
            AccountPhone = Phone.Normalize(accountPhone)!,
            PatientId = patientId,
            Relation = FamilyRelation.Parent,
            Source = source,
            LinkedAt = DateTimeOffset.UtcNow.AddDays(-30),
            ConsentGivenBy = source == FamilyLinkSource.FrontDesk ? "the patient" : null,
        };
        db.Add(link);
        await db.SaveChangesAsync(Ct);
        return link.Id;
    }

    private async Task<PortalFamilyLink> LinkAsync(Guid id)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PortalFamilyLink>().AsNoTracking().SingleAsync(l => l.Id == id, Ct);
    }

    private async Task<PortalFamilyCode> CodeAsync(Guid id)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PortalFamilyCode>().AsNoTracking().SingleAsync(c => c.Id == id, Ct);
    }

    private async Task<List<string>> FamilyCodesToAsync(string phone) =>
        [.. (await FamilyDeskLinks.MessagesToAsync(server, phone)).Where(d => d.TemplateKey == "portal.family_code").Select(d => d.Values["code"])];

    private static async Task<JsonElement> ProblemOf(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();

    private static List<string> FieldsOf(JsonElement problem) => [.. problem.GetProperty("errors").EnumerateObject().Select(e => e.Name)];

    private static string Other(string code) => code == "000000" ? "111111" : "000000";

    private static async Task<(PatientCreated Patient, string Phone)> RegisterAsync(ApiClient frontOffice, string firstName)
    {
        var phone = NewMobile();
        var patient = await TestPatients.RegisterAsync(frontOffice, new RegisterPatientRequest(
            Title: null, FirstName: firstName, MiddleName: null, LastName: "Proof" + Letters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1950, 1, 1).AddDays(Random.Shared.Next(7300)), AgeYears: null, AgeMonths: null,
            Phone: phone, AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: true, NotDuplicateReason: TestPatients.NotDuplicateReason));
        return (patient, phone);
    }

    private static string NewMobile() => "9" + string.Concat(Enumerable.Range(0, 9).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
