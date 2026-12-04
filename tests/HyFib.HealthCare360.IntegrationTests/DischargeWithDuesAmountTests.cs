using System.Net;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Features.Payments;
using HyFib.HealthCare360.Modules.Billing.Features.Shifts;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Management's approval to discharge a stay with dues covers the dues it was given for, however they grow past them. A
/// service charged since withdraws it when it is saved (StayChargeTests); dues that grow with no charge changing, the money of
/// a bill reversed as never received or a part-paid bill cancelled, are not covered either: the stay is not cleared for
/// discharge, the mortuary's check counts them as not approved, and management may approve again for the dues as they are.
/// </summary>
public sealed class DischargeWithDuesAmountTests(HospitalServer server)
{
    private const string Accounts = "/api/v1/billing/ip-accounts";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_payment_reversed_after_the_approval_leaves_the_stay_owing_more_than_it_covers()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
        var service = await BillingStay.ServiceAsync(server, "Wound dressing (approved dues test)", 1_000m);
        await using var stay = await BillingStay.AdmitAsync(server);
        await stay.ChargeAsync(billing, service.Id);

        // The family pays the stay's first interim bill by cheque; a second dressing is not billed yet, and management lets the
        // patient go owing it.
        var (interim, receipt) = await InterimBillPaidAsync(billing, stay, PaymentMode.Cheque, null);
        await stay.ChargeAsync(billing, service.Id);
        var account = await ApproveDuesAsync(accountant, stay);
        var cleared = await ClearanceAsync(billing, account.Id);
        (cleared.Cleared, cleared.DischargeWithDuesApproved, cleared.Outstanding, cleared.DischargeApprovedDues).ShouldBe((true, true, 1_000m, (decimal?)1_000m));

        // The cheque comes back unpaid: the interim bill owes its ₹1,000 again. No charge changed, but the stay owes ₹2,000, more
        // than was approved: it is not cleared, for the ward nor for the mortuary, and the desk sees the approval as none.
        var asked = await billing.PostAsync<ApprovalRequestDto>($"/api/v1/billing/receipts/{receipt.Id}/reversal",
            new ReverseReceiptRequest([receipt.Payments.ShouldHaveSingleItem().Id], ReversalReason.ChequeReturned, "Returned by the bank: funds insufficient."));
        await MakerChecker.ApproveAsync(accountant, asked);
        (await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{interim.Id}")).DueAmount.ShouldBe(1_000m);
        var owing = await ClearanceAsync(billing, account.Id);
        (owing.Cleared, owing.DischargeWithDuesApproved, owing.Outstanding).ShouldBe((false, false, 2_000m));
        owing.Reason.ShouldBe("Discharge with dues was approved for ₹1,000.00; the stay owes ₹2,000.00 now. It needs a new approval.");
        var (forWard, standing) = await BillingFactsAsync(stay);
        (forWard.Cleared, forWard.Outstanding).ShouldBe((false, 2_000m));
        (standing.Outstanding, standing.DuesApproved).ShouldBe((2_000m, false));

        // Management approves again, for the dues as they are now: the stay is cleared.
        await ApproveDuesAsync(accountant, stay);
        var again = await ClearanceAsync(billing, account.Id);
        (again.Cleared, again.DischargeWithDuesApproved, again.DischargeApprovedDues).ShouldBe((true, true, (decimal?)2_000m));
        (await BillingFactsAsync(stay)).Standing.DuesApproved.ShouldBeTrue();
    }

    [Fact]
    public async Task A_part_paid_bill_cancelled_after_the_approval_leaves_the_stay_owing_more_than_it_covers()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
        var hospitalAdmin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var service = await BillingStay.ServiceAsync(server, "Physiotherapy session (approved dues test)", 1_000m);
        await using var stay = await BillingStay.AdmitAsync(server);
        await stay.ChargeAsync(billing, service.Id);

        // The family pays ₹400 of the ₹1,000 interim bill, and management lets the patient go owing the other ₹600.
        var (interim, _) = await InterimBillPaidAsync(billing, stay, PaymentMode.Upi, 400m);
        var account = await ApproveDuesAsync(accountant, stay);
        (await ClearanceAsync(billing, account.Id)).ShouldSatisfyAllConditions(
            c => c.Cleared.ShouldBeTrue(),
            c => c.Outstanding.ShouldBe(600m),
            c => c.DischargeApprovedDues.ShouldBe(600m));

        // The interim bill is cancelled: its service is unbilled again, at ₹1,000, and the ₹400 paid goes back to the family.
        // No charge was posted or cancelled, but the stay owes more than was approved: it is not cleared.
        var bill = await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{interim.Id}");
        await hospitalAdmin.PostAsync<BillDetail>($"/api/v1/billing/bills/{bill.Id}/cancel", new CancelBillRequest("Billed before the discount was agreed", bill.Version));
        var owing = await ClearanceAsync(billing, account.Id);
        (owing.Cleared, owing.DischargeWithDuesApproved, owing.Outstanding, owing.UnbilledAmount).ShouldBe((false, false, 1_000m, 1_000m));
        owing.Reason.ShouldBe("Discharge with dues was approved for ₹600.00; the stay owes ₹1,000.00 now. It needs a new approval.");
        (await BillingFactsAsync(stay)).ForWard.Cleared.ShouldBeFalse();
    }

    /// <summary>
    /// The stay's services so far on an interim bill, finalized and paid at the counter: in full, or <paramref name="amount"/>
    /// of it, by <paramref name="mode"/>.
    /// </summary>
    private async Task<(BillDetail Interim, ReceiptDto Receipt)> InterimBillPaidAsync(ApiClient billing, BillingStay stay, PaymentMode mode, decimal? amount)
    {
        var account = await stay.AccountAsync(billing);
        var draft = await billing.PostAsync<BillDetail>($"{Accounts}/{account.Id}/interim-bills", new CreateInterimBillRequest(null));
        var interim = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
        await OpenShiftAsync(billing);
        var paid = amount ?? interim.DueAmount;
        var line = mode == PaymentMode.Cheque
            ? new PaymentLineInput(PaymentMode.Cheque, paid, null, null, null, Digits(6), "State Bank of India", server.Today)
            : new PaymentLineInput(mode, paid, "UTR" + Digits(9), null, null, null, null, null);
        var receipt = await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new CollectPaymentRequest(interim.Id, [line], null));
        return (interim, receipt);
    }

    /// <summary>Management lets the patient go with the stay's dues as they are now; the account as it then is.</summary>
    private static async Task<IpAccountDetail> ApproveDuesAsync(ApiClient accountant, BillingStay stay)
    {
        var account = await stay.AccountAsync(accountant);
        using (var approved = await accountant.SendRawAsync(HttpMethod.Post, $"{Accounts}/{account.Id}/discharge-approval",
                   new ApproveDischargeWithDuesRequest("Family pays at the follow-up visit", account.Version)))
        {
            approved.StatusCode.ShouldBe(HttpStatusCode.NoContent, await approved.Content.ReadAsStringAsync(Ct));
        }

        return await stay.AccountAsync(accountant);
    }

    private static Task<ClearanceDto> ClearanceAsync(ApiClient billing, Guid accountId) => billing.GetAsync<ClearanceDto>($"{Accounts}/{accountId}/clearance");

    /// <summary>What billing tells the ward (the discharge clearance) and the mortuary (the patient's dues and their approval).</summary>
    private async Task<(DischargeClearance ForWard, PatientBillStanding Standing)> BillingFactsAsync(BillingStay stay)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var billingFacts = scope.ServiceProvider.GetRequiredService<IBillingStatusProvider>();
        return (await billingFacts.GetDischargeClearanceAsync(stay.AdmissionId, Ct), await billingFacts.GetBillStandingAsync(stay.PatientId, Ct));
    }

    private static async Task OpenShiftAsync(ApiClient billing)
    {
        using var current = await billing.SendRawAsync(HttpMethod.Get, "/api/v1/billing/shifts/current");
        current.EnsureSuccessStatusCode();
        if (current.StatusCode == HttpStatusCode.NoContent)
        {
            await billing.PostAsync<ShiftDto>("/api/v1/billing/shifts/open", new OpenShiftRequest("OP billing", 0m));
        }
    }

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => Random.Shared.Next(10)));
}
