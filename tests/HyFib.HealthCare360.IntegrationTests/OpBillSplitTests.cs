using System.Net;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Billing.Features.Packages;
using HyFib.HealthCare360.Modules.Billing.Features.Payments;
using HyFib.HealthCare360.Modules.Billing.Features.Shifts;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A visit's consultation and its investigations come out as separate OP bills (Nana Hospitals, 23 Dec 2026), through the
/// API as the counter uses them: each with its own number, payment and cancellation, whatever reaches the visit going to the
/// bill of its kind; a package, whose price covers services of both kinds, brings them together on one bill.
/// </summary>
public sealed class OpBillSplitTests(HospitalServer server)
{
    private const string Bills = "/api/v1/billing/bills";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_visit_gets_a_consultation_bill_and_an_investigation_bill_each_with_its_own_number_payment_and_cancellation()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var (consultation, dressing, blood, xray) = await ServicesAsync();
        var visit = await VisitAsync(consultation, dressing, blood, xray);

        var first = await StartAsync(billing, visit);
        first.OpKind.ShouldBe(OpBillKind.Consultation);
        Services(first).ShouldBe([consultation.Id, dressing.Id], ignoreOrder: true, "Whatever is no investigation goes with the consultation.");
        var beside = first.VisitBills.ShouldNotBeNull().ShouldHaveSingleItem();
        (beside.OpKind, beside.Status, beside.Services, beside.PatientAmount).ShouldBe((OpBillKind.Investigation, BillStatus.Draft, 2, 1_050m));
        var tests = await BillAsync(billing, beside.Id);
        Services(tests).ShouldBe([blood.Id, xray.Id], ignoreOrder: true);
        tests.VisitBills.ShouldNotBeNull().ShouldHaveSingleItem().Id.ShouldBe(first.Id);

        // A second "Start bill" opens what is there, and makes no third.
        using (var again = await billing.SendRawAsync(HttpMethod.Post, Bills, new CreateBillRequest(visit, null, null)))
        {
            again.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await again.Content.ReadAsStringAsync(Ct)).ShouldContain("billing.draft_exists");
        }

        // Each is finalized under its own number, and paying one leaves the other's due.
        tests = await FinalizeAsync(billing, tests);
        first = await FinalizeAsync(billing, first);
        first.BillNumber.ShouldNotBe(tests.BillNumber);
        (first.DueAmount, tests.DueAmount).ShouldBe((800m, 1_050m));
        await PayAsync(billing, first);
        (await BillAsync(billing, first.Id)).Status.ShouldBe(BillStatus.Paid);
        (await BillAsync(billing, tests.Id)).DueAmount.ShouldBe(1_050m);

        // Cancelling the investigations' bill frees its services alone; the next bill is of the investigations again.
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        await admin.PostAsync<BillDetail>($"{Bills}/{tests.Id}/cancel", new CancelBillRequest("Tests to be billed again", tests.Version));
        (await BillAsync(billing, first.Id)).Status.ShouldBe(BillStatus.Paid);
        var next = await StartAsync(billing, visit);
        next.OpKind.ShouldBe(OpBillKind.Investigation);
        Services(next).ShouldBe([blood.Id, xray.Id], ignoreOrder: true);
        next.VisitBills.ShouldNotBeNull().ShouldHaveSingleItem("A cancelled bill is not among the visit's bills.").Id.ShouldBe(first.Id);
    }

    [Fact]
    public async Task A_service_added_or_charged_later_goes_to_the_bill_of_its_kind()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var (consultation, dressing, blood, xray) = await ServicesAsync();
        var visit = await VisitAsync(consultation);

        var bill = await StartAsync(billing, visit);
        bill.VisitBills.ShouldNotBeNull().ShouldBeEmpty();

        // Added on the consultation's bill, a test starts the investigations' bill.
        bill = await AddAsync(billing, bill, blood);
        Services(bill).ShouldBe([consultation.Id]);
        var tests = bill.VisitBills.ShouldNotBeNull().ShouldHaveSingleItem();
        (tests.OpKind, tests.Services).ShouldBe((OpBillKind.Investigation, 1));

        // Charged meanwhile and picked up from either bill, each goes where it belongs.
        await ChargeAsync(billing, bill.PatientId, visit, dressing);
        await ChargeAsync(billing, bill.PatientId, visit, xray);
        var refreshed = await BillAsync(billing, tests.Id);
        refreshed = await billing.PostAsync<BillDetail>($"{Bills}/{tests.Id}/refresh", new BillVersionRequest(refreshed.Version));
        Services(refreshed).ShouldBe([blood.Id, xray.Id], ignoreOrder: true);
        Services(await BillAsync(billing, bill.Id)).ShouldBe([consultation.Id, dressing.Id], ignoreOrder: true);

        // An empty draft is of whatever it is given first.
        var walkIn = await PatientAsync();
        var empty = await billing.PostAsync<BillDetail>(Bills, new CreateBillRequest(null, walkIn, null));
        empty = await AddAsync(billing, empty, blood);
        empty.OpKind.ShouldBe(OpBillKind.Investigation);
        Services(empty).ShouldBe([blood.Id]);
        empty.VisitBills.ShouldNotBeNull().ShouldBeEmpty();
    }

    [Fact]
    public async Task A_package_brings_the_visits_services_on_one_bill_and_taking_it_off_bills_them_apart_again()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var (consultation, dressing, blood, _) = await ServicesAsync();
        var package = await PackageAsync("Heart check", 600m,
            new PackageInclusionInput(consultation.Id, null, null, null, null), new PackageInclusionInput(blood.Id, null, null, null, null));
        var visit = await VisitAsync(consultation, dressing, blood);
        var bill = await StartAsync(billing, visit);
        var testsId = bill.VisitBills.ShouldNotBeNull().ShouldHaveSingleItem().Id;

        var priced = await server.SetBillPackageAsync(billing, bill, package.Id);
        priced.OpKind.ShouldBe(OpBillKind.Whole);
        priced.Lines.Where(l => l.Category != ServiceCategory.Package).Select(l => l.ServiceItemId).ShouldBe([consultation.Id, dressing.Id, blood.Id], ignoreOrder: true);
        priced.PackageCoveredAmount.ShouldBe(850m, "The package covers the consultation and the blood test.");
        priced.PatientAmount.ShouldBe(900m, "The package's ₹600 and the ₹300 dressing beyond it.");
        priced.VisitBills.ShouldNotBeNull().ShouldBeEmpty();
        using (var gone = await billing.SendRawAsync(HttpMethod.Get, $"{Bills}/{testsId}"))
        {
            gone.StatusCode.ShouldBe(HttpStatusCode.NotFound, "The draft the package emptied is discarded.");
        }

        var apart = await server.SetBillPackageAsync(billing, priced, null);
        apart.OpKind.ShouldBe(OpBillKind.Consultation);
        Services(apart).ShouldBe([consultation.Id, dressing.Id], ignoreOrder: true);
        apart.PatientAmount.ShouldBe(800m);
        var tests = await BillAsync(billing, apart.VisitBills.ShouldNotBeNull().ShouldHaveSingleItem().Id);
        (tests.OpKind, tests.PatientAmount).ShouldBe((OpBillKind.Investigation, 350m));
        Services(tests).ShouldBe([blood.Id]);

        // While a package asked for one draft waits, neither is finalized: once approved it takes the services of both.
        var ask = new SetBillPackageRequest(package.Id, apart.Version, "Fixed-price package agreed with the patient");
        using (var asked = await billing.SendRawAsync(HttpMethod.Put, $"{Bills}/{apart.Id}/package", ask))
        {
            asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync(Ct));
        }

        using var refused = await billing.SendRawAsync(HttpMethod.Post, $"{Bills}/{tests.Id}/finalize", new BillVersionRequest(tests.Version));
        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("billing.package_pending");
    }

    [Fact]
    public async Task Without_a_visit_too_a_package_waiting_on_one_draft_holds_up_the_other_and_then_takes_its_services()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var (consultation, _, blood, _) = await ServicesAsync();
        var package = await PackageAsync("Walk-in check", 600m,
            new PackageInclusionInput(consultation.Id, null, null, null, null), new PackageInclusionInput(blood.Id, null, null, null, null));
        var bill = await billing.PostAsync<BillDetail>(Bills, new CreateBillRequest(null, await PatientAsync(), null));
        bill = await AddAsync(billing, bill, consultation);
        bill = await AddAsync(billing, bill, blood);
        var tests = await BillAsync(billing, bill.VisitBills.ShouldNotBeNull().ShouldHaveSingleItem().Id);

        var path = $"{Bills}/{bill.Id}/package";
        Guid approvalId;
        using (var asked = await billing.SendRawAsync(HttpMethod.Put, path, new SetBillPackageRequest(package.Id, bill.Version, "Fixed-price package agreed with the patient")))
        {
            asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync(Ct));
            approvalId = (await ApiClient.ReadAsync<ApprovalRequestDto>(asked, HttpMethod.Put, path)).Id;
        }

        using (var refused = await billing.SendRawAsync(HttpMethod.Post, $"{Bills}/{tests.Id}/finalize", new BillVersionRequest(tests.Version)))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync(Ct));
            (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("billing.package_pending");
        }

        await server.ApproveAsAccountantAsync(approvalId);
        var priced = await BillAsync(billing, bill.Id);
        priced.PatientAmount.ShouldBe(600m, "The package covers the consultation and the blood test: neither is charged beside it.");
        priced.VisitBills.ShouldNotBeNull().ShouldBeEmpty();
    }

    private static IEnumerable<Guid> Services(BillDetail bill) => bill.Lines.Select(l => l.ServiceItemId);

    private static Task<BillDetail> BillAsync(ApiClient client, Guid id) => client.GetAsync<BillDetail>($"{Bills}/{id}");

    /// <summary>"Start bill" on the visit, with every service it has.</summary>
    private static Task<BillDetail> StartAsync(ApiClient billing, Guid visitId) =>
        billing.PostAsync<BillDetail>(Bills, new CreateBillRequest(visitId, null, null));

    private static Task<BillDetail> FinalizeAsync(ApiClient billing, BillDetail draft) =>
        billing.PostAsync<BillDetail>($"{Bills}/{draft.Id}/finalize", new BillVersionRequest(draft.Version));

    private static Task<BillDetail> AddAsync(ApiClient billing, BillDetail draft, ServiceItemDto service) =>
        billing.PostAsync<BillDetail>($"{Bills}/{draft.Id}/lines", new AddBillLineRequest(service.Id, 1m, null, null, null, null, draft.Version));

    private static Task<ChargeDto> ChargeAsync(ApiClient billing, Guid patientId, Guid visitId, ServiceItemDto service) =>
        billing.PostAsync<ChargeDto>("/api/v1/billing/charges", new PostChargeRequest(patientId, visitId, null, service.Id, 1m, null, null, null, null, null));

    /// <summary>The patient pays the whole bill by UPI, on the billing desk's counter shift.</summary>
    private static async Task PayAsync(ApiClient billing, BillDetail bill)
    {
        using var current = await billing.SendRawAsync(HttpMethod.Get, "/api/v1/billing/shifts/current");
        if (current.StatusCode == HttpStatusCode.NoContent)
        {
            await billing.PostAsync<ShiftDto>("/api/v1/billing/shifts/open", new OpenShiftRequest("OP counter 1", OpeningFloat: 0m));
        }

        await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new CollectPaymentRequest(
            bill.Id, [new PaymentLineInput(PaymentMode.Upi, bill.DueAmount, "UTR" + Digits(9), null, null, null, null, null)], null));
    }

    /// <summary>This test's own services: a ₹500 consultation, a ₹300 dressing, a ₹350 blood test and a ₹700 X-ray.</summary>
    private async Task<(ServiceItemDto Consultation, ServiceItemDto Dressing, ServiceItemDto Blood, ServiceItemDto Xray)> ServicesAsync()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        return (
            await ServiceAsync(admin, "Consultation (split)", ServiceCategory.Consultation, 500m),
            await ServiceAsync(admin, "Dressing (split)", ServiceCategory.Procedure, 300m),
            await ServiceAsync(admin, "Blood count (split)", ServiceCategory.Laboratory, 350m),
            await ServiceAsync(admin, "Chest X-ray (split)", ServiceCategory.Radiology, 700m));
    }

    private Task<ServiceItemDto> ServiceAsync(ApiClient admin, string name, ServiceCategory category, decimal price) =>
        server.CreateServiceAsync(admin, new SaveServiceItemRequest($"SP-{Letters(8)}", name, null, category, null, price, 0m, null, true, false, null, true, null));

    private async Task<PackageDetail> PackageAsync(string name, decimal price, params PackageInclusionInput[] inclusions)
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var item = await ServiceAsync(admin, name, ServiceCategory.Package, price);
        return await server.SavePackageAsync(admin, new SavePackageRequest(
            $"PKG-{Letters(8)}", name, item.Id, price, null, null, PackageUse.OutPatient, null, true, inclusions, null));
    }

    /// <summary>A new patient's visit, self-paying, with only these services on it.</summary>
    private async Task<Guid> VisitAsync(params ServiceItemDto[] services)
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var patientId = await PatientAsync();
        var visit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", new CreateVisitRequest(
            patientId, VisitType.HealthCheckup, null, null, null, PayerType.Self, null, ReferralSource.Self,
            null, null, false, null, null, TokenPriority.Normal, IssueToken: false, NotifyPatient: false));
        var billing = await server.SignInAsync(Users.Billing);

        // The registration fee of a first visit is charged by itself: it would be on the consultation's bill.
        foreach (var fee in (await billing.GetAsync<PagedResult<ChargeDto>>($"/api/v1/billing/charges?visitId={visit.Id}")).Items)
        {
            using var cancelled = await billing.SendRawAsync(HttpMethod.Post, $"/api/v1/billing/charges/{fee.Id}/cancel", new CancelChargeRequest("Not part of this test"));
            cancelled.StatusCode.ShouldBe(HttpStatusCode.NoContent, await cancelled.Content.ReadAsStringAsync(Ct));
        }

        foreach (var service in services)
        {
            await ChargeAsync(billing, patientId, visit.Id, service);
        }

        return visit.Id;
    }

    private async Task<Guid> PatientAsync()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var created = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mrs.", FirstName: TestPatients.FirstName("Meena"), MiddleName: null, LastName: "Split" + Letters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1970, 1, 1).AddDays(Random.Shared.Next(365 * 20)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: false));
        return created.Id;
    }

    private static string Letters(int length) => new([.. Enumerable.Range(0, length).Select(_ => (char)('A' + Random.Shared.Next(26)))]);

    private static string Digits(int length) => new([.. Enumerable.Range(0, length).Select(_ => (char)('0' + Random.Shared.Next(10)))]);
}
