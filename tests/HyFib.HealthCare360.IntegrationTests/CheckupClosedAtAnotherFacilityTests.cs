using System.Net.Http.Headers;
using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Modules.Clinical.Features.HealthCheckups;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Cardiology;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Imaging;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabOrders;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabSamples;
using HyFib.HealthCare360.Modules.Diagnostics.Features.Radiology;
using HyFib.HealthCare360.Modules.Diagnostics.Services;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A health check-up booked at the main hospital and closed from the desk of another facility of the group, over the real
/// API and database: a booking is completed or cancelled from whichever facility its doctor or desk works at. Cancelled, or
/// marked a no-show, it cancels its tests in the main hospital's laboratory, radiology and cardiology, as it does from the
/// main hospital's own desk, and a stop marked not done there cancels the stop's own. Before, each of those departments looked for its work at the desk's facility, found none and
/// left it on the main hospital's worklists: a blood sample still to be drawn, an X-ray and an ECG still to be taken, for a
/// check-up that had been cancelled. A test whose results the main hospital's laboratory has begun to verify stays, with its
/// results, and the main hospital's pathologists are told to review it; a tube still holding a released test is not cancelled
/// under it; and an antenatal scan's Form F, declared at the main hospital, is closed as cancelled with the scan.
/// </summary>
public sealed class CheckupClosedAtAnotherFacilityTests(HospitalServer server)
{
    private const string Orders = "/api/v1/clinical/orders";
    private const string Bookings = "/api/v1/health-checkups/bookings";
    private const string Sugar = "LAB-FBS";
    private const string Crp = "LAB-CRP";
    private const string Electrolytes = "LAB-ELECTROLYTES";
    private const string ChestXray = "RAD-XR-CHEST";
    private const string ObstetricScan = "RAD-USG-OBS";
    private const string Ecg = "CARD-ECG";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_checkup_cancelled_at_another_facilitys_desk_cancels_its_blood_test_x_ray_and_ecg_where_it_was_booked()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var main = (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();
        var patient = await LabVerificationTests.RegisterPatientAsync(server);

        // Booked at the main hospital's desk: its laboratory has the fasting sugar's tube to draw, its radiology the chest
        // X-ray to take, and its cardiology the ECG.
        var booking = await BookAsync(frontOffice, doctor, patient.Id, Sugar, ChestXray, Ecg);
        var lines = await LineIdsAsync(doctor, booking.OrderId.ShouldNotBeNull());
        var accession = await AccessionAsync(lab, patient.Id);
        accession.Items.ShouldHaveSingleItem().Status.ShouldBe(LabOrderItemStatus.Ordered);
        accession.Samples.ShouldHaveSingleItem().Status.ShouldBe(SampleStatus.Pending);
        (await XrayAsync(lines[ChestXray])).ShouldBe((main, ImagingStudyStatus.Ordered, null));
        (await EcgAsync(lines[Ecg])).ShouldBe((main, CardiologyStudyStatus.Ordered, null));

        // The patient rings the group's helpline, whose desk works at the annexe, to cancel.
        var annexe = await AnnexeInUseAsync(admin);
        try
        {
            var desk = await DeskAtAsync(annexe);
            (await desk.PostAsync<BookingDto>($"{Bookings}/{booking.Id}/cancel", new CancelBookingRequest("Moved to Bengaluru")))
                .Status.ShouldBe(BookingStatus.Cancelled);
        }
        finally
        {
            await TakeOutOfUseAsync(admin, annexe);
        }

        // The main hospital's laboratory has nothing left to draw: the test, its tube and the accession are cancelled, with
        // the desk's reason. Its radiology and cardiology have no X-ray or ECG left to take.
        const string reason = "Health checkup cancelled: Moved to Bengaluru";
        (await LinesAsync(doctor, booking.OrderId.Value)).Values.ShouldAllBe(l => l.Status == OrderItemStatus.Cancelled && l.CancelReason == reason);
        accession = await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{accession.Id}");
        accession.Items.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            i => i.Status.ShouldBe(LabOrderItemStatus.Cancelled),
            i => i.CancelReason.ShouldBe(reason));
        accession.Samples.ShouldHaveSingleItem().Status.ShouldBe(SampleStatus.Cancelled);
        accession.Status.ShouldBe(LabOrderStatus.Cancelled);
        (await XrayAsync(lines[ChestXray])).ShouldBe((main, ImagingStudyStatus.Cancelled, reason));
        (await EcgAsync(lines[Ecg])).ShouldBe((main, CardiologyStudyStatus.Cancelled, reason));
    }

    [Fact]
    public async Task A_checkup_marked_a_no_show_at_another_facilitys_desk_cancels_its_tests_where_it_was_booked()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var main = (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var booking = await BookAsync(frontOffice, doctor, patient.Id, Sugar, Ecg);
        var lines = await LineIdsAsync(doctor, booking.OrderId.ShouldNotBeNull());

        // The patient never comes, and the helpline's desk at the annexe marks the no-show.
        var annexe = await AnnexeInUseAsync(admin);
        try
        {
            var desk = await DeskAtAsync(annexe);
            (await desk.PostAsync<BookingDto>($"{Bookings}/{booking.Id}/no-show")).Status.ShouldBe(BookingStatus.NoShow);
        }
        finally
        {
            await TakeOutOfUseAsync(admin, annexe);
        }

        var accession = await AccessionAsync(lab, patient.Id);
        accession.Items.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            i => i.Status.ShouldBe(LabOrderItemStatus.Cancelled),
            i => i.CancelReason.ShouldBe("Health checkup no-show"));
        accession.Status.ShouldBe(LabOrderStatus.Cancelled);
        (await EcgAsync(lines[Ecg])).ShouldBe((main, CardiologyStudyStatus.Cancelled, "Health checkup no-show"));
    }

    [Fact]
    public async Task A_stop_marked_not_done_at_another_facilitys_desk_cancels_its_tests_where_it_was_booked()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var main = (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();
        var patient = await LabVerificationTests.RegisterPatientAsync(server);

        // Checked in at the main hospital: the fasting sugar is drawn at the sample collection, and the chest X-ray is taken
        // at radiology's stop.
        var booking = await BookAsync(frontOffice, doctor, patient.Id, Sugar, ChestXray);
        var checkedIn = await frontOffice.PostAsync<BookingDto>($"{Bookings}/{booking.Id}/check-in", new CheckInCheckupRequest(null));
        checkedIn.Status.ShouldBe(BookingStatus.CheckedIn);
        var samples = checkedIn.Itinerary.Single(i => i.Description.StartsWith("Sample collection: ", StringComparison.Ordinal));
        var lines = await LineIdsAsync(doctor, booking.OrderId.ShouldNotBeNull());

        // The patient has not fasted, and the helpline's desk at the annexe marks the sample collection not done.
        var annexe = await AnnexeInUseAsync(admin);
        try
        {
            var desk = await DeskAtAsync(annexe);
            (await desk.PostAsync<BookingDto>($"{Bookings}/{booking.Id}/itinerary/{samples.Id}/skip", new SkipStopRequest("Not fasting")))
                .Itinerary.Single(i => i.Id == samples.Id).Status.ShouldBe(ItineraryStatus.Skipped);
        }
        finally
        {
            await TakeOutOfUseAsync(admin, annexe);
        }

        // The main hospital's laboratory has nothing left to draw: the test, its tube and the accession are cancelled, with
        // the desk's reason. Its radiology still has the X-ray, of a stop not marked, to take.
        const string reason = "Health checkup stop skipped: Not fasting";
        (await LinesAsync(doctor, booking.OrderId.Value))[Sugar].ShouldBe((OrderItemStatus.Cancelled, reason));
        var accession = await AccessionAsync(lab, patient.Id);
        accession.Items.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            i => i.Status.ShouldBe(LabOrderItemStatus.Cancelled),
            i => i.CancelReason.ShouldBe(reason));
        accession.Samples.ShouldHaveSingleItem().Status.ShouldBe(SampleStatus.Cancelled);
        accession.Status.ShouldBe(LabOrderStatus.Cancelled);
        (await XrayAsync(lines[ChestXray])).ShouldBe((main, ImagingStudyStatus.Ordered, null));
    }

    [Fact]
    public async Task A_test_already_partly_verified_where_it_was_booked_stays_with_its_results_and_that_facilitys_pathologists_are_told()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);

        // Checked in at the main hospital, where the electrolytes are drawn and run; the pathologist has verified the sodium,
        // and the potassium, chloride and bicarbonate still wait to be verified.
        var booking = await BookAsync(frontOffice, doctor, patient.Id, Electrolytes);
        (await frontOffice.PostAsync<BookingDto>($"{Bookings}/{booking.Id}/check-in", new CheckInCheckupRequest(null))).Status.ShouldBe(BookingStatus.CheckedIn);
        var accession = await AccessionAsync(lab, patient.Id);
        var tube = accession.Samples.ShouldHaveSingleItem();
        await lab.PostAsync<List<SampleLabel>>($"/api/v1/lab/orders/{accession.Id}/collect", new CollectSamplesRequest(null, null, null));
        (await lab.PostAsync<List<ReceiveOutcome>>("/api/v1/lab/samples/receive", new ReceiveSamplesRequest([tube.Barcode]))).ShouldHaveSingleItem().Received.ShouldBeTrue();
        var values = new Dictionary<string, string> { ["NA"] = "138", ["K"] = "4.2", ["CL"] = "101", ["HCO3"] = "24" };
        var entered = await lab.PostAsync<List<ResultSheetLine>>("/api/v1/lab/results", new EnterResultsRequest(
            [.. (await SheetAsync(lab, tube.Id)).Lines.Select(l => new ResultEntry(l.ResultId, values[l.TestCode], null, null, null, null))]));
        (await pathologist.PostAsync<VerificationOutcome>("/api/v1/lab/results/verify", new VerifyResultsRequest(
            [entered.Single(l => l.TestCode == "NA").AsSeen()], null, null, Release: false))).Verified.ShouldBe(1);
        var test = (await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{accession.Id}")).Items.ShouldHaveSingleItem();
        test.Status.ShouldNotBe(LabOrderItemStatus.Cancelled);

        // The rest of the check-up is cancelled from the helpline's desk at the annexe.
        var annexe = await AnnexeInUseAsync(admin);
        try
        {
            var desk = await DeskAtAsync(annexe);
            (await desk.PostAsync<BookingDto>($"{Bookings}/{booking.Id}/cancel", new CancelBookingRequest("Left for a family emergency")))
                .Status.ShouldBe(BookingStatus.Cancelled);
        }
        finally
        {
            await TakeOutOfUseAsync(admin, annexe);
        }

        // The verified sodium cannot disappear with a cancellation: the test stays as it was, its results with it ...
        (await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{accession.Id}")).Items.ShouldHaveSingleItem().Status.ShouldBe(test.Status);
        var sheet = (await SheetAsync(lab, tube.Id)).Lines.ToDictionary(l => l.TestCode, l => l.Status);
        sheet.ShouldBe(new Dictionary<string, LabResultStatus>
        {
            ["NA"] = LabResultStatus.Verified,
            ["K"] = LabResultStatus.Entered,
            ["CL"] = LabResultStatus.Entered,
            ["HCO3"] = LabResultStatus.Entered,
        }, ignoreOrder: true);

        // ... and the main hospital's pathologist is told to review the report and the bill.
        var told = await EventuallyAsync(async () => (await pathologist.GetAsync<PagedResult<UserNotificationDto>>("/api/v1/notifications?pageSize=200")).Items
            .FirstOrDefault(n => n.Link == $"/lab/orders/{accession.Id}"), "The main hospital's pathologist was not told.");
        told.Title.ShouldBe($"Cancelled order already resulted: {test.TestName}");
        told.Body.ShouldNotBeNull().ShouldContain("already verified");
    }

    [Fact]
    public async Task A_test_cancelled_from_another_facility_does_not_take_the_tube_of_a_test_released_where_it_was_booked()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);

        // The CRP and the electrolytes share one serum tube, drawn and run at the main hospital. The electrolytes are verified
        // and released, which completes their line; the CRP has not been run.
        var booking = await BookAsync(frontOffice, doctor, patient.Id, Crp, Electrolytes);
        (await frontOffice.PostAsync<BookingDto>($"{Bookings}/{booking.Id}/check-in", new CheckInCheckupRequest(null))).Status.ShouldBe(BookingStatus.CheckedIn);
        var accession = await AccessionAsync(lab, patient.Id);
        var tube = accession.Samples.ShouldHaveSingleItem();
        await lab.PostAsync<List<SampleLabel>>($"/api/v1/lab/orders/{accession.Id}/collect", new CollectSamplesRequest(null, null, null));
        (await lab.PostAsync<List<ReceiveOutcome>>("/api/v1/lab/samples/receive", new ReceiveSamplesRequest([tube.Barcode]))).ShouldHaveSingleItem().Received.ShouldBeTrue();
        var values = new Dictionary<string, string> { ["NA"] = "138", ["K"] = "4.2", ["CL"] = "101", ["HCO3"] = "24" };
        var entered = await lab.PostAsync<List<ResultSheetLine>>("/api/v1/lab/results", new EnterResultsRequest(
            [.. (await SheetAsync(lab, tube.Id)).Lines.Where(l => values.ContainsKey(l.TestCode)).Select(l => new ResultEntry(l.ResultId, values[l.TestCode], null, null, null, null))]));
        (await pathologist.PostAsync<VerificationOutcome>("/api/v1/lab/results/verify", new VerifyResultsRequest(entered.AsSeen(), null, null, Release: true)))
            .ReleasedItemIds.ShouldHaveSingleItem();
        var lines = await LinesAsync(doctor, booking.OrderId.ShouldNotBeNull());
        lines[Electrolytes].Status.ShouldBe(OrderItemStatus.Completed);
        lines[Crp].Status.ShouldNotBe(OrderItemStatus.Cancelled);

        // The rest of the check-up, the CRP, is cancelled from the helpline's desk at the annexe.
        var annexe = await AnnexeInUseAsync(admin);
        try
        {
            var desk = await DeskAtAsync(annexe);
            (await desk.PostAsync<BookingDto>($"{Bookings}/{booking.Id}/cancel", new CancelBookingRequest("Left for a family emergency")))
                .Status.ShouldBe(BookingStatus.Cancelled);
        }
        finally
        {
            await TakeOutOfUseAsync(admin, annexe);
        }

        // The main hospital's laboratory cancels the CRP and drops its result line; the tube is not cancelled under the
        // released electrolytes, but completed, since everything still wanted on it is verified.
        (await LinesAsync(doctor, booking.OrderId.Value))[Electrolytes].Status.ShouldBe(OrderItemStatus.Completed);
        accession = await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{accession.Id}");
        accession.Items.ToDictionary(i => i.TestCode, i => i.Status).ShouldBe(new Dictionary<string, LabOrderItemStatus>
        {
            [Crp] = LabOrderItemStatus.Cancelled,
            [Electrolytes] = LabOrderItemStatus.Released,
        }, ignoreOrder: true);
        accession.Samples.ShouldHaveSingleItem().Status.ShouldBe(SampleStatus.Completed);
        (await SheetAsync(lab, tube.Id)).Lines.Select(l => (l.TestCode, l.Status)).ShouldBe(
            [("NA", LabResultStatus.Verified), ("K", LabResultStatus.Verified), ("CL", LabResultStatus.Verified), ("HCO3", LabResultStatus.Verified)],
            ignoreOrder: true);
    }

    [Fact]
    public async Task An_antenatal_scan_cancelled_from_another_facility_closes_its_form_f_where_it_was_declared()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var radiographer = await server.SignInAsync(HospitalServer.Users.Radiographer);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var main = (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId.ShouldNotBeNull();
        var patient = await FormFTests.RegisterWomanAsync(frontOffice);

        // An antenatal check-up booked at the main hospital, whose radiology records the woman's Form F declaration before
        // the scan (PCPNDT Act).
        var booking = await BookAsync(frontOffice, doctor, patient.Id, ObstetricScan);
        var scan = (await radiographer.GetAsync<PagedResult<ImagingStudyListItem>>($"/api/v1/radiology/studies?patientId={patient.Id}")).Items.ShouldHaveSingleItem();
        var study = $"/api/v1/radiology/studies/{scan.Id}";
        (await radiographer.GetAsync<ImagingStudyDetail>(study)).RequiresFormF.ShouldBeTrue();
        await using var scope = server.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        await settings.SetAsync(FormFService.RegistrationSetting, FormFTests.Registration, main, false, Ct);
        try
        {
            (await radiographer.PutAsync<FormFDto>($"{study}/form-f", FormFTests.Declaration(womanDeclared: true))).Status.ShouldBe(FormFStatus.Declared);

            // The check-up is cancelled before the scan, through the helpline's desk at the annexe.
            var annexe = await AnnexeInUseAsync(admin);
            try
            {
                var desk = await DeskAtAsync(annexe);
                (await desk.PostAsync<BookingDto>($"{Bookings}/{booking.Id}/cancel", new CancelBookingRequest("Moved to Bengaluru")))
                    .Status.ShouldBe(BookingStatus.Cancelled);
            }
            finally
            {
                await TakeOutOfUseAsync(admin, annexe);
            }

            // The main hospital's radiology cancels the scan and closes its Form F as cancelled, so the month's register,
            // which the Appropriate Authority receives, does not wait for the result of a scan never done.
            (await radiographer.GetAsync<ImagingStudyDetail>(study)).Status.ShouldBe(ImagingStudyStatus.Cancelled);
            var form = (await radiographer.GetAsync<StudyFormF>($"{study}/form-f")).Form.ShouldNotBeNull();
            (form.Status, form.CancelReason).ShouldBe((FormFStatus.Cancelled, "Health checkup cancelled: Moved to Bengaluru"));
        }
        finally
        {
            await settings.RemoveAsync(FormFService.RegistrationSetting, main, Ct);
        }
    }

    /// <summary>A check-up of the investigations with these service codes, booked at the main hospital's desk for today.</summary>
    private async Task<BookingDto> BookAsync(ApiClient frontOffice, ApiClient doctor, Guid patientId, params string[] codes)
    {
        var items = new List<PackageItemRequest>();
        foreach (var code in codes)
        {
            var service = (await doctor.GetAsync<List<ServiceItemDto>>($"/api/v1/masters/lookups/services?search={code}")).Single(s => s.Code == code);
            items.Add(new PackageItemRequest(PackageItemKind.Investigation, service.Id, null, PackageGender.Any, null));
        }

        var package = await server.SaveCheckupPackageAsync(frontOffice, new SavePackageRequest(
            "HC-XF" + Letters(8), "Helpline screen", null, PackageGender.Any, MinAgeYears: null, MaxAgeYears: null, Price: 1800m, IsActive: true,
            items, Version: null));
        var today = server.Services.GetRequiredService<TimeProvider>().Today();
        var booking = await frontOffice.PostAsync<BookingDto>(Bookings, new BookCheckupRequest(patientId, package.Id, today, null, null));
        booking.Status.ShouldBe(BookingStatus.Booked);
        return booking;
    }

    /// <summary>
    /// A new facility of the hospital, in use, so the desk can sign in to it. The test takes it out of use when it ends, as
    /// other tests leave theirs: a facility in use is offered to every user who works at all facilities.
    /// </summary>
    private static async Task<Guid> AnnexeInUseAsync(ApiClient admin)
    {
        var code = Letters(6);
        return (await admin.PostAsync<Created>("/api/v1/masters/facilities", new SaveFacilityRequest(
            code, "Nana Hospitals Annexe " + code, null, new Address { City = "Chennai", PinCode = "600002" },
            null, null, null, null, null, null, null, null, null, null, IsActive: true, null))).Id;
    }

    /// <summary>Takes the facility out of use from Administration › Masters.</summary>
    private static async Task TakeOutOfUseAsync(ApiClient admin, Guid facilityId)
    {
        var f = await admin.GetAsync<FacilityDto>($"/api/v1/masters/facilities/{facilityId}");
        if (f.IsActive)
        {
            await admin.PutAsync($"/api/v1/masters/facilities/{facilityId}", new SaveFacilityRequest(
                f.Code, f.Name, f.LegalName, f.Address, f.Phone, f.Email, f.Website, f.Gstin, f.Pan, f.RegistrationNumber, f.NabhNumber, f.HfrId,
                f.LetterheadNote, f.LogoFileId, IsActive: false, f.Version));
        }
    }

    /// <summary>
    /// A new front office account that works at the main hospital and at the annexe, signed in at the annexe: the group's
    /// helpline desk. The annexe is added to its facilities straight in the database, where no second administrator waits.
    /// </summary>
    private async Task<ApiClient> DeskAtAsync(Guid annexe)
    {
        var name = "it-helpline-" + Guid.NewGuid().ToString("N")[..8];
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

    /// <summary>The id of each line of the order, by its service's code.</summary>
    private static async Task<Dictionary<string, Guid>> LineIdsAsync(ApiClient doctor, Guid orderId) =>
        (await doctor.GetAsync<OrderDto>($"{Orders}/{orderId}")).Items.ToDictionary(i => i.ServiceCode, i => i.Id);

    /// <summary>The status and cancellation reason of each line of the order, by its service's code, as the doctor reads them.</summary>
    private static async Task<Dictionary<string, (OrderItemStatus Status, string? CancelReason)>> LinesAsync(ApiClient doctor, Guid orderId) =>
        (await doctor.GetAsync<OrderDto>($"{Orders}/{orderId}")).Items.ToDictionary(i => i.ServiceCode, i => (i.Status, i.CancelReason));

    /// <summary>The patient's one lab accession, made from the check-up's order, as the main hospital's laboratory reads it.</summary>
    private static async Task<LabOrderDetail> AccessionAsync(ApiClient lab, Guid patientId)
    {
        var listed = (await lab.GetAsync<PagedResult<LabOrderListItem>>($"/api/v1/lab/orders?patientId={patientId}")).Items.ShouldHaveSingleItem();
        return await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{listed.Id}");
    }

    private static Task<ResultSheet> SheetAsync(ApiClient lab, Guid sampleId) => lab.GetAsync<ResultSheet>($"/api/v1/lab/samples/{sampleId}/results");

    /// <summary>The facility, status and cancellation reason of the X-ray made from an order line.</summary>
    private async Task<(Guid FacilityId, ImagingStudyStatus Status, string? CancelReason)> XrayAsync(Guid orderItemId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var study = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<ImagingStudy>().IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.SourceOrderItemId == orderItemId).Select(s => new { s.FacilityId, s.Status, s.CancelReason }).SingleAsync(Ct);
        return (study.FacilityId, study.Status, study.CancelReason);
    }

    /// <summary>The facility, status and cancellation reason of the ECG made from an order line.</summary>
    private async Task<(Guid FacilityId, CardiologyStudyStatus Status, string? CancelReason)> EcgAsync(Guid orderItemId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var study = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<CardiologyStudy>().IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.SourceOrderItemId == orderItemId).Select(s => new { s.FacilityId, s.Status, s.CancelReason }).SingleAsync(Ct);
        return (study.FacilityId, study.Status, study.CancelReason);
    }

    /// <summary>Polls until the outbox has delivered (it runs every two seconds), for at most a minute.</summary>
    private static async Task<T> EventuallyAsync<T>(Func<Task<T?>> read, string failure)
        where T : class
    {
        for (var waited = TimeSpan.Zero; waited < TimeSpan.FromMinutes(1); waited += TimeSpan.FromSeconds(1))
        {
            if (await read() is { } value)
            {
                return value;
            }

            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        }

        throw new ShouldAssertException(failure);
    }

    private static string Letters(int length) => new([.. Enumerable.Range(0, length).Select(_ => (char)('A' + Random.Shared.Next(26)))]);

    private sealed record Created(Guid Id);
}
