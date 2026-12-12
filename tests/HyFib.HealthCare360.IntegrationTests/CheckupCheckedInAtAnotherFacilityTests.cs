using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.HealthCheckups;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A health check-up booked at the main hospital and checked in at the desk of another facility of the group, over the real
/// API and database. Its package is billed at the main hospital, which booked it and whose departments do its tests, on the
/// main hospital's tariff, and the main hospital's billing desk has the charge to bill, whichever facility's desk checked the
/// patient in; cancelled at that desk, the check-up cancels the main hospital's charge. Before, a check-in on no visit
/// billed the package at the desk's facility, on that facility's tariff, where the main hospital's billing desk never saw
/// it; and the visit a desk links, which is always one of its own facility, took the package there too. Such a visit is
/// now refused, and the booking waits as it was. Billing bills a charge at the facility it names only when it has no stay
/// or visit: a charge on a visit is billed at the visit's facility. The booking names the facility that booked it to the
/// desk of every facility, for the web app to offer a visit to link only at that facility's desk.
/// </summary>
public sealed class CheckupCheckedInAtAnotherFacilityTests(HospitalServer server)
{
    private const string Bookings = "/api/v1/health-checkups/bookings";

    /// <summary>Billing's source module of a check-up's package charge.</summary>
    private const string PackageSource = "healthcheck.package";

    /// <summary>The source module of a charge this test posts itself.</summary>
    private const string TestSource = "tests.facility";

    private const decimal PackagePrice = 1_800m;
    private const decimal AnnexePrice = 2_400m;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_checkup_checked_in_at_another_facilitys_desk_is_billed_where_it_was_booked_on_that_facilitys_tariff()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var main = (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();
        var package = await PackageAsync(frontOffice);

        // The annexe, a facility of the group whose own general tariff prices the check-up above the main hospital's price.
        var annexe = await UserFacilityTests.AnnexeInUseAsync(admin);
        var annexeTariff = await TariffAsync(annexe, package.ServiceItemId.ShouldNotBeNull(), AnnexePrice);
        try
        {
            // The patient's UHID was issued at the annexe, and the check-up booked for today at the main hospital's desk. Only
            // the booking says the main hospital: the patient, the desk checking in and the check-in itself are the annexe's.
            var desk = await DeskAtAsync(annexe);
            var patient = await RegisterAsync(desk);
            var booking = await frontOffice.PostAsync<BookingDto>(Bookings, new BookCheckupRequest(patient, package.Id, Today(), null, null));

            // The annexe's desk checks the patient in, on no visit.
            var checkedIn = await desk.PostAsync<BookingDto>(CheckIn(booking), new CheckInCheckupRequest(null));
            (checkedIn.Status, checkedIn.VisitId).ShouldBe((BookingStatus.CheckedIn, (Guid?)null));

            // The package is billed at the main hospital, at its price, not on the annexe's tariff...
            var charge = (await PackageChargeAsync(booking.Id)).ShouldNotBeNull();
            (charge.FacilityId, charge.UnitPrice).ShouldBe((main, PackagePrice));
            charge.TariffPlanId.ShouldNotBe(annexeTariff);

            // ...where the main hospital's billing desk has it to bill.
            var charges = await billing.GetAsync<PagedResult<ChargeDto>>($"/api/v1/billing/charges?patientId={patient}&pageSize=200");
            charges.Items.Where(c => c.ServiceCode == package.Code).ShouldHaveSingleItem().UnitPrice.ShouldBe(PackagePrice);

            // Cancelled at the annexe's desk too, the check-up cancels its charge at the main hospital.
            (await desk.PostAsync<BookingDto>($"{Bookings}/{booking.Id}/cancel", new CancelBookingRequest("Moved to Bengaluru")))
                .Status.ShouldBe(BookingStatus.Cancelled);
            (await PackageChargeAsync(booking.Id)).ShouldNotBeNull().Status.ShouldBe(ChargeStatus.Cancelled);
        }
        finally
        {
            await RetireAsync(annexeTariff);
            await UserFacilityTests.TakeOutOfUseAsync(admin, annexe);
        }
    }

    [Fact]
    public async Task A_checkup_is_not_checked_in_on_a_visit_of_another_facility_than_the_one_that_booked_it()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var main = await FacilityAsync(admin, (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull());
        var package = await PackageAsync(frontOffice);
        var patient = await RegisterAsync(frontOffice);
        var booking = await frontOffice.PostAsync<BookingDto>(Bookings, new BookCheckupRequest(patient, package.Id, Today(), null, null));

        var annexe = await FacilityAsync(admin, await UserFacilityTests.AnnexeInUseAsync(admin));
        try
        {
            // The patient walks in at the annexe, whose desk opens a health check-up visit there and links it to the check-up.
            var desk = await DeskAtAsync(annexe.Id);
            var visit = await CheckupVisitAsync(desk, patient);
            using (var refused = await desk.SendRawAsync(HttpMethod.Post, CheckIn(booking), new CheckInCheckupRequest(visit.Id)))
            {
                refused.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await refused.Content.ReadAsStringAsync(Ct));
                var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
                problem.GetProperty("errors").GetProperty("visitId")[0].GetString().ShouldBe(
                    $"Visit {visit.VisitNumber} is at {annexe.Name}, and this check-up is billed at {main.Name}, where it was booked. "
                    + $"Check in without linking a visit: the package is billed at {main.Name}.");
            }

            // Nothing was changed: the booking waits, and nothing was charged, at either facility.
            (await frontOffice.GetAsync<BookingDto>($"{Bookings}/{booking.Id}")).Status.ShouldBe(BookingStatus.Booked);
            (await PackageChargeAsync(booking.Id)).ShouldBeNull();

            // Checked in on no visit, as the desk is told, the package is billed at the main hospital.
            (await desk.PostAsync<BookingDto>(CheckIn(booking), new CheckInCheckupRequest(null))).Status.ShouldBe(BookingStatus.CheckedIn);
            (await PackageChargeAsync(booking.Id)).ShouldNotBeNull().FacilityId.ShouldBe(main.Id);
        }
        finally
        {
            await UserFacilityTests.TakeOutOfUseAsync(admin, annexe.Id);
        }
    }

    [Fact]
    public async Task A_booking_names_the_facility_that_booked_it_to_the_desk_of_every_facility()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var main = await FacilityAsync(admin, (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull());
        var package = await PackageAsync(frontOffice);
        var patient = await RegisterAsync(frontOffice);
        var booked = await frontOffice.PostAsync<BookingDto>(Bookings, new BookCheckupRequest(patient, package.Id, Today(), null, null));

        var annexe = await UserFacilityTests.AnnexeInUseAsync(admin);
        try
        {
            // The main hospital's desk books the check-up and lists it with the day's bookings; the annexe's desk opens it and
            // checks the patient in. Each reads the main hospital, which the web app compares with the facility its user works
            // at, so that a visit of that facility is offered to link at check-in only where the check-up was booked.
            var listed = await frontOffice.GetAsync<PagedResult<BookingDto>>($"{Bookings}?search={booked.BookingNumber}");
            var desk = await DeskAtAsync(annexe);
            var opened = await desk.GetAsync<BookingDto>($"{Bookings}/{booked.Id}");
            var checkedIn = await desk.PostAsync<BookingDto>(CheckIn(booked), new CheckInCheckupRequest(null));

            foreach (var booking in new[] { booked, listed.Items.ShouldHaveSingleItem(), opened, checkedIn })
            {
                (booking.FacilityId, booking.FacilityName).ShouldBe((main.Id, main.Name));
            }
        }
        finally
        {
            await UserFacilityTests.TakeOutOfUseAsync(admin, annexe);
        }
    }

    [Fact]
    public async Task A_charge_on_a_visit_is_billed_at_the_visits_facility_whatever_facility_it_names()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var main = (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();
        var package = await PackageAsync(frontOffice);
        var patient = await RegisterAsync(frontOffice);
        var visit = await CheckupVisitAsync(frontOffice, patient);
        var annexe = await UserFacilityTests.AnnexeInUseAsync(admin);
        try
        {
            // A module posts a charge on the patient's visit at the main hospital, naming the annexe, with no user signed in,
            // as a background job posts one.
            var reference = Guid.CreateVersion7().ToString();
            await using (var scope = server.Services.CreateAsyncScope())
            {
                var posted = await scope.ServiceProvider.GetRequiredService<IChargePoster>().PostAsync(new ChargeRequest
                {
                    PatientId = patient,
                    VisitId = visit.Id,
                    FacilityId = annexe,
                    ServiceItemId = package.ServiceItemId.ShouldNotBeNull(),
                    SourceModule = TestSource,
                    SourceReference = reference,
                }, Ct);
                posted.IsSuccess.ShouldBeTrue(posted.Error?.Message);
                await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().SaveChangesAsync(Ct);
            }

            // The visit decides: the charge is billed with it, at the main hospital.
            var charge = (await ChargeAsync(TestSource, reference)).ShouldNotBeNull();
            (charge.FacilityId, charge.VisitId).ShouldBe((main, (Guid?)visit.Id));
        }
        finally
        {
            await UserFacilityTests.TakeOutOfUseAsync(admin, annexe);
        }
    }

    // ---------------------------------------------------------------------- helpers

    private static string CheckIn(BookingDto booking) => $"{Bookings}/{booking.Id}/check-in";

    /// <summary>A check-up for anyone, with a general medicine consultation, at the main hospital's price.</summary>
    private Task<PackageDto> PackageAsync(ApiClient frontOffice) => server.SaveCheckupPackageAsync(frontOffice, new SavePackageRequest(
        "HC-CF" + Letters(8).ToUpperInvariant(), "Executive health check", null, PackageGender.Any, MinAgeYears: null, MaxAgeYears: null,
        Price: PackagePrice, IsActive: true, [new PackageItemRequest(PackageItemKind.Consultation, null, "GM", PackageGender.Any, null)], null));

    /// <summary>
    /// The facility's own general tariff, the one its self-paying patients are billed on, pricing the service from yesterday:
    /// made straight in the database, where no second accountant waits.
    /// </summary>
    private async Task<Guid> TariffAsync(Guid facilityId, Guid serviceItemId, decimal price)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var plan = new TariffPlan
        {
            Code = "IT-" + Letters(8).ToUpperInvariant(),
            Name = "Annexe general tariff",
            Type = TariffType.General,
            FacilityId = facilityId,
            IsDefault = true,
            IsActive = true,
        };
        db.Add(plan);
        db.Add(new TariffPrice { TariffPlanId = plan.Id, ServiceItemId = serviceItemId, Price = price, EffectiveFrom = Today().AddDays(-1) });
        await db.SaveChangesAsync(Ct);
        return plan.Id;
    }

    /// <summary>Takes the tariff out of use when the test ends, as it takes its facility out of use.</summary>
    private async Task RetireAsync(Guid planId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var plan = await db.Set<TariffPlan>().SingleAsync(p => p.Id == planId, Ct);
        (plan.IsActive, plan.IsDefault) = (false, false);
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>
    /// A new front office account that works at the main hospital and at the annexe, signed in at the annexe. The annexe is
    /// added to its facilities straight in the database, where no second administrator waits.
    /// </summary>
    private async Task<ApiClient> DeskAtAsync(Guid annexe)
    {
        var name = "it-annexe-desk-" + Guid.NewGuid().ToString("N")[..8];
        await server.CreateStaffAccountAsync(name, SystemRoles.FrontOffice);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var userId = await db.Set<User>().Where(u => u.UserName == name).Select(u => u.Id).SingleAsync(Ct);
            db.Add(new UserFacility { UserId = userId, FacilityId = annexe });
            await db.SaveChangesAsync(Ct);
        }

        var (desk, _) = await server.SignInNewSessionAsync(name);
        var switched = await desk.PostAsync<AuthResult>("/api/v1/auth/switch-facility", new SwitchFacilityRequest(annexe));
        desk.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", switched.AccessToken.ShouldNotBeNull());
        (await desk.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldBe(annexe);
        return desk;
    }

    private static Task<FacilityDto> FacilityAsync(ApiClient admin, Guid facilityId) => admin.GetAsync<FacilityDto>($"/api/v1/masters/facilities/{facilityId}");

    /// <summary>A new patient, registered at the desk's facility.</summary>
    private static async Task<Guid> RegisterAsync(ApiClient desk) =>
        (await desk.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mr.", FirstName: TestPatients.FirstName("Ravi"), MiddleName: null, LastName: "Annexe" + Letters(8), Gender: Gender.Male,
            DateOfBirth: new DateOnly(1970, 1, 1).AddDays(Random.Shared.Next(365 * 20)), AgeYears: null, AgeMonths: null,
            Phone: "9" + string.Concat(Enumerable.Range(0, 9).Select(_ => Random.Shared.Next(10))), AlternatePhone: null, Email: null, Address: null,
            BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null, AbhaNumber: null,
            AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false))).Id;

    /// <summary>A health check-up visit of the patient's, self-paying, opened today at the desk's facility.</summary>
    private static Task<VisitDetail> CheckupVisitAsync(ApiClient desk, Guid patientId) =>
        desk.PostAsync<VisitDetail>("/api/v1/visits", new CreateVisitRequest(
            patientId, VisitType.HealthCheckup, null, null, null, PayerType.Self, null, ReferralSource.Self, null, "Annual check-up",
            false, null, null, TokenPriority.Normal, IssueToken: false, NotifyPatient: false));

    /// <summary>The booking's package charge, wherever it was billed; null when there is none.</summary>
    private Task<Charge?> PackageChargeAsync(Guid bookingId) => ChargeAsync(PackageSource, bookingId.ToString());

    /// <summary>The charge of a source line, wherever it was billed; null when there is none.</summary>
    private async Task<Charge?> ChargeAsync(string sourceModule, string sourceReference)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Charge>().IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(c => c.SourceModule == sourceModule && c.SourceReference == sourceReference, Ct);
    }

    private DateOnly Today() => server.Services.GetRequiredService<TimeProvider>().Today();

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
