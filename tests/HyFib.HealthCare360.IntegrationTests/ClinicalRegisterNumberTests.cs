using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Insurance;
using HyFib.HealthCare360.Modules.Clinical;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Domain.Emergency;
using HyFib.HealthCare360.Modules.Clinical.Features.Emergency;
using HyFib.HealthCare360.Modules.Clinical.Features.HealthCheckups;
using HyFib.HealthCare360.Modules.Clinical.Features.VitalRegistration;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The births, deaths and MLC registers are statutory and numbered without gaps: a register number is taken in the same
/// transaction as the entry that carries it, so an entry refused (or failing to save) gives its number back, and the next
/// entry takes it. A corporate check-up batch gives back the numbers of an employee's booking refused after taking them.
/// </summary>
public sealed class ClinicalRegisterNumberTests(HospitalServer server)
{
    private const string Er = "/api/v1/emergency";

    [Fact]
    public async Task A_refused_birth_takes_no_number_from_the_birth_register()
    {
        var nurse = await server.SignInAsync(Users.Nurse);
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var facility = await ClinicalRecordTestData.FacilityAsync(nurse);
        var mother = await BirthsAndDeathsTests.RegisterAsync(frontOffice, Gender.Female, new DateOnly(1997, 4, 1));
        var before = await ClinicalRecordTestData.LastNumberAsync(server, ClinicalNumberSeries.BirthRegister, facility);

        // A weight no baby is born with passes the request's checks and is refused by the birth itself.
        (await ClinicalRecordTestData.FieldsAsync(nurse, HttpMethod.Post, "/api/v1/mrd/births", Birth(mother.Id) with { WeightGrams = 90_000 }))
            .ShouldBe(["weightGrams"]);
        (await ClinicalRecordTestData.LastNumberAsync(server, ClinicalNumberSeries.BirthRegister, facility)).ShouldBe(before);

        await nurse.PostAsync<BirthRecordDto>("/api/v1/mrd/births", Birth(mother.Id));
        (await ClinicalRecordTestData.LastNumberAsync(server, ClinicalNumberSeries.BirthRegister, facility)).ShouldBe(before + 1);
    }

    [Fact]
    public async Task A_refused_death_certificate_takes_no_number_from_the_death_register()
    {
        var doctor = await server.SignInAsync(Users.Doctor);
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var facility = await ClinicalRecordTestData.FacilityAsync(doctor);
        var patient = await BirthsAndDeathsTests.RegisterAsync(frontOffice, Gender.Male, new DateOnly(1951, 2, 1));
        var certificate = BirthsAndDeathsTests.Certificate(patient.Id, DateTimeOffset.UtcNow.AddHours(-1));
        var before = await ClinicalRecordTestData.LastNumberAsync(server, ClinicalNumberSeries.DeathRegister, facility);

        // A man is not asked about pregnancy: the certificate refuses it once the request's checks have passed.
        (await ClinicalRecordTestData.FieldsAsync(doctor, HttpMethod.Post, "/api/v1/mrd/deaths", certificate with { Pregnancy = PregnancyAtDeath.NotPregnant }))
            .ShouldBe(["pregnancy"]);
        (await ClinicalRecordTestData.LastNumberAsync(server, ClinicalNumberSeries.DeathRegister, facility)).ShouldBe(before);

        await doctor.PostAsync<DeathRecordDto>("/api/v1/mrd/deaths", certificate);
        (await ClinicalRecordTestData.LastNumberAsync(server, ClinicalNumberSeries.DeathRegister, facility)).ShouldBe(before + 1);
    }

    [Fact]
    public async Task A_refused_mlc_entry_takes_no_number_from_the_mlc_register()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var nurse = await server.SignInAsync(Users.Nurse);
        var doctor = await server.SignInAsync(Users.Doctor);
        var facility = await ClinicalRecordTestData.FacilityAsync(doctor);
        var (_, visit) = await EmergencyDepartmentTests.EmergencyVisitAsync(frontOffice);
        var caseId = (await nurse.GetAsync<ErBoard>($"{Er}/board")).Rows.Single(r => r.VisitId == visit.Id).CaseId;
        var before = await ClinicalRecordTestData.LastNumberAsync(server, ClinicalNumberSeries.MlcRegister, facility);

        // Brought by the police, but no officer named: the entry refuses it after the request's checks.
        (await ClinicalRecordTestData.FieldsAsync(doctor, HttpMethod.Put, $"{Er}/cases/{caseId}/mlc", Mlc() with { BroughtByName = null }))
            .ShouldBe(["broughtByName"]);
        (await ClinicalRecordTestData.LastNumberAsync(server, ClinicalNumberSeries.MlcRegister, facility)).ShouldBe(before);

        await doctor.PutAsync<EmergencyCaseDetail>($"{Er}/cases/{caseId}/mlc", Mlc());
        (await ClinicalRecordTestData.LastNumberAsync(server, ClinicalNumberSeries.MlcRegister, facility)).ShouldBe(before + 1);
    }

    [Fact]
    public async Task A_corporate_batch_gives_back_the_numbers_of_a_booking_refused_after_it_took_them()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var facility = await ClinicalRecordTestData.FacilityAsync(frontOffice);
        var suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var company = await server.CreatePayerAsync(admin, new SavePayerRequest(
            "CO" + suffix, "Kaveri Steel " + suffix, PayerCategory.Corporate, "Meena Iyer", "9876543210", null, null, null, null,
            CreditDays: 45, DefaultCoPayPercent: 0m, PortalUrl: null, IsActive: true, Notes: null, Version: null));
        var test = await server.CreateServiceAsync(admin, new SaveServiceItemRequest(
            "SV-" + suffix, "Serum zinc (register test)", null, ServiceCategory.Laboratory, null, 300m, 0m, null, true, false, null, true, null));
        var package = await server.SaveCheckupPackageAsync(frontOffice, new SavePackageRequest(
            "HC-RG" + suffix, "Zinc screen", null, PackageGender.Any, MinAgeYears: null, MaxAgeYears: null, Price: 900m, IsActive: true,
            [new PackageItemRequest(PackageItemKind.Investigation, test.Id, null, PackageGender.Any, null)], Version: null));
        var employee = await LabVerificationTests.RegisterPatientAsync(server);

        // The package's only test is taken out of use after the package was made: a booking finds no test to order.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await db.Set<ServiceItem>().Where(s => s.Id == test.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false), TestContext.Current.CancellationToken);
        }

        var bookings = await ClinicalRecordTestData.LastNumberAsync(server, ClinicalNumberSeries.HealthCheckupBooking, facility);
        var orders = await ClinicalRecordTestData.LastNumberAsync(server, ClinicalNumberSeries.ClinicalOrder, facility);
        var day = server.Services.GetRequiredService<TimeProvider>().Today().AddDays(15);
        var result = await frontOffice.PostAsync<CorporateBatchResult>("/api/v1/health-checkups/corporate-batches", new CorporateBatchRequest(
            company.Id, "Anita Rao", "9840012345", "PO-" + suffix, package.Id, day, [employee.Id], "Annual check-up"));

        (result.Booked, result.Skipped.ShouldHaveSingleItem().PatientId).ShouldBe((0, employee.Id));
        (await ClinicalRecordTestData.LastNumberAsync(server, ClinicalNumberSeries.HealthCheckupBooking, facility)).ShouldBe(bookings);
        (await ClinicalRecordTestData.LastNumberAsync(server, ClinicalNumberSeries.ClinicalOrder, facility)).ShouldBe(orders);
    }

    private static SaveBirthRequest Birth(Guid motherId) => new(
        motherId, BabyPatientId: null, AdmissionId: null, DateTimeOffset.UtcNow.AddHours(-3), BirthOutcome.LiveBirth, BirthSex.Male, 2900, 38,
        DeliveryMethod.Natural, BirthAttendant.Doctor, ChildName: null, FatherName: "Ramesh Kumar", MotherAgeYears: 29, LiveChildren: 1,
        "Labour room sister", StillBirthCause: null);

    private static SaveMlcRequest Mlc() => new(
        MlcBroughtBy.Police, "HC 2231 Murugan", MlcCause.Assault, DateTimeOffset.UtcNow.AddHours(-2), "Guindy bus stand",
        "Lacerated wound on the scalp", true, false, "Guindy", "TNMC 45678", null);
}
