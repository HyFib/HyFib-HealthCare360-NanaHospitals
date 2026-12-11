using HyFib.HealthCare360.Modules.Clinical;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.VitalRegistration;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Reporting a restricted (VIP) patient's birth (the mother's) or death to the Registrar answers with the entry in full, as
/// opening it does (EHR-07): it is refused to a user who may not open the record, and the entry stays as it was; a
/// break-the-glass grant, or the restricted-read permission, lets them through. Their siblings (opening, correcting or
/// printing the entry, asking for the confirmation, marking it in error) already checked; these two did not when the check
/// reached main (PatientAccessGuardTests, the baseline). The medical records officer, who holds the registers and reports from
/// them, may not open a restricted record, and the registers show the patient to them by initials.
/// </summary>
public sealed class MrdActionsOnRestrictedRecordTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Actions => ["birth", "death"];

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Is_refused_to_a_user_who_may_not_open_the_record_until_the_glass_is_broken_and_allowed_to_one_who_may(string action)
    {
        // Refused, with nothing of the patient's changed; let through once the user breaks the glass.
        var entry = await RestrictedEntryAsync(action);
        var user = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "mrd report " + action, ClinicalPermissions.VitalRegister);
        var before = await RestrictedRecordActors.FootprintAsync(server, entry.PatientId);

        await RestrictedRecordActors.ShouldBeRefusedAsync(user, HttpMethod.Post, entry.Path, entry.Body);
        (await RestrictedRecordActors.FootprintAsync(server, entry.PatientId)).ShouldBe(before, "a refused report changes nothing of the patient's");
        (await ReportedAsync(action, entry)).ShouldBeNull("a refused report leaves the entry unreported");

        await RestrictedRecordActors.BreakGlassAsync(user, entry.PatientId);
        await user.PostAsync(entry.Path, entry.Body);
        (await ReportedAsync(action, entry)).ShouldBe(entry.Body.RegistrationNumber);

        // One who may open restricted records (patients.restricted.read) is let through at once.
        var another = await RestrictedEntryAsync(action);
        var mayOpen = await RestrictedRecordActors.WhoMayOpenAsync(server, "mrd report " + action, ClinicalPermissions.VitalRegister);
        await mayOpen.PostAsync(another.Path, another.Body);
        (await ReportedAsync(action, another)).ShouldBe(another.Body.RegistrationNumber);
    }

    private sealed record Entry(Guid Id, Guid PatientId, string Path, ReportToRegistrarRequest Body);

    /// <summary>The registration number the entry was reported under, or null while it is not reported.</summary>
    private async Task<string?> ReportedAsync(string action, Entry entry)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        return action == "birth"
            ? await db.Set<BirthRecord>().AsNoTracking().Where(b => b.Id == entry.Id).Select(b => b.RegistrationNumber).SingleAsync(Ct)
            : await db.Set<DeathRecord>().AsNoTracking().Where(d => d.Id == entry.Id).Select(d => d.RegistrationNumber).SingleAsync(Ct);
    }

    /// <summary>
    /// A birth the nurse recorded against a new mother, or a death a doctor certified and a second doctor confirmed (it is
    /// reported only then), made through the API while the patient is not restricted; then the patient is made restricted (VIP).
    /// </summary>
    private async Task<Entry> RestrictedEntryAsync(string action)
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        var number = "R-2026-TN-" + Guid.NewGuid().ToString("N")[..8];
        Entry entry;
        if (action == "birth")
        {
            var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
            var mother = await BirthsAndDeathsTests.RegisterAsync(frontOffice, Gender.Female, new DateOnly(1998, 8, 1));
            var birth = await nurse.PostAsync<BirthRecordDto>("/api/v1/mrd/births", new SaveBirthRequest(
                mother.Id, BabyPatientId: null, AdmissionId: null, DateTimeOffset.UtcNow.AddHours(-4), BirthOutcome.LiveBirth, BirthSex.Female, 3050, 39,
                DeliveryMethod.Natural, BirthAttendant.Doctor, ChildName: null, FatherName: "Suresh Kumar", MotherAgeYears: 28, LiveChildren: 1,
                "Labour room sister", StillBirthCause: null));
            entry = new Entry(birth.Id, mother.Id, $"/api/v1/mrd/births/{birth.Id}/report", new ReportToRegistrarRequest(today, number, birth.Version));
        }
        else
        {
            var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
            var patient = await BirthsAndDeathsTests.RegisterAsync(frontOffice, Gender.Male, new DateOnly(1950, 6, 1));
            var death = await doctor.PostAsync<DeathRecordDto>("/api/v1/mrd/deaths", BirthsAndDeathsTests.Certificate(patient.Id, DateTimeOffset.UtcNow.AddHours(-1)));
            var confirmed = await DeathCertificateConfirmationTests.ConfirmAsync(server, death);
            entry = new Entry(death.Id, patient.Id, $"/api/v1/mrd/deaths/{death.Id}/report", new ReportToRegistrarRequest(today, number, confirmed.Version));
        }

        await RestrictedRecords.MakeVipAsync(server, entry.PatientId);
        return entry;
    }
}
