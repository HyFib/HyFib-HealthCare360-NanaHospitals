using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Billing.Features.EInvoices;
using HyFib.HealthCare360.Modules.Billing.Features.Insurance;
using HyFib.HealthCare360.Modules.Billing.Features.Payments;
using HyFib.HealthCare360.Modules.Billing.Features.Shifts;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A refund goes back the way the money came in (MB-05): cash only for what was paid in cash, a card or UPI reversal only
/// for what was paid that way, and a bank transfer or cheque to the patient for any of it. And a bill cancelled and refunded
/// in full is as cancelled for its e-invoice as one that had nothing to refund: it needs no IRN.
/// </summary>
public sealed class RefundPayoutModeTests(HospitalServer server)
{
    private const string Bills = "/api/v1/billing/bills";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_refund_goes_back_the_way_the_money_came_in_or_to_the_patients_bank()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var billing = await server.SignInAsync(Users.Billing);
        var accountant = await server.SignInAsync(Users.Accountant);
        await OpenShiftAsync(billing);

        // ₹1,000 paid ₹800 by card and ₹200 by UPI, then the bill cancelled: the ₹1,000 is to be paid back.
        var split = await FinalizedBillAsync(admin, billing, 1_000m);
        await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new CollectPaymentRequest(split.Id, [Card(800m), Upi(200m)], null));
        var splitRefund = await CancelledAndApprovedAsync(admin, billing, accountant, split);

        // Not from the drawer, nothing came in cash; not to the card or by UPI alone, neither took it all.
        (await RefusedAsync(billing, splitRefund, new PayRefundRequest(PaymentMode.Cash, null))).ShouldBe(
            "Nothing paid for this bill came in cash, so the ₹1,000.00 refund cannot go back that way. "
            + "A refund is paid out one way, and no single way it came in holds all of it. Reject it and ask for separate refunds of at most "
            + "₹800.00 by card and ₹200.00 by UPI, or pay it into the patient's bank account, by bank transfer or cheque.");
        (await RefusedAsync(billing, splitRefund, new PayRefundRequest(PaymentMode.Card, "RRN" + Digits(9))))
            .ShouldStartWith("Only ₹800.00 paid for this bill came by card, so the ₹1,000.00 refund cannot go back that way.");

        // Into the patient's bank account, all of it.
        await billing.PostAsync($"/api/v1/billing/refunds/{splitRefund}/pay", new PayRefundRequest(PaymentMode.NetBanking, "NEFT" + Digits(10)));
        (await billing.GetAsync<RefundDto>($"/api/v1/billing/refunds/{splitRefund}")).Mode.ShouldBe(PaymentMode.NetBanking);

        // ₹500 paid by card, the bill cancelled: not in cash, but reversed to the card.
        var card = await FinalizedBillAsync(admin, billing, 500m);
        await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new CollectPaymentRequest(card.Id, [Card(500m)], null));
        var cardRefund = await CancelledAndApprovedAsync(admin, billing, accountant, card);
        (await RefusedAsync(billing, cardRefund, new PayRefundRequest(PaymentMode.Cash, null)))
            .ShouldStartWith("Nothing paid for this bill came in cash, so the ₹500.00 refund cannot go back that way. Pay it back the way it came in: by card (₹500.00);");
        await billing.PostAsync($"/api/v1/billing/refunds/{cardRefund}/pay", new PayRefundRequest(PaymentMode.Card, "RRN" + Digits(9)));
        (await billing.GetAsync<RefundDto>($"/api/v1/billing/refunds/{cardRefund}")).Status.ShouldBe(RefundStatus.Paid);
    }

    [Fact]
    public async Task A_b2b_bill_cancelled_and_refunded_in_full_needs_no_irn()
    {
        await using var einvoicing = await server.EInvoicingAsync(EInvoicing.Today().AddDays(-1), Ct);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var billing = await server.SignInAsync(Users.Billing);
        var accountant = await server.SignInAsync(Users.Accountant);
        await OpenShiftAsync(billing);

        // A company with a GSTIN pays for a lounge with GST, the patient a tenth of it by UPI: a B2B tax invoice.
        var lounge = await server.CreateServiceAsync(admin, new SaveServiceItemRequest(
            $"SV-{Letters(8)}", "Executive lounge access", null, ServiceCategory.Miscellaneous, null, 1_000m, 18m, "999799", true, false, null, true, null));
        var company = await server.CreatePayerAsync(admin, new SavePayerRequest(
            $"CO{Letters(8).ToUpperInvariant()}", $"Malabar Traders {Letters(6).ToUpperInvariant()} Ltd", PayerCategory.Corporate, "Anil Menon", "9876543210",
            null, "4/12 MG Road, Ernakulam, Kochi, Kerala 682016", EInvoicing.KeralaCompany, null, CreditDays: 30, DefaultCoPayPercent: 0m, PortalUrl: null,
            IsActive: true, Notes: null, Version: null));
        var bill = await CompanyBillAsync(billing, company, lounge);
        bill.PatientAmount.ShouldBeGreaterThan(0m);
        (await billing.GetAsync<EInvoiceDetail>($"{EInvoicing.Register}/bill/{bill.Id}")).State.ShouldBe(EInvoiceState.Pending);
        await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new CollectPaymentRequest(bill.Id, [Upi(bill.PatientAmount)], null));

        // Cancelled before its IRN was asked for, and the patient's share paid back by UPI: the bill is Refunded.
        var refund = await CancelledAndApprovedAsync(admin, billing, accountant, bill);
        await billing.PostAsync($"/api/v1/billing/refunds/{refund}/pay", new PayRefundRequest(PaymentMode.Upi, "UTR" + Digits(9)));
        (await billing.GetAsync<BillDetail>($"{Bills}/{bill.Id}")).Status.ShouldBe(BillStatus.Refunded);

        // It is no invoice any more: the register does not wait for an IRN for it.
        (await billing.GetAsync<EInvoiceDetail>($"{EInvoicing.Register}/bill/{bill.Id}")).State.ShouldBe(EInvoiceState.NotNeeded);
    }

    /// <summary>The hospital administrator cancels the bill; its refund, asked for by the cancellation, approved by the accountant.</summary>
    private static async Task<Guid> CancelledAndApprovedAsync(ApiClient admin, ApiClient billing, ApiClient accountant, BillDetail bill)
    {
        var current = await billing.GetAsync<BillDetail>($"{Bills}/{bill.Id}");
        await admin.PostAsync<BillDetail>($"{Bills}/{bill.Id}/cancel", new CancelBillRequest("Billed in error", current.Version));
        var refund = (await billing.GetAsync<BillDetail>($"{Bills}/{bill.Id}")).Refunds.ShouldHaveSingleItem();
        await accountant.PostAsync($"/api/v1/billing/refunds/{refund.Id}/approve", new ApproveRefundRequest(null));
        return refund.Id;
    }

    /// <summary>Pays the refund as asked, is refused as money going back another way than it came (422), and returns why.</summary>
    private static async Task<string> RefusedAsync(ApiClient billing, Guid refundId, PayRefundRequest request)
    {
        using var response = await billing.SendRawAsync(HttpMethod.Post, $"/api/v1/billing/refunds/{refundId}/pay", request);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, text);
        using var problem = JsonDocument.Parse(text);
        problem.RootElement.GetProperty("code").GetString().ShouldBe("billing.refund_mode");
        return problem.RootElement.GetProperty("detail").GetString().ShouldNotBeNull();
    }

    /// <summary>A new patient's OP bill for a service of the test's own at <paramref name="price"/>, finalized by the billing desk.</summary>
    private async Task<BillDetail> FinalizedBillAsync(ApiClient admin, ApiClient billing, decimal price)
    {
        var service = await server.CreateServiceAsync(admin, new SaveServiceItemRequest(
            $"SV-{Letters(8)}", "Counselling session", null, ServiceCategory.Miscellaneous, null, price, 0m, null, true, false, null, true, null));
        var draft = await billing.PostAsync<BillDetail>(Bills, new CreateBillRequest(null, await PatientAsync(), null));
        draft = await billing.PostAsync<BillDetail>($"{Bills}/{draft.Id}/lines", new AddBillLineRequest(service.Id, 1m, null, null, null, null, draft.Version));
        return await billing.PostAsync<BillDetail>($"{Bills}/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
    }

    /// <summary>A health check-up visit the company pays for, with a tenth co-pay, of one charge of <paramref name="service"/>, finalized.</summary>
    private async Task<BillDetail> CompanyBillAsync(ApiClient billing, PayerDetail company, ServiceItemDto service)
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var patientId = await PatientAsync();
        await server.VerifiedPolicyAsync(patientId, company.Id, 10m);
        var visit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", new CreateVisitRequest(
            patientId, VisitType.HealthCheckup, null, null, null, PayerType.Corporate, company.Id, ReferralSource.Corporate, null, null, false, null, null,
            TokenPriority.Normal, IssueToken: false, NotifyPatient: false));
        await billing.PostAsync<ChargeDto>("/api/v1/billing/charges", new PostChargeRequest(patientId, visit.Id, null, service.Id, 1m, null, null, null, null, null));
        var draft = await billing.PostAsync<BillDetail>(Bills, new CreateBillRequest(visit.Id, null, null));
        return await billing.PostAsync<BillDetail>($"{Bills}/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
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

    /// <summary>The billing desk's counter shift, opened if no test has opened it yet: money is collected on a shift.</summary>
    private static async Task OpenShiftAsync(ApiClient billing)
    {
        using var current = await billing.SendRawAsync(HttpMethod.Get, "/api/v1/billing/shifts/current");
        if (current.StatusCode == HttpStatusCode.NoContent)
        {
            await billing.PostAsync<ShiftDto>("/api/v1/billing/shifts/open", new OpenShiftRequest("OP counter 1", OpeningFloat: 0m));
        }
    }

    private static PaymentLineInput Card(decimal amount) => new(PaymentMode.Card, amount, null, "4242", "Visa", null, null, null);

    private static PaymentLineInput Upi(decimal amount) => new(PaymentMode.Upi, amount, "UTR" + Digits(9), null, null, null, null, null);

    private static string Letters(int count) => new(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))).ToArray());

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));
}
