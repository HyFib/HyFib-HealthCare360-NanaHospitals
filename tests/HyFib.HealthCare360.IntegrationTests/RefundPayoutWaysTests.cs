using System.Text.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Gateway;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Features.Payments;
using HyFib.HealthCare360.Modules.Billing.Features.Shifts;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Masters;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// The pay-refund dialog asks the server which ways a refund may go back (<c>GET /refunds/{id}/payout-ways</c>): what is left
/// to pay back each way the money came in, and whether that way holds all of it. It offers first only a way that does, else
/// a bank transfer; and a refund of a stay's bill is weighed against all the stay's money, its advances included.
/// </summary>
public sealed class RefundPayoutWaysTests(HospitalServer server)
{
    private const string Bills = "/api/v1/billing/bills";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_refund_no_single_way_holds_is_offered_a_bank_transfer_first()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var billing = await server.SignInAsync(Users.Billing);
        var accountant = await server.SignInAsync(Users.Accountant);
        await OpenShiftAsync(billing);

        // ₹1,000 paid ₹800 by card and ₹200 by UPI, then the bill cancelled: neither way holds the ₹1,000.
        var service = await server.CreateServiceAsync(admin, new SaveServiceItemRequest(
            $"SV-{Letters(8)}", "Counselling session", null, ServiceCategory.Miscellaneous, null, 1_000m, 0m, null, true, false, null, true, null));
        var draft = await billing.PostAsync<BillDetail>(Bills, new CreateBillRequest(null, await PatientAsync(), null));
        draft = await billing.PostAsync<BillDetail>($"{Bills}/{draft.Id}/lines", new AddBillLineRequest(service.Id, 1m, null, null, null, null, draft.Version));
        var bill = await billing.PostAsync<BillDetail>($"{Bills}/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
        await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new CollectPaymentRequest(bill.Id,
            [new PaymentLineInput(PaymentMode.Card, 800m, null, "4242", "Visa", null, null, null), new PaymentLineInput(PaymentMode.Upi, 200m, "UTR" + Digits(9), null, null, null, null, null)], null));
        var refundId = await CancelledAndApprovedAsync(admin, billing, accountant, bill.Id);

        var ways = await billing.GetAsync<RefundPayoutWays>($"/api/v1/billing/refunds/{refundId}/payout-ways");
        (ways.Amount, ways.Stay, ways.Preferred).ShouldBe((1_000m, false, PaymentMode.NetBanking));
        ways.Ways.Select(w => (w.Mode, w.Left, w.Covers)).ShouldBe(
            [(PaymentMode.Card, 800m, false), (PaymentMode.Upi, 200m, false), (PaymentMode.NetBanking, null, true), (PaymentMode.Cheque, null, true)]);
    }

    [Fact]
    public async Task A_refund_of_a_stays_bill_is_offered_the_ways_the_stays_money_came_in()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var (refundId, _) = await StayBillRefundAsync(new PaymentLineInput(PaymentMode.Cash, 5_000m, null, null, null, null, null, null));

        // The bill's refund is weighed against the stay's money: the advance's cash holds all of it, and is offered first.
        var ways = await billing.GetAsync<RefundPayoutWays>($"/api/v1/billing/refunds/{refundId}/payout-ways");
        (ways.Stay, ways.Preferred).ShouldBe((true, PaymentMode.Cash));
        ways.Ways.Single(w => w.Mode == PaymentMode.Cash).ShouldSatisfyAllConditions(w => w.Left.ShouldBe(5_000m), w => w.Covers.ShouldBeTrue());
        ways.Ways.Single(w => w.Mode == PaymentMode.Card).Covers.ShouldBeTrue();
        ways.Ways.ShouldNotContain(w => w.Mode == PaymentMode.PaymentGateway);
    }

    [Fact]
    public async Task Two_payouts_of_a_stays_money_are_weighed_one_after_the_other()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var (refundId, interim) = await StayBillRefundAsync(new PaymentLineInput(PaymentMode.Cash, 5_000m, null, null, null, null, null, null));

        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await using (var other = await db.Database.BeginTransactionAsync(Ct))
        {
            // Another refund of the stay is being paid out in cash, and holds the stay's money while it is.
            var otherRefund = await db.Set<Refund>().IgnoreQueryFilters().SingleAsync(r => r.Id == refundId, Ct);
            await RefundPayouts.LockAsync(db, otherRefund, Ct);
            var paying = billing.SendRawAsync(HttpMethod.Post, $"/api/v1/billing/refunds/{refundId}/pay", new PayRefundRequest(PaymentMode.Cash, null));
            await WaitingOrDoneAsync(paying);

            // It pays back all of the stay's cash, ₹5,000 of its advance.
            var now = DateTimeOffset.UtcNow;
            var deposit = Refund.Request(interim.FacilityId, "ITRF" + Letters(12).ToUpperInvariant(), RefundPurpose.Deposit, interim.PatientId, null,
                interim.IpAccountId, 5_000m, "Advance not needed", Guid.CreateVersion7(), "Cashier", now);
            deposit.Approve(Guid.CreateVersion7(), null, now).IsSuccess.ShouldBeTrue();
            deposit.MarkPaid(PaymentMode.Cash, null, null, null, null, now).IsSuccess.ShouldBeTrue();
            db.Add(deposit);
            await db.SaveChangesAsync(Ct);
            await other.CommitAsync(Ct);

            // Let through once that is saved, this refund finds no cash left to go back by.
            using var response = await paying;
            var text = await response.Content.ReadAsStringAsync(Ct);
            response.StatusCode.ShouldBe(System.Net.HttpStatusCode.UnprocessableEntity, text);
            text.ShouldContain("billing.refund_mode");
        }
    }

    [Fact]
    public async Task A_stay_bills_refund_goes_back_through_the_gateway_that_took_the_stays_advance()
    {
        await using var gateway = await PaymentsToSimulatorAsync();
        var billing = await server.SignInAsync(Users.Billing);
        var (refundId, _) = await StayBillRefundAsync(null);

        // The advance was paid online: the gateway way holds the refund and is offered first, and the payout reverses it.
        var ways = await billing.GetAsync<RefundPayoutWays>($"/api/v1/billing/refunds/{refundId}/payout-ways");
        (ways.Preferred, ways.Ways.Single(w => w.Mode == PaymentMode.PaymentGateway).Covers).ShouldBe((PaymentMode.PaymentGateway, true));
        using var paid = await billing.SendRawAsync(HttpMethod.Post, $"/api/v1/billing/refunds/{refundId}/pay", new PayRefundRequest(PaymentMode.PaymentGateway, null));
        paid.StatusCode.ShouldBe(System.Net.HttpStatusCode.NoContent, await paid.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>
    /// A self-paying stay whose advance is <paramref name="advance"/> (or ₹5,000 paid online through a payment link when
    /// null), and an interim bill of today paid by card, then cancelled: its refund, approved, and the bill.
    /// </summary>
    private async Task<(Guid RefundId, BillDetail Interim)> StayBillRefundAsync(PaymentLineInput? advance)
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var billing = await server.SignInAsync(Users.Billing);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var accountant = await server.SignInAsync(Users.Accountant);
        await OpenShiftAsync(billing);

        var consultantId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var ward = (await frontOffice.GetAsync<List<WardDto>>("/api/v1/inpatient/wards")).Single(w => w.Code == "GWM");
        var bed = await TestBeds.AddAsync(server, ward.Id);
        var admission = await frontOffice.PostAsync<AdmissionCreated>("/api/v1/inpatient/admissions", new AdmitPatientRequest(
            PatientId: await PatientAsync(), BedId: bed.BedId, Type: AdmissionType.Elective, Source: AdmissionSource.OutPatient, SourceVisitId: null,
            DepartmentId: null, AdmittingPractitionerId: consultantId, ConsultantPractitionerId: consultantId,
            ProvisionalDiagnosis: "Cellulitis of the right leg", ReferredBy: null, PayerType: PayerType.Self, PayerId: null, PolicyNumber: null,
            IsMlc: false, MlcNumber: null, ExpectedDischargeDate: null, AttendantName: null, AttendantRelation: null, AttendantPhone: null,
            AdmittedAt: null, Notes: null));
        var account = await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/by-admission/{admission.Id}");
        if (advance is not null)
        {
            await billing.PostAsync<ReceiptDto>($"/api/v1/billing/ip-accounts/{account.Id}/deposits", new CollectDepositRequest([advance], "Advance at admission"));
        }
        else
        {
            var link = await billing.PostAsync<GatewayOrderDto>("/api/v1/billing/payment-links", new CreatePaymentLinkRequest(null, account.Id, 5_000m, false, false));
            (await billing.PostAsync<GatewayOrderDto>($"/api/v1/billing/payment-links/{link.Id}/refresh")).Status.ShouldBe(GatewayOrderStatus.Paid);
        }

        var visit = await doctor.PostAsync<ConsultantVisitDto>($"/api/v1/inpatient/admissions/{admission.Id}/consultant-visits",
            new RecordConsultantVisitRequest(null, null, "Seen on the ward round"));
        visit.IsCharged.ShouldBeTrue(visit.ChargeError);
        var interim = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/interim-bills", new CreateInterimBillRequest(null));
        interim = await billing.PostAsync<BillDetail>($"{Bills}/{interim.Id}/finalize", new BillVersionRequest(interim.Version));
        await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new CollectPaymentRequest(interim.Id,
            [new PaymentLineInput(PaymentMode.Card, interim.DueAmount, null, "4242", "Visa", null, null, null)], null));
        return (await CancelledAndApprovedAsync(admin, billing, accountant, interim.Id), interim);
    }

    /// <summary>Waits until the request waits for an advisory lock, or is answered without waiting.</summary>
    private async Task WaitingOrDoneAsync(Task<HttpResponseMessage> request)
    {
        for (var waited = TimeSpan.Zero; waited < TimeSpan.FromMinutes(1); waited += TimeSpan.FromMilliseconds(100))
        {
            if (request.IsCompleted)
            {
                return;
            }

            await using var scope = server.Services.CreateAsyncScope();
            var waiting = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Database
                .SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM pg_locks WHERE locktype = 'advisory' AND NOT granted""").SingleAsync(Ct);
            if (waiting > 0)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), Ct);
        }

        throw new ShouldAssertException("The payout neither waited for the stay's lock nor was answered within a minute.");
    }

    /// <summary>Online payments go to the training gateway for the rest of the test; then the settings are put back.</summary>
    private async Task<IAsyncDisposable> PaymentsToSimulatorAsync()
    {
        const string key = "integrations.payment";
        const string secretKey = "integrations.payment.secret";
        var admin = await server.SignInAsync(Users.Admin);
        var before = (await admin.GetAsync<List<SettingDto>>($"/api/v1/admin/settings?prefix={key}"))
            .FirstOrDefault(s => s.Key == key && s.FacilityId is null)?.Value;
        await server.SaveSettingAsync(admin, key, new SaveSettingRequest(
            new JsonObject { ["enabled"] = true, ["provider"] = "simulator", ["simulatorSettlementDays"] = 0 }, null, false, null));
        await server.SaveSettingAsync(admin, secretKey, new SaveSettingRequest(
            new JsonObject { ["simulatorSecret"] = "integration-test-simulator-key" }, null, true, null));
        return new Restore(async () =>
        {
            await server.SaveSettingAsync(admin, key, new SaveSettingRequest(before?.DeepClone() ?? new JsonObject { ["enabled"] = false }, null, false, null));
            await server.SaveSettingAsync(admin, secretKey, new SaveSettingRequest(new JsonObject(), null, true, null));
        });
    }

    private static async Task<Guid> CancelledAndApprovedAsync(ApiClient admin, ApiClient billing, ApiClient accountant, Guid billId)
    {
        var current = await billing.GetAsync<BillDetail>($"{Bills}/{billId}");
        await admin.PostAsync<BillDetail>($"{Bills}/{billId}/cancel", new CancelBillRequest("Billed in error", current.Version));
        var refund = (await billing.GetAsync<BillDetail>($"{Bills}/{billId}")).Refunds.ShouldHaveSingleItem();
        await accountant.PostAsync($"/api/v1/billing/refunds/{refund.Id}/approve", new ApproveRefundRequest(null));
        return refund.Id;
    }

    private async Task<Guid> PatientAsync()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        return (await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mr.", FirstName: TestPatients.FirstName("Suresh"), MiddleName: null, LastName: "Refund" + Letters(8), Gender: Gender.Male,
            DateOfBirth: new DateOnly(1975, 1, 1).AddDays(Random.Shared.Next(365 * 20)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null,
            BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null, AbhaNumber: null,
            AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false))).Id;
    }

    private static async Task OpenShiftAsync(ApiClient billing)
    {
        using var current = await billing.SendRawAsync(HttpMethod.Get, "/api/v1/billing/shifts/current");
        if (current.StatusCode == System.Net.HttpStatusCode.NoContent)
        {
            await billing.PostAsync<ShiftDto>("/api/v1/billing/shifts/open", new OpenShiftRequest("OP counter 1", OpeningFloat: 0m));
        }
    }

    private sealed class Restore(Func<Task> restore) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await restore();
    }

    private static string Letters(int count) => new(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))).ToArray());

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));
}
