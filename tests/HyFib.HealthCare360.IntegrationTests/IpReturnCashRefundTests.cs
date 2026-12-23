using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Features.Payments;
using HyFib.HealthCare360.Modules.Billing.Features.Shifts;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Inpatient;
using HyFib.HealthCare360.Modules.Pharmacy.Features.Queue;
using HyFib.HealthCare360.Modules.Pharmacy.Services;
using HyFib.HealthCare360.Modules.SupplyChain.Domain;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Receipts;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Stores;
using HyFib.HealthCare360.Modules.SupplyChain.Features.Vendors;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DocumentText = HyFib.HealthCare360.Platform.Documents.DocumentFormat;
using PaymentMode = HyFib.HealthCare360.Modules.Billing.Domain.PaymentMode;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A cash refund at the IP pharmacy counter of paid medicine returned from the ward, over the real API and PostgreSQL. A
/// patient bought five days of tablets, which were billed and paid; the fever settled after two days and the ward sent the
/// other three days back. The return restocks the batch and credits the stay, but with the bill paid the credit sits on no
/// bill. A pharmacist asks for it in cash; the hospital administrator approves it, no pharmacist, and the approval makes a
/// bill of the returns and pays its refund in cash at counter "Pharmacy". The cash paid out is capped at the cash the stay
/// paid in; a return taken off the charges before billing has nothing to hand back. The patient leaves only once it is paid, and
/// nothing is returned after that. A stay closed after its final bill can
/// still have its late returns billed, on a supplementary bill.
/// </summary>
public sealed class IpReturnCashRefundTests(HospitalServer server)
{
    private const string Approvals = "/api/v1/approvals";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Paid_medicine_returned_from_the_ward_is_handed_back_in_cash_once_the_administrator_approves()
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var second = await server.SignInAsync(Users.SecondPharmacist);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var billing = await server.SignInAsync(Users.Billing);
        var stay = await IssuedAndPaidAsync(PaymentMode.Cash, 5m);

        // Three of the five come back sealed: restocked, and credited to the stay.
        var returned = await pharmacist.PostAsync<WardReturnCreated>($"{stay.Path}/returns",
            new WardReturnRequest([new WardReturnLineInput(stay.LineId, 3m, true)], "Fever settled, 3 days unused"));
        returned.CreditAmount.ShouldBeGreaterThan(0m);

        // The issue says it can be handed back in cash here, for what the return credited.
        var refundable = (await pharmacist.GetAsync<IpIssueDetail>(stay.Path)).Returns.Single(r => r.Id == returned.Id).Refund.ShouldNotBeNull();
        (refundable.State, refundable.Amount, refundable.RefundNumber)
            .ShouldBe((ReturnRefundState.Refundable, Math.Round(returned.CreditAmount, 0, MidpointRounding.AwayFromZero), (string?)null));

        // The pharmacist asks; the request names the patient, the medicines and the cash.
        var path = $"{stay.Path}/returns/{returned.Id}/refund";
        using var response = await pharmacist.SendRawAsync(HttpMethod.Post, path, new PharmacyReasonRequest("Fever settled after two days"));
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        var asked = await ApiClient.ReadAsync<ApprovalRequestDto>(response, HttpMethod.Post, path);
        asked.ShouldSatisfyAllConditions(
            a => a.Kind.ShouldBe("pharmacy.ip_return_refund"),
            a => a.Reason.ShouldBe("Fever settled after two days"),
            a => Detail(a, "Hand back in cash").ShouldStartWith("₹"),
            a => Detail(a, "Medicines").ShouldContain("× 3"));

        // Nothing has moved, the issue shows the request waiting, and no second request is taken for the same return.
        var waiting = await pharmacist.GetAsync<IpIssueDetail>(stay.Path);
        waiting.Pending.ShouldNotBeNull().ShouldContain(p => p.ApprovalId == asked.Id && p.Kind == "pharmacy.ip_return_refund");
        waiting.Returns.Single(r => r.Id == returned.Id).Refund.ShouldNotBeNull().State.ShouldBe(ReturnRefundState.Refundable);
        (await RefusalAsync(second, path, new PharmacyReasonRequest("Asked again"))).Code.ShouldBe("approval.already_requested");
        var billsBefore = await BillsAsync(billing, stay.AdmissionId);

        // No pharmacist approves it, neither the one who asked nor another: the hospital administrator does.
        (await RefusalAsync(pharmacist, $"{Approvals}/{asked.Id}/approve", new ApproveRequest(null, asked.Version)))
            .Status.ShouldBe(HttpStatusCode.Forbidden);
        (await RefusalAsync(second, $"{Approvals}/{asked.Id}/approve", new ApproveRequest(null, asked.Version)))
            .Status.ShouldBe(HttpStatusCode.Forbidden);
        await MakerChecker.ApproveAsync(admin, asked);

        // The return is refunded, with the refund and the bill of the returns it was paid against.
        var refunded = (await pharmacist.GetAsync<IpIssueDetail>(stay.Path)).Returns.Single(r => r.Id == returned.Id).Refund.ShouldNotBeNull();
        refunded.State.ShouldBe(ReturnRefundState.Refunded);
        refunded.RefundNumber.ShouldNotBeNullOrWhiteSpace();
        refunded.BillNumber.ShouldNotBeNullOrWhiteSpace();
        refunded.RefundedAt.ShouldNotBeNull();

        // In Billing: one new bill, finalized, self-pay, holding the return, with its refund paid in cash at the pharmacy.
        var newBill = (await BillsAsync(billing, stay.AdmissionId)).Where(b => billsBefore.All(o => o.Id != b.Id)).ShouldHaveSingleItem();
        var bill = await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{newBill.Id}");
        bill.ShouldSatisfyAllConditions(
            b => b.BillNumber.ShouldBe(refunded.BillNumber),
            b => b.IsFinalBill.ShouldBeFalse(),
            b => b.PayerId.ShouldBeNull(),
            b => b.Status.ShouldNotBe(BillStatus.Draft),
            b => b.Lines.ShouldHaveSingleItem().IsReturn.ShouldBeTrue());
        var refund = bill.Refunds.ShouldHaveSingleItem();
        (refund.RefundNumber, refund.Status, refund.Mode, refund.Amount).ShouldBe((refunded.RefundNumber, RefundStatus.Paid, (PaymentMode?)PaymentMode.Cash, refunded.Amount));
        bill.RefundableAmount.ShouldBe(0m);

        // The administrator's approval paid it at counter Pharmacy, for the pharmacist who asked; both are on the record.
        var adminId = await UserIdAsync(admin);
        var pharmacistId = await UserIdAsync(pharmacist);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var paid = await db.Set<Refund>().IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Id == refund.Id, Ct);
            (paid.Counter, paid.PaidBy, paid.RequestedBy).ShouldBe(("Pharmacy", (Guid?)adminId, (Guid?)pharmacistId));
            (await db.Set<AuditEvent>().AsNoTracking().SingleAsync(a => a.Action == "pharmacy.ip_return_refunded" && a.EntityId == returned.Id.ToString(), Ct))
                .UserId.ShouldBe(adminId);
        }

        // Paid once: the return cannot be asked for again.
        (await RefusalAsync(pharmacist, path, new PharmacyReasonRequest("Asked again"))).Code.ShouldBe("pharmacy.ip_return_not_refundable");
    }

    [Fact]
    public async Task A_return_of_medicine_sold_with_a_bill_discount_hands_back_what_the_patient_paid_and_the_receipt_says_so()
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var approver = await server.SignInAsync(Users.HospitalAdmin);
        var billing = await server.SignInAsync(Users.Billing);
        var stay = await IssuedAsync(5m);

        // The final bill gives 10% off, and the patient pays the rest in cash.
        var draft = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{stay.AccountId}/final-bill");
        BillDetail? final = null;
        await WithAdminDiscountLimitAsync(async admin =>
        {
            (await admin.PostAsync<DiscountOutcome>($"/api/v1/billing/bills/{draft.Id}/discount",
                new ApplyDiscountRequest(10m, null, null, "Staff relative", draft.Version))).Applied.ShouldBeTrue();
            var discounted = await admin.GetAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}");
            discounted.BillDiscountAmount.ShouldBeGreaterThan(0m);
            final = await admin.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(discounted.Version));
        });
        var sale = final.ShouldNotBeNull();
        await OpenShiftAsync(billing);
        await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new CollectPaymentRequest(
            sale.Id, [new PaymentLineInput(PaymentMode.Cash, sale.DueAmount, null, null, null, null, null, null)], null));
        var paidLine = sale.Lines.Single(l => !l.IsReturn && l.Quantity == 5m && l.Description.Contains("Paracetamol", StringComparison.OrdinalIgnoreCase)).NetAmount;

        // Three of the five come back. The return is worth three fifths of what was paid for the line, not of its price.
        var returned = await pharmacist.PostAsync<WardReturnCreated>($"{stay.Path}/returns",
            new WardReturnRequest([new WardReturnLineInput(stay.LineId, 3m, true)], "Fever settled, 3 days unused"));
        var refundable = (await pharmacist.GetAsync<IpIssueDetail>(stay.Path)).Returns.Single(r => r.Id == returned.Id).Refund.ShouldNotBeNull();
        refundable.State.ShouldBe(ReturnRefundState.Refundable);
        refundable.Amount.ShouldBeLessThan(returned.CreditAmount);
        Math.Abs(refundable.Amount - paidLine * 3m / 5m).ShouldBeLessThanOrEqualTo(1m);

        // The approval asks for that amount, and that is what is paid and printed.
        var asked = await pharmacist.PostAsync<ApprovalRequestDto>($"{stay.Path}/returns/{returned.Id}/refund", new PharmacyReasonRequest("Fever settled"));
        Detail(asked, "Hand back in cash").ShouldStartWith(DocumentText.Money(refundable.Amount));
        await MakerChecker.ApproveAsync(approver, asked);
        var refunded = (await pharmacist.GetAsync<IpIssueDetail>(stay.Path)).Returns.Single(r => r.Id == returned.Id).Refund.ShouldNotBeNull();
        (refunded.State, refunded.Amount).ShouldBe((ReturnRefundState.Refunded, refundable.Amount));
        var bill = (await BillsAsync(billing, stay.AdmissionId)).Single(b => b.BillNumber == refunded.BillNumber);
        var detail = await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{bill.Id}");
        detail.Lines.ShouldHaveSingleItem().LineDiscountAmount.ShouldBeLessThan(0m);
        detail.Refunds.ShouldHaveSingleItem().Amount.ShouldBe(refundable.Amount);
    }

    [Fact]
    public async Task A_return_the_stay_paid_for_by_upi_is_not_paid_out_of_the_till_and_goes_to_the_billing_desk()
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var approver = await server.SignInAsync(Users.HospitalAdmin);
        var billing = await server.SignInAsync(Users.Billing);
        var stay = await IssuedAndPaidAsync(PaymentMode.Upi, 5m);
        var returned = await pharmacist.PostAsync<WardReturnCreated>($"{stay.Path}/returns",
            new WardReturnRequest([new WardReturnLineInput(stay.LineId, 3m, true)], "Fever settled, 3 days unused"));
        var asked = await pharmacist.PostAsync<ApprovalRequestDto>($"{stay.Path}/returns/{returned.Id}/refund", new PharmacyReasonRequest("Fever settled"));
        var billsBefore = await BillsAsync(billing, stay.AdmissionId);

        // No cash came in for the stay, so none goes out of the pharmacy till: the approval fails and nothing is billed.
        (await RefusalAsync(approver, $"{Approvals}/{asked.Id}/approve", new ApproveRequest(null, asked.Version)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "billing.return_refund_cash"));
        (await BillsAsync(billing, stay.AdmissionId)).Select(b => b.Id).ShouldBe(billsBefore.Select(b => b.Id), ignoreOrder: true);
        (await pharmacist.GetAsync<IpIssueDetail>(stay.Path)).Returns.Single(r => r.Id == returned.Id).Refund.ShouldNotBeNull()
            .State.ShouldBe(ReturnRefundState.Refundable);
    }

    [Fact]
    public async Task Medicine_returned_before_billing_has_nothing_to_hand_back()
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var stay = await IssuedAsync(5m);

        // Unbilled, the return comes off the stay's charges: the patient paid nothing for it.
        var returned = await pharmacist.PostAsync<WardReturnCreated>($"{stay.Path}/returns",
            new WardReturnRequest([new WardReturnLineInput(stay.LineId, 3m, true)], "Dose reduced"));
        (await pharmacist.GetAsync<IpIssueDetail>(stay.Path)).Returns.Single(r => r.Id == returned.Id).Refund.ShouldNotBeNull()
            .State.ShouldBe(ReturnRefundState.OffTheBill);
        var refused = await RefusalAsync(pharmacist, $"{stay.Path}/returns/{returned.Id}/refund", new PharmacyReasonRequest("Dose reduced"));
        refused.ShouldBe((HttpStatusCode.UnprocessableEntity, "pharmacy.ip_return_not_refundable"));
    }

    [Fact]
    public async Task The_patient_leaves_only_once_the_refund_is_paid_and_nothing_is_returned_after_that()
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var approver = await server.SignInAsync(Users.HospitalAdmin);
        var stay = await IssuedAndPaidAsync(PaymentMode.Cash, 5m);
        (await HoldsAsync(stay.AdmissionId)).ShouldBeEmpty();

        // A strip came back open: its return waits for another pharmacist, and so does the discharge.
        var opened = await pharmacist.PostAsync<ApprovalRequestDto>($"{stay.Path}/returns",
            new WardReturnRequest([new WardReturnLineInput(stay.LineId, 1m, false)], "Strip opened on the ward"));
        (await HoldsAsync(stay.AdmissionId)).ShouldBe(["discharge.medicine_return_open"]);
        await MakerChecker.ApproveAsync(await server.SignInAsync(Users.SecondPharmacist), opened);

        // Made, it is owed to the patient in cash: the discharge waits for that instead, until the refund is approved.
        (await HoldsAsync(stay.AdmissionId)).ShouldBe(["discharge.medicine_refund_open"]);
        var returned = (await pharmacist.GetAsync<IpIssueDetail>(stay.Path)).Returns.ShouldHaveSingleItem();
        await MakerChecker.ApproveAsync(approver,
            await pharmacist.PostAsync<ApprovalRequestDto>($"{stay.Path}/returns/{returned.Id}/refund", new PharmacyReasonRequest("Strip opened, not used")));
        (await HoldsAsync(stay.AdmissionId)).ShouldBeEmpty();

        // The patient has gone home: neither a sealed nor an opened strip comes back.
        await LeftAsync(stay.AdmissionId, AdmissionStatus.Discharged);
        foreach (var sealedStrip in new[] { true, false })
        {
            (await RefusalAsync(pharmacist, $"{stay.Path}/returns", new WardReturnRequest([new WardReturnLineInput(stay.LineId, 1m, sealedStrip)], "Brought back from home")))
                .ShouldBe((HttpStatusCode.UnprocessableEntity, "pharmacy.return_after_discharge"));
        }
    }

    /// <summary>
    /// A patient who died, left against advice or absconded is not held for a return waiting for approval. Approved after they
    /// left, it is refused as one asked for then would be: the request fails, and the issue, its stock and the account stay as
    /// they were.
    /// </summary>
    [Theory]
    [InlineData(AdmissionStatus.Expired)]
    [InlineData(AdmissionStatus.Lama)]
    [InlineData(AdmissionStatus.Absconded)]
    public async Task A_return_asked_for_before_the_patient_left_suddenly_is_refused_when_it_is_approved_after(AdmissionStatus left)
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var second = await server.SignInAsync(Users.SecondPharmacist);
        var billing = await server.SignInAsync(Users.Billing);
        var stay = await IssuedAsync(5m);
        var opened = await pharmacist.PostAsync<ApprovalRequestDto>($"{stay.Path}/returns",
            new WardReturnRequest([new WardReturnLineInput(stay.LineId, 1m, false)], "Strip opened on the ward"));
        var charges = $"/api/v1/billing/charges?visitId={stay.VisitId}";
        var before = (await billing.GetAsync<PagedResult<ChargeDto>>(charges)).Items.Select(c => (c.Id, c.NetAmount)).ToList();
        await LeftAsync(stay.AdmissionId, left);

        (await RefusalAsync(second, $"{Approvals}/{opened.Id}/approve", new ApproveRequest(null, opened.Version)))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "pharmacy.return_after_discharge"));

        (await pharmacist.GetAsync<ApprovalRequestDto>($"{Approvals}/{opened.Id}")).Status.ShouldBe(ApprovalStatus.Failed);
        var issue = await pharmacist.GetAsync<IpIssueDetail>(stay.Path);
        (issue.Lines.Single().ReturnedQuantity, issue.Returns.Count, issue.Pending?.Count ?? 0).ShouldBe((0m, 0, 0));
        (await billing.GetAsync<PagedResult<ChargeDto>>(charges)).Items.Select(c => (c.Id, c.NetAmount)).ShouldBe(before, ignoreOrder: true);
    }

    [Fact]
    public async Task A_closed_stay_bills_medicine_returned_after_its_final_bill_on_a_supplementary_bill()
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var billing = await server.SignInAsync(Users.Billing);
        var stay = await IssuedAndPaidAsync(PaymentMode.Cash, 5m);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<IpAccount>().IgnoreQueryFilters()
                .Where(a => a.Id == stay.AccountId).ExecuteUpdateAsync(u => u.SetProperty(a => a.Status, IpAccountStatus.Closed), Ct)).ShouldBe(1);
        }

        await pharmacist.PostAsync<WardReturnCreated>($"{stay.Path}/returns",
            new WardReturnRequest([new WardReturnLineInput(stay.LineId, 3m, true)], "Returned at discharge"));

        // The returns alone are billed on a closed stay; before, the desk was refused and the credit waited for ever.
        var supplementary = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{stay.AccountId}/final-bill");
        supplementary.IsFinalBill.ShouldBeFalse();
        supplementary.Lines.ShouldNotBeEmpty();
        supplementary.Lines.ShouldAllBe(l => l.IsReturn);
    }

    [Fact]
    public async Task A_closed_stay_still_bills_nothing_new_when_more_than_returns_waits()
    {
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var billing = await server.SignInAsync(Users.Billing);
        var stay = await IssuedAndPaidAsync(PaymentMode.Cash, 5m);

        // One more tablet is issued after the final bill, and the stay is then closed: that is no late return, so the desk
        // is refused, as before.
        await pharmacist.PostAsync<IpIssueCreated>("/api/v1/pharmacy/ip-issues", new IpIssueRequest(
            stay.StoreId, null, null, stay.PatientId, stay.AdmissionId, stay.VisitId, [new IpIssueLineInput(stay.ItemId, 1m, null, null, null, null, false)],
            ConfirmControlledDrugs: false));
        await using (var scope = server.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<IpAccount>().IgnoreQueryFilters()
                .Where(a => a.Id == stay.AccountId).ExecuteUpdateAsync(u => u.SetProperty(a => a.Status, IpAccountStatus.Closed), Ct)).ShouldBe(1);
        }

        (await RefusalAsync(billing, $"/api/v1/billing/ip-accounts/{stay.AccountId}/final-bill", null))
            .ShouldBe((HttpStatusCode.UnprocessableEntity, "billing.ip_account_closed"));
    }

    /// <summary>The stay ended as <paramref name="status"/>: the discharge itself is other tests' (<see cref="AbscondedDischargeTests"/> and the like).</summary>
    private async Task LeftAsync(Guid admissionId, AdmissionStatus status)
    {
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Admission>().IgnoreQueryFilters()
            .Where(a => a.Id == admissionId).ExecuteUpdateAsync(u => u.SetProperty(a => a.Status, status), Ct)).ShouldBe(1);
    }

    private sealed record Stay(Guid PatientId, Guid AdmissionId, Guid VisitId, Guid AccountId, Guid StoreId, Guid ItemId, string Path, Guid LineId);

    /// <summary>A self-paying patient admitted, and tablets issued to them from the IP pharmacy, not yet billed.</summary>
    private async Task<Stay> IssuedAsync(decimal quantity)
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var pharmacist = await server.SignInAsync(Users.Pharmacist);
        var billing = await server.SignInAsync(Users.Billing);
        var patientId = await RegisterPatientAsync(frontOffice);
        var admission = await AdmitAsync(frontOffice, doctor, patientId);
        var item = await DrugClassApprovalTests.CreateAsync(admin, "Paracetamol", DrugSchedule.H, controlled: false, highAlert: false);
        var store = (await admin.GetAsync<List<StoreDto>>("/api/v1/inventory/stores")).Single(s => s.Code == "IPPH").Id;
        await ReceiveAsync(admin, store, item);
        var issued = await pharmacist.PostAsync<IpIssueCreated>("/api/v1/pharmacy/ip-issues", new IpIssueRequest(
            store, null, null, patientId, admission.Id, admission.VisitId, [new IpIssueLineInput(item, quantity, null, null, null, null, false)],
            ConfirmControlledDrugs: false));
        var path = $"/api/v1/pharmacy/ip-issues/{issued.Id}";
        var line = (await pharmacist.GetAsync<IpIssueDetail>(path)).Lines.Single();
        var account = await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/by-admission/{admission.Id}");
        return new Stay(patientId, admission.Id, admission.VisitId, account.Id, store, item, path, line.Id);
    }

    /// <summary>The tablets issued, then the stay's final bill finalized and paid in full by <paramref name="mode"/>.</summary>
    private async Task<Stay> IssuedAndPaidAsync(PaymentMode mode, decimal quantity)
    {
        var stay = await IssuedAsync(quantity);
        var billing = await server.SignInAsync(Users.Billing);
        var draft = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{stay.AccountId}/final-bill");
        var final = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
        await OpenShiftAsync(billing);
        await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new CollectPaymentRequest(
            final.Id, [new PaymentLineInput(mode, final.DueAmount, mode == PaymentMode.Cash ? null : "UTR" + Digits(9), null, null, null, null, null)], null));
        (await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{final.Id}")).DueAmount.ShouldBe(0m);
        return stay;
    }

    /// <summary>Runs <paramref name="act"/> with the hospital administrator given a 10% discount limit, as WardReturnAfterFinalBillTests does.</summary>
    private async Task WithAdminDiscountLimitAsync(Func<ApiClient, Task> act)
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var accountant = await server.SignInAsync(Users.Accountant);
        var superAdmin = await server.SignInAsync(Users.Admin);
        var adminId = await UserIdAsync(admin);
        await server.SaveDiscountLimitAsync(accountant, new SaveDiscountLimitRequest(adminId, 10m, null, "Counter cover"));
        try
        {
            await act(admin);
        }
        finally
        {
            var limit = (await superAdmin.GetAsync<List<DiscountLimitDto>>("/api/v1/billing/discount-limits")).Single(l => l.UserId == adminId);
            using var removed = await superAdmin.SendRawAsync(HttpMethod.Delete, $"/api/v1/billing/discount-limits/{limit.Id}", null);
            removed.StatusCode.ShouldBe(HttpStatusCode.NoContent, await removed.Content.ReadAsStringAsync(Ct));
        }
    }

    private static async Task OpenShiftAsync(ApiClient billing)
    {
        using var current = await billing.SendRawAsync(HttpMethod.Get, "/api/v1/billing/shifts/current");
        if (current.StatusCode == HttpStatusCode.NoContent)
        {
            await billing.PostAsync<ShiftDto>("/api/v1/billing/shifts/open", new OpenShiftRequest("OP counter 1", OpeningFloat: 0m));
        }
    }

    private static async Task<IReadOnlyList<BillListItem>> BillsAsync(ApiClient billing, Guid admissionId) =>
        (await billing.GetAsync<PagedResult<BillListItem>>($"/api/v1/billing/bills?admissionId={admissionId}")).Items;

    private static string Detail(ApprovalRequestDto request, string label) => request.Details.Single(d => d.Label == label).Value;

    private static async Task<(HttpStatusCode Status, string? Code)> RefusalAsync(ApiClient api, string path, object? body)
    {
        using var response = await api.SendRawAsync(HttpMethod.Post, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        using var problem = JsonDocument.Parse(text.Length == 0 ? "{}" : text);
        return (response.StatusCode, problem.RootElement.ValueKind == JsonValueKind.Object && problem.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null);
    }

    /// <summary>The codes of what the pharmacy holds the stay's planned discharge for.</summary>
    private async Task<IReadOnlyList<string>> HoldsAsync(Guid admissionId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var holds = await scope.ServiceProvider.GetServices<IDischargeHoldSource>().OfType<MedicineReturnDischargeHolds>().Single().HoldsAsync(admissionId, Ct);
        holds.ShouldAllBe(h => h.PlannedDischargeOnly && !h.Overridable);
        return [.. holds.Select(h => h.Code)];
    }

    private static async Task<Guid> UserIdAsync(ApiClient user) => (await user.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetGuid();

    private static async Task<Guid> RegisterPatientAsync(ApiClient frontOffice) =>
        (await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mrs.", FirstName: TestPatients.FirstName("Meena"), MiddleName: null, LastName: "Return" + Letters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1970, 1, 1).AddDays(Random.Shared.Next(365 * 20)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null,
            BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null, AbhaNumber: null,
            AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false))).Id;

    private async Task<AdmissionCreated> AdmitAsync(ApiClient frontOffice, ApiClient doctor, Guid patientId)
    {
        var consultantId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var bed = await TestBeds.AddAsync(server, "SPW");
        return await frontOffice.PostAsync<AdmissionCreated>("/api/v1/inpatient/admissions", new AdmitPatientRequest(
            PatientId: patientId, BedId: bed.BedId, Type: AdmissionType.Emergency, Source: AdmissionSource.Direct, SourceVisitId: null,
            DepartmentId: null, AdmittingPractitionerId: consultantId, ConsultantPractitionerId: consultantId,
            ProvisionalDiagnosis: "Viral fever", ReferredBy: null, PayerType: PayerType.Self, PayerId: null, PolicyNumber: null,
            IsMlc: false, MlcNumber: null, ExpectedDischargeDate: null, AttendantName: null, AttendantRelation: null, AttendantPhone: null,
            AdmittedAt: null, Notes: null));
    }

    private async Task ReceiveAsync(ApiClient storeKeeper, Guid storeId, Guid itemId)
    {
        var vendor = (await storeKeeper.GetAsync<PagedResult<VendorListItem>>("/api/v1/purchase/vendors?pageSize=100")).Items.Single(v => v.Code == "VEN-SBPD");
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await GoodsReceipts.IntoStockAsync(server, storeKeeper, new CreateGoodsReceiptRequest(
            vendor.Id, storeId, null, $"INV-{Letters(10)}", today, today, null,
            [new GoodsReceiptLineInput(itemId, null, $"B{Letters(8)}", null, today.AddYears(2), 10m, 0m, 100m, 150m, 0m, null, AcceptShortExpiry: true)],
            SendForApproval: true));
    }

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(i => i == 0 ? Random.Shared.Next(1, 10) : Random.Shared.Next(10)));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('A' + Random.Shared.Next(26))));
}
