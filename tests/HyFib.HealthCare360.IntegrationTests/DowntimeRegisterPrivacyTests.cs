using HyFib.HealthCare360.Modules.Patients;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Downtime;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A downtime register names the patient each number of a block was entered for. A restricted (VIP) patient shows there as
/// initials to a user who may not open the record, as patient search shows them (R-3), and the number stays; a
/// break-the-glass grant, or the restricted-read permission, shows the name. The medical records officer, who issues the
/// blocks and reconciles them, may not open a restricted record. The registers showed every name when the restricted-record
/// check reached main (PatientAccessGuardTests, the baseline).
/// </summary>
public sealed class DowntimeRegisterPrivacyTests(HospitalServer server)
{
    [Fact]
    public async Task The_uhid_register_shows_a_restricted_patient_as_initials_until_the_glass_is_broken_and_by_name_to_one_who_may_open_the_record()
    {
        var mrd = await server.SignInAsync(HospitalServer.Users.MrdOfficer);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var kit = await mrd.PostAsync<DowntimeUhidBlockDetail>("/api/v1/patients/downtime-blocks", new IssueDowntimeUhidsRequest("Casualty desk, kit 3", 1));
        var patient = await TestPatients.RegisterAsync(frontOffice, FromPaper(kit.Numbers[0].Uhid));

        await ShouldShowAsInitialsUntilOpenedAsync("downtime uhids", patient.Id, async user =>
        {
            var row = (await user.GetAsync<DowntimeUhidBlockDetail>($"/api/v1/patients/downtime-blocks/{kit.Block.Id}")).Numbers.ShouldHaveSingleItem();
            (row.Uhid, row.PatientId).ShouldBe((patient.Uhid, patient.Id));
            return row.PatientName;
        });
    }

    [Fact]
    public async Task The_visit_number_register_shows_a_restricted_patient_as_initials_until_the_glass_is_broken_and_by_name_to_one_who_may_open_the_record()
    {
        var mrd = await server.SignInAsync(HospitalServer.Users.MrdOfficer);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var block = await mrd.PostAsync<DowntimeNumberBlockDetail>("/api/v1/downtime/number-blocks",
            new IssueDowntimeNumbersRequest(DowntimeNumberKind.Visit, "OPD registration, counter 3", 1));
        var patient = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Rajiv", "Nair", isVip: false);
        var visit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", new CreateVisitRequest(
            patient.Id, VisitType.HealthCheckup, null, null, null, PayerType.Self, null, ReferralSource.Self, null, null, false, null, null,
            TokenPriority.Normal, IssueToken: false, NotifyPatient: false, Paper: new PaperNumber(block.Numbers[0].Number, DateTimeOffset.UtcNow)));

        await ShouldShowAsInitialsUntilOpenedAsync("downtime numbers", patient.Id, async user =>
        {
            var row = (await user.GetAsync<DowntimeNumberBlockDetail>($"/api/v1/downtime/number-blocks/{block.Block.Id}")).Numbers.ShouldHaveSingleItem();
            (row.Number, row.EntityId, row.PatientId).ShouldBe((visit.VisitNumber, visit.Id, patient.Id));
            return row.PatientName;
        });
    }

    /// <summary>
    /// Makes the patient restricted (VIP), then reads the name the register shows them by: initials to a user who may not open
    /// the record, the name once that user breaks the glass, and the name to one who may open restricted records.
    /// </summary>
    private async Task ShouldShowAsInitialsUntilOpenedAsync(string work, Guid patientId, Func<ApiClient, Task<string?>> nameShown)
    {
        await RestrictedRecords.MakeVipAsync(server, patientId);
        var fullName = await RestrictedRecords.FullNameAsync(server, patientId);

        var user = await RestrictedRecordActors.WhoMayNotOpenAsync(server, work, PatientsPermissions.Downtime);
        (await nameShown(user)).ShouldBe(PatientNames.Restricted(fullName));

        await RestrictedRecordActors.BreakGlassAsync(user, patientId);
        (await nameShown(user)).ShouldBe(fullName);

        var mayOpen = await RestrictedRecordActors.WhoMayOpenAsync(server, work, PatientsPermissions.Downtime);
        (await nameShown(mayOpen)).ShouldBe(fullName);
    }

    /// <summary>A registration written on a downtime kit's form, entered under the form's UHID with the time on it.</summary>
    private static RegisterPatientRequest FromPaper(string uhid) => new(
        Title: null, FirstName: TestPatients.FirstName("Veena"), MiddleName: null, LastName: "Kumari", Gender: Gender.Female,
        DateOfBirth: null, AgeYears: 20 + Random.Shared.Next(60), AgeMonths: null, Phone: null, AlternatePhone: null, Email: null,
        Address: null, BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null,
        EmergencyContactPhone: null, EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null,
        PreferredLanguage: null, Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false,
        Notes: null, ConfirmedNotDuplicate: true, Paper: new PaperRegistration(uhid, DateTimeOffset.UtcNow), NotDuplicateReason: TestPatients.NotDuplicateReason);
}
