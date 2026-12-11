using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Features.Insurance;
using HyFib.HealthCare360.Modules.Billing.Features.Packages;
using HyFib.HealthCare360.Modules.Billing.Features.Payments;
using HyFib.HealthCare360.Modules.Billing.Features.Shifts;
using HyFib.HealthCare360.Modules.Billing.Features.Tariffs;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Masters;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Integrations;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A ward return after the final bill, over the real API and PostgreSQL: an unopened ₹3,000 injection the IP pharmacy
/// takes back after the stay's final bill was finalized. After an insured stay's final bill it went on a self-pay
/// supplementary bill of -₹3,000, refundable to the patient although the insurer paid for the injection. Now it goes on
/// no other bill: it waits on the final bill, holds up no discharge, and the billing desk credits it there, split as the
/// final bill split the sale: the insurer's share off what the insurer owes, nothing to the patient. After a self-paying
/// stay's final bill it goes on the supplementary bill as before, and the patient is refunded.
/// <para>
/// A return of an item an interim bill charged is the patient's, who paid it there, whatever the stay has become since: a
/// stay moved onto an insurer, or given a package, after its interim bill. The return names the issue line it returns
/// (<see cref="ChargeRequest.ReturnOf"/>), so it is credited to the bill that charged that unit, never by name: before the
/// final bill it goes on a self-pay bill of its own and refunds the patient (the final bill's payer share and package
/// cover are not lowered), after it on the supplementary bill, and when an interim bill and the final bill charged the same
/// batch each return goes to the bill that charged its unit. After a bill discount, the patient is refunded what was paid,
/// once, whatever discount the bill of the return has; and at the concession the issue had, not the plan's of the stay now.
/// </para>
/// <para>
/// Where a return goes follows its issue as it stands when it is billed: one of a line on a draft interim bill reduces that
/// draft; one whose interim bill is cancelled goes back with its issue to the final bill, so nobody pays for what came back
/// and nobody is refunded it twice; an interim bill whose return was refunded elsewhere is not cancelled. A return naming
/// an issue of another stay keeps no reference to it.
/// </para>
/// <para>
/// A stay that pays for itself to the end has its final bill net the return, with the discount its sale had; once it is on
/// a payer, the return goes to the bill of returns. A return that names no charge (posted before the upgrade, and left on the
/// draft final bill or the bill of returns) is placed and checked by its name. A finalization of the bill of returns and a
/// cancellation of its interim bill at the same moment cannot both go through: the second waits for the first, and refuses.
/// </para>
/// </summary>
public sealed class WardReturnAfterFinalBillTests(HospitalServer server)
{
    private const decimal Price = 3_000m;
    private const string Limits = "/api/v1/billing/discount-limits";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task After_an_insured_stays_final_bill_a_ward_return_is_credited_on_it_to_the_insurer_and_refunds_the_patient_nothing()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var accountant = await server.SignInAsync(Users.Accountant);
        var company = await CompanyAsync();
        var (admission, account) = await AdmitAsync(PayerType.Corporate, company.Id);

        // The IP pharmacy issues the injection; the final bill is finalized at discharge, the company paying all of it.
        var injection = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        var issue = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, injection, 1m, "pharmacy.ip", issue);
        var final = await FinalBillAsync(billing, account);
        (final.PayerId, final.PatientAmount, final.PayerAmount).ShouldBe((company.Id, 0m, final.NetAmount));
        var injectionLine = final.Lines.Single(l => l.Description == injection);

        // What the injection came to on the final bill (₹3,000 less any concession of the stay's plan): what comes back.
        var value = injectionLine.NetAmount;
        value.ShouldBeGreaterThan(0m);

        // The ward sends it back unopened, after the final bill: the pharmacy credits the stay.
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", Guid.NewGuid().ToString());

        // Billing late services finds only the return, which the final bill charged to the company: no self-pay bill of
        // -₹3,000 for the patient, who paid nothing for it.
        using (var refused = await billing.SendRawAsync(HttpMethod.Post, $"/api/v1/billing/ip-accounts/{account.Id}/final-bill"))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await CodeAsync(refused)).ShouldBe("billing.returns_to_credit");
        }

        (await BillsAsync(billing, admission.Id)).ShouldHaveSingleItem().Id.ShouldBe(final.Id);

        // The discharge clearance and the final bill show it, waiting to be credited on the final bill; it holds nothing up.
        var clearance = await billing.GetAsync<ClearanceDto>($"/api/v1/billing/ip-accounts/{account.Id}/clearance");
        (clearance.Cleared, clearance.UnbilledCount, clearance.ReturnsToCreditCount, clearance.ReturnsToCreditAmount, clearance.FinalBillId)
            .ShouldBe((true, 0, 1, value, (Guid?)final.Id));
        var waiting = (await BillOfAsync(billing, final)).ReturnsToCredit.ShouldNotBeNull().ShouldHaveSingleItem();
        (waiting.Description, waiting.Quantity, waiting.Amount).ShouldBe(($"Returned: {injection}", 1m, value));

        // The billing desk asks for the credit; the accountant, someone else, issues it.
        using (var response = await billing.SendRawAsync(HttpMethod.Post, $"/api/v1/billing/bills/{final.Id}/return-credit",
                   new CreditReturnsRequest("Injection returned unopened to the IP pharmacy")))
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
            var asked = (await response.Content.ReadFromJsonAsync<ApprovalRequestDto>(ApiClient.Json, Ct)).ShouldNotBeNull();
            asked.Details.ShouldContain(new ApprovalDetail("Off what the payer owes", $"₹{Money.FormatInr(value)}"));
            asked.Details.ShouldContain(new ApprovalDetail("Off what the patient owes", "₹0.00"));
            await MakerChecker.ApproveAsync(accountant, asked, "Returned stock checked against the pharmacy's register");
        }

        // The credit reaches the final bill: a credit note to the company for its share, naming the injection; the company
        // owes ₹3,000 less, and the patient is refunded nothing.
        var credited = await BillOfAsync(billing, final);
        var note = credited.CreditNotes.ShouldHaveSingleItem();
        (note.Kind, note.Amount).ShouldBe((CreditNoteKind.PayerReturn, value));
        note.Lines.ShouldNotBeNull().ShouldHaveSingleItem().ShouldSatisfyAllConditions(l => l.BillLineId.ShouldBe(injectionLine.Id), l => l.Amount.ShouldBe(value));
        (credited.PayerDisallowedAmount, credited.CreditAmount, credited.RefundableAmount, credited.DueAmount).ShouldBe((value, 0m, 0m, 0m));
        credited.Refunds.ShouldBeEmpty();
        (credited.ReturnsToCredit ?? []).ShouldBeEmpty();
        (await ChargesAsync(billing, admission.Id)).Single(c => c.SourceModule == "pharmacy.ip.return")
            .ShouldSatisfyAllConditions(c => c.Status.ShouldBe(ChargeStatus.Billed), c => c.BillId.ShouldBe(final.Id));
        (await billing.GetAsync<ClearanceDto>($"/api/v1/billing/ip-accounts/{account.Id}/clearance")).ReturnsToCreditCount.ShouldBe(0);

        // In the books the credit note comes off the company's ledger, against the final bill.
        var vouchers = await accountant.GetAsync<List<AccountingVoucher>>($"/api/v1/billing/tally/day-book?date={EInvoicing.Today():yyyy-MM-dd}");
        var voucher = vouchers.Single(v => v.Number == note.Number);
        voucher.Entries.Single(e => !e.IsDebit).ShouldSatisfyAllConditions(
            e => e.Amount.ShouldBe(value),
            e => e.BillAllocations.ShouldBe([new AccountingBillAllocation(final.BillNumber, AccountingBillType.AgainstRef, value)]));
        voucher.Entries.ShouldNotContain(e => e.LedgerName == "Patient Receivables");
    }

    /// <summary>
    /// EHR-07: the credit of a ward return asked for before the patient's record was restricted (VIP) is issued only when
    /// someone who may open the record approves it. One who may not is refused, and the final bill stays as it was; once they
    /// break the glass, their approval issues the credit.
    /// </summary>
    [Fact]
    public async Task On_a_restricted_record_a_returns_credit_is_issued_only_by_an_approver_who_may_open_it()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var company = await CompanyAsync();
        var (admission, account) = await AdmitAsync(PayerType.Corporate, company.Id);
        var injection = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        await PharmacyPostsAsync(admission, account, injection, 1m, "pharmacy.ip", Guid.NewGuid().ToString());
        var final = await FinalBillAsync(billing, account);
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", Guid.NewGuid().ToString());
        var asked = await DischargeStays.AcceptedAsync(billing, HttpMethod.Post, $"/api/v1/billing/bills/{final.Id}/return-credit",
            new CreditReturnsRequest("Injection returned unopened to the IP pharmacy"));
        await RestrictedRecords.MakeVipAsync(server, account.PatientId);
        var approver = await RestrictedRecordActors.WhoMayNotOpenAsync(server, "return credits", BillingPermissions.RefundsApprove);

        await RestrictedRecordActors.ApprovedOnceTheGlassIsBrokenAsync(server, approver, asked, account.PatientId);
        await RestrictedRecords.MakeVipAsync(server, account.PatientId, vip: false);
        (await BillOfAsync(billing, final)).CreditNotes.ShouldHaveSingleItem().Kind.ShouldBe(CreditNoteKind.PayerReturn);
    }

    [Fact]
    public async Task A_return_keeps_the_gst_rate_its_charge_had_and_is_credited_against_its_line_after_the_service_rate_changed()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var accountant = await server.SignInAsync(Users.Accountant);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var company = await CompanyAsync();
        var (admission, account) = await AdmitAsync(PayerType.Corporate, company.Id);
        var kit = await server.CreateServiceAsync(admin, new SaveServiceItemRequest(
            $"SV-{Letters(8)}", "Negative-pressure wound therapy kit", null, ServiceCategory.Consumable, null, 0m, 12m, "999312", true, true, null, true, null));

        // The kit, at 12% GST, goes on the final bill, which the company pays.
        var issue = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, "NPWT kit", 1m, "pharmacy.ip", issue, serviceItemId: kit.Id);
        var final = await FinalBillAsync(billing, account);
        var line = final.Lines.Single(l => l.ServiceItemId == kit.Id);
        line.TaxRate.ShouldBe(12m);

        // The service's rate goes to 18%; then the kit comes back unopened. Its return keeps the 12% its charge had, so it gives
        // back the GST the company was billed.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<ServiceItem>().Where(s => s.Id == kit.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.TaxRate, 18m), Ct)).ShouldBe(1);
        }

        await PharmacyPostsAsync(admission, account, "Returned: NPWT kit", -1m, "pharmacy.ip.return", Guid.NewGuid().ToString(), returnOfIssueLine: issue,
            serviceItemId: kit.Id);
        (await ChargesAsync(billing, admission.Id)).Single(c => c.SourceModule == "pharmacy.ip.return").NetAmount.ShouldBe(-line.NetAmount);

        // It is credited on the final bill against the kit's line, for what the company was billed, GST and all. At 18% it
        // matched no line of the bill (a return is credited against a line at its own rate) and could not be credited.
        using (var response = await billing.SendRawAsync(HttpMethod.Post, $"/api/v1/billing/bills/{final.Id}/return-credit",
                   new CreditReturnsRequest("NPWT kit returned unopened to the IP pharmacy")))
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
            var asked = (await response.Content.ReadFromJsonAsync<ApprovalRequestDto>(ApiClient.Json, Ct)).ShouldNotBeNull();
            await MakerChecker.ApproveAsync(accountant, asked, "Returned stock checked against the pharmacy's register");
        }

        var note = (await BillOfAsync(billing, final)).CreditNotes.ShouldHaveSingleItem();
        (note.Kind, note.Amount).ShouldBe((CreditNoteKind.PayerReturn, line.NetAmount));
        note.Lines.ShouldNotBeNull().ShouldHaveSingleItem().BillLineId.ShouldBe(line.Id);
    }

    [Fact]
    public async Task After_an_insured_stays_final_bill_the_return_of_something_issued_since_goes_on_the_supplementary_bill_with_it()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var company = await CompanyAsync();
        var (admission, account) = await AdmitAsync(PayerType.Corporate, company.Id);
        await PharmacyPostsAsync(admission, account, $"Inj. Meropenem 1 g (batch MR{Letters(6)})", 1m, "pharmacy.ip", Guid.NewGuid().ToString());
        var final = await FinalBillAsync(billing, account);

        // After the final bill the ward is issued two vials of another batch and sends one back unopened. The company paid
        // for none of them, so the return is not credited to it on the final bill: it goes with the issue, on the
        // supplementary bill.
        var later = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        await PharmacyPostsAsync(admission, account, later, 2m, "pharmacy.ip", Guid.NewGuid().ToString());
        await PharmacyPostsAsync(admission, account, $"Returned: {later}", -1m, "pharmacy.ip.return", Guid.NewGuid().ToString());

        ((await BillOfAsync(billing, final)).ReturnsToCredit ?? []).ShouldBeEmpty();
        (await billing.GetAsync<ClearanceDto>($"/api/v1/billing/ip-accounts/{account.Id}/clearance")).ShouldSatisfyAllConditions(
            c => c.UnbilledCount.ShouldBe(2), c => c.ReturnsToCreditCount.ShouldBe(0));
        var supplementary = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        supplementary.IsFinalBill.ShouldBeFalse();
        supplementary.Lines.Select(l => (l.Description, l.Quantity, l.IsReturn)).OrderBy(l => l.Quantity)
            .ShouldBe([($"Returned: {later}", -1m, true), (later, 2m, false)]);
    }

    [Fact]
    public async Task After_a_self_paying_stays_final_bill_a_ward_return_goes_on_the_supplementary_bill_and_the_patient_is_refunded()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var (admission, account) = await AdmitAsync(PayerType.Self, null);
        var injection = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        await PharmacyPostsAsync(admission, account, injection, 1m, "pharmacy.ip", Guid.NewGuid().ToString());
        var final = await FinalBillAsync(billing, account);
        var value = final.Lines.Single(l => l.Description == injection).NetAmount;
        await OpenShiftAsync(billing);
        await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new CollectPaymentRequest(
            final.Id, [new PaymentLineInput(PaymentMode.Upi, final.DueAmount, "UTR" + Digits(9), null, null, null, null, null)], null));

        // The patient paid for the injection: its return goes on the supplementary bill, and is refundable to them.
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", Guid.NewGuid().ToString());
        var supplementary = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        supplementary.IsFinalBill.ShouldBeFalse();
        supplementary.Lines.ShouldHaveSingleItem().ShouldSatisfyAllConditions(l => l.IsReturn.ShouldBeTrue(), l => l.NetAmount.ShouldBe(-value));
        supplementary = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{supplementary.Id}/finalize", new BillVersionRequest(supplementary.Version));
        (supplementary.PatientAmount, supplementary.RefundableAmount).ShouldBe((-Math.Round(value, 0, MidpointRounding.AwayFromZero), Math.Round(value, 0, MidpointRounding.AwayFromZero)));
        ((await BillOfAsync(billing, final)).ReturnsToCredit ?? []).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_return_before_the_final_bill_of_an_item_an_interim_bill_charged_refunds_the_patient_and_not_the_insurer()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var company = await CompanyAsync();
        var (admission, account) = await AdmitAsync(PayerType.Self, null);

        // Self-paying at first: the ₹3,000 injection is billed on an interim bill, and the family pays it.
        var injection = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        var issue = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, injection, 1m, "pharmacy.ip", issue);
        var (interim, paid) = await InterimBillPaidAsync(billing, account);
        var value = interim.Lines.Single(l => l.Description == injection).NetAmount;
        paid.PatientAmount.ShouldBe(Math.Round(value, 0, MidpointRounding.AwayFromZero));

        // The stay moves onto the company, which will pay the rest of it: ₹30,000 of care, charged after the interim bill.
        await MoveToCompanyAsync(billing, account, company.Id);
        await PharmacyPostsAsync(admission, account, $"Inj. Ceftriaxone 1 g (batch CF{Letters(6)})", 10m, "pharmacy.ip", Guid.NewGuid().ToString());

        // The ward sends the injection back unopened before the final bill, as wards do at discharge.
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", Guid.NewGuid().ToString(), returnOfIssueLine: issue);

        // The final bill holds the care alone: the company's share is not lowered by what the company never paid for.
        var final = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        final.IsFinalBill.ShouldBeTrue();
        final.Lines.ShouldNotContain(l => l.IsReturn);
        final.Lines.Single().Quantity.ShouldBe(10m);
        final = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{final.Id}/finalize", new BillVersionRequest(final.Version));
        (final.PayerId, final.PatientAmount, final.PayerAmount).ShouldBe((company.Id, 0m, final.NetAmount));

        // The return waits on a self-pay bill of its own, which refunds the patient what the patient paid.
        var refund = await RefundBillAsync(billing, admission.Id, final.Id);
        refund.Lines.ShouldHaveSingleItem().ShouldSatisfyAllConditions(l => l.IsReturn.ShouldBeTrue(), l => l.NetAmount.ShouldBe(-value));
        (refund.PayerId, refund.PayerAmount).ShouldBe(((Guid?)null, 0m));
        refund = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{refund.Id}/finalize", new BillVersionRequest(refund.Version));
        (refund.PatientAmount, refund.RefundableAmount).ShouldBe((-paid.PatientAmount, paid.PatientAmount));
        ((await BillOfAsync(billing, final)).ReturnsToCredit ?? []).ShouldBeEmpty();
        (await billing.GetAsync<ClearanceDto>($"/api/v1/billing/ip-accounts/{account.Id}/clearance")).ReturnsToCreditCount.ShouldBe(0);
    }

    [Fact]
    public async Task A_return_after_the_final_bill_of_an_item_an_interim_bill_charged_goes_on_the_supplementary_bill_and_the_patient_is_refunded()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var company = await CompanyAsync();
        var (admission, account) = await AdmitAsync(PayerType.Self, null);
        var injection = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        var issue = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, injection, 1m, "pharmacy.ip", issue);
        var (interim, paid) = await InterimBillPaidAsync(billing, account);
        var value = interim.Lines.Single(l => l.Description == injection).NetAmount;
        await MoveToCompanyAsync(billing, account, company.Id);
        await PharmacyPostsAsync(admission, account, $"Inj. Ceftriaxone 1 g (batch CF{Letters(6)})", 10m, "pharmacy.ip", Guid.NewGuid().ToString());
        var final = await FinalBillAsync(billing, account);
        (final.PayerId, final.PatientAmount).ShouldBe((company.Id, 0m));

        // The return comes after the final bill: it is not the company's to be credited, so it is no return waiting on the
        // final bill; it goes on the supplementary bill, with a refund for the patient.
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", Guid.NewGuid().ToString(), returnOfIssueLine: issue);
        ((await BillOfAsync(billing, final)).ReturnsToCredit ?? []).ShouldBeEmpty();
        (await billing.GetAsync<ClearanceDto>($"/api/v1/billing/ip-accounts/{account.Id}/clearance")).ShouldSatisfyAllConditions(
            c => c.ReturnsToCreditCount.ShouldBe(0), c => c.UnbilledCount.ShouldBe(1));
        var supplementary = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        supplementary.IsFinalBill.ShouldBeFalse();
        supplementary.Lines.ShouldHaveSingleItem().ShouldSatisfyAllConditions(l => l.IsReturn.ShouldBeTrue(), l => l.NetAmount.ShouldBe(-value));
        supplementary = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{supplementary.Id}/finalize", new BillVersionRequest(supplementary.Version));
        (supplementary.PatientAmount, supplementary.RefundableAmount).ShouldBe((-paid.PatientAmount, paid.PatientAmount));
    }

    [Fact]
    public async Task When_an_interim_bill_and_the_final_bill_charged_the_same_batch_each_return_goes_to_the_bill_that_charged_its_unit()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var company = await CompanyAsync();
        var (admission, account) = await AdmitAsync(PayerType.Self, null);

        // One unit of the batch on the interim bill (the patient's), and, once the stay is the company's, one more of the
        // same batch under the same name on the final bill (the company's).
        var batch = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        var patientsIssue = Guid.NewGuid().ToString();
        var companysIssue = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, batch, 1m, "pharmacy.ip", patientsIssue);
        await InterimBillPaidAsync(billing, account);
        await MoveToCompanyAsync(billing, account, company.Id);
        await PharmacyPostsAsync(admission, account, batch, 1m, "pharmacy.ip", companysIssue);
        var final = await FinalBillAsync(billing, account);
        var companysLine = final.Lines.Single(l => l.Description == batch);

        // Both units come back after the final bill, under the same name.
        var patientsReturn = Guid.NewGuid().ToString();
        var companysReturn = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, $"Returned: {batch}", -1m, "pharmacy.ip.return", patientsReturn, returnOfIssueLine: patientsIssue);
        await PharmacyPostsAsync(admission, account, $"Returned: {batch}", -1m, "pharmacy.ip.return", companysReturn, returnOfIssueLine: companysIssue);

        // The company's unit waits on the final bill to be credited to the company; the patient's goes on the supplementary bill.
        var waiting = (await BillOfAsync(billing, final)).ReturnsToCredit.ShouldNotBeNull().ShouldHaveSingleItem();
        waiting.Amount.ShouldBe(companysLine.NetAmount);
        var supplementary = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        supplementary.IsFinalBill.ShouldBeFalse();
        supplementary.Lines.ShouldHaveSingleItem().IsReturn.ShouldBeTrue();
        var charges = await ChargesAsync(billing, admission.Id);
        charges.Single(c => c.SourceReference == patientsReturn).BillId.ShouldBe(supplementary.Id);
        charges.Single(c => c.SourceReference == companysReturn).ShouldSatisfyAllConditions(
            c => c.BillId.ShouldBeNull(), c => c.Status.ShouldBe(ChargeStatus.Unbilled));
    }

    [Fact]
    public async Task A_return_before_the_final_bill_of_an_item_an_interim_bill_charged_before_a_package_was_assigned_refunds_the_patient_and_not_the_package()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var (admission, account) = await AdmitAsync(PayerType.Self, null);
        var injection = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        var issue = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, injection, 1m, "pharmacy.ip", issue);
        var (interim, paid) = await InterimBillPaidAsync(billing, account);
        var value = interim.Lines.Single(l => l.Description == injection).NetAmount;

        // A package that absorbs consumables up to ₹10,000 is assigned afterwards. The desk can no longer ask for one once an
        // interim bill is finalized (billing.interim_billed); a stay given its package before that rule still bills this way.
        var item = await server.CreateServiceAsync(admin, new SaveServiceItemRequest(
            $"SV-{Letters(8)}", "Pneumonia care", null, ServiceCategory.Package, null, 9000m, 0m, null, true, false, null, true, null));
        var package = await server.SavePackageAsync(admin, new SavePackageRequest(
            $"PKG-{Letters(8)}", "Pneumonia care", item.Id, 9000m, 3, null, PackageUse.InPatient, null, true,
            [new PackageInclusionInput(null, ServiceCategory.Consumable, null, 10_000m, "Consumables")], null));
        using (var refused = await billing.SendRawAsync(HttpMethod.Put, $"/api/v1/billing/ip-accounts/{account.Id}/package", new AssignPackageRequest(package.Id, account.Version)))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).ShouldContain("billing.interim_billed");
        }

        await using (var scope = server.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<IpAccount>().IgnoreQueryFilters()
                .Where(a => a.Id == account.Id).ExecuteUpdateAsync(
                    u => u.SetProperty(a => a.PackageId, package.Id).SetProperty(a => a.PackageAssignedAt, DateTimeOffset.UtcNow),
                    TestContext.Current.CancellationToken);
        }

        account = await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/{account.Id}");

        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", Guid.NewGuid().ToString(), returnOfIssueLine: issue);
        var final = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        final.IsFinalBill.ShouldBeTrue();
        final.Lines.ShouldNotContain(l => l.IsReturn);

        // The package keeps its allowance, and the patient gets the money back.
        var refund = await RefundBillAsync(billing, admission.Id, final.Id);
        refund.Lines.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            l => l.IsReturn.ShouldBeTrue(), l => l.NetAmount.ShouldBe(-value), l => l.PackageCoveredAmount.ShouldBe(0m));
        refund = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{refund.Id}/finalize", new BillVersionRequest(refund.Version));
        (refund.PatientAmount, refund.RefundableAmount).ShouldBe((-paid.PatientAmount, paid.PatientAmount));
    }

    [Fact]
    public async Task A_self_paying_return_of_an_item_billed_with_a_bill_discount_refunds_what_the_patient_paid_and_not_the_price()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var (admission, account) = await AdmitAsync(PayerType.Self, null);
        var injection = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        var issue = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, injection, 1m, "pharmacy.ip", issue);

        // The interim bill gives 10% off, so the patient pays ₹2,700 (less any concession of the plan) for the ₹3,000 injection.
        var interim = await DiscountedInterimBillPaidAsync(billing, account);
        interim.PatientAmount.ShouldBeLessThan(interim.Lines.Single().GrossAmount);

        // Sent back before the final bill, the injection is refunded what was paid for it, not its undiscounted price. The stay
        // pays for itself, so its final bill takes the return, giving back the discount its sale had; it holds nothing else.
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", Guid.NewGuid().ToString(), returnOfIssueLine: issue);
        var final = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        final.IsFinalBill.ShouldBeTrue();
        final.Lines.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            l => l.IsReturn.ShouldBeTrue(), l => l.LineDiscountAmount.ShouldBe(-interim.Lines.Single().BillDiscountShare), l => l.NetAmount.ShouldBe(-interim.Lines.Single().NetAmount));
        final = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{final.Id}/finalize", new BillVersionRequest(final.Version));
        (final.PatientAmount, final.RefundableAmount).ShouldBe((-interim.PatientAmount, interim.PatientAmount));
    }

    [Fact]
    public async Task A_bill_discount_given_after_the_return_is_on_the_next_interim_bill_does_not_cut_its_refund_a_second_time()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var (admission, account) = await AdmitAsync(PayerType.Self, null);
        var injection = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        var issue = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, injection, 1m, "pharmacy.ip", issue);

        // Interim bill #1 at 10% off: the family paid ₹2,700 for the ₹3,000 injection.
        var interim = await DiscountedInterimBillPaidAsync(billing, account);
        var sold = interim.Lines.Single();

        // A ₹5,000 vial is issued and the injection comes back: interim bill #2 takes both, the return giving back the
        // discount its sale had.
        await PharmacyPostsAsync(admission, account, $"Inj. Albumin 20% 100 ml (batch AL{Letters(6)})", 1m, "pharmacy.ip", Guid.NewGuid().ToString(), unitPrice: 5_000m);
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", Guid.NewGuid().ToString(), returnOfIssueLine: issue);
        var next = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/interim-bills", new CreateInterimBillRequest(null));
        next.Lines.Single(l => l.IsReturn).ShouldSatisfyAllConditions(
            l => l.LineDiscountAmount.ShouldBe(-sold.BillDiscountShare), l => l.NetAmount.ShouldBe(-sold.NetAmount));

        // The desk then gives bill #2 the same 10%: within the administrator's 10% limit, as the discount the return gives
        // back is no discount given, and on the albumin alone, so the refund is not cut a second time.
        await WithAdminDiscountLimitAsync(async admin =>
        {
            var outcome = await admin.PostAsync<DiscountOutcome>($"/api/v1/billing/bills/{next.Id}/discount", new ApplyDiscountRequest(10m, null, null, "Staff relative", next.Version));
            outcome.Applied.ShouldBeTrue();
            var discounted = await admin.GetAsync<BillDetail>($"/api/v1/billing/bills/{next.Id}");
            next = await admin.PostAsync<BillDetail>($"/api/v1/billing/bills/{next.Id}/finalize", new BillVersionRequest(discounted.Version));
        });

        var albumin = next.Lines.Single(l => !l.IsReturn);
        var returned = next.Lines.Single(l => l.IsReturn);
        (returned.BillDiscountShare, returned.NetAmount).ShouldBe((0m, -sold.NetAmount));
        albumin.BillDiscountShare.ShouldBe(Math.Round((albumin.GrossAmount - albumin.TariffDiscountAmount) / 10m, 2, MidpointRounding.AwayFromZero));
        next.PatientAmount.ShouldBe(Math.Round(albumin.NetAmount + returned.NetAmount, 0, MidpointRounding.AwayFromZero), "₹4,500 less the ₹2,700 paid, ₹1,800");
    }

    [Fact]
    public async Task A_return_of_a_line_on_a_draft_interim_bill_reduces_that_draft_and_is_credited_on_no_other_bill()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var company = await CompanyAsync();
        var (admission, account) = await AdmitAsync(PayerType.Self, null);

        // Two vials go on an interim bill that is not finalized yet; then the stay moves onto the company for its care.
        var injection = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        var issue = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, injection, 2m, "pharmacy.ip", issue);
        var draft = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/interim-bills", new CreateInterimBillRequest(null));
        await MoveToCompanyAsync(billing, account, company.Id);
        await PharmacyPostsAsync(admission, account, $"Inj. Ceftriaxone 1 g (batch CF{Letters(6)})", 10m, "pharmacy.ip", Guid.NewGuid().ToString());

        // One vial comes back: the draft interim bill is reduced by it, as a whole line that comes back is cancelled off it.
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", Guid.NewGuid().ToString(), returnOfIssueLine: issue);
        var reduced = await BillOfAsync(billing, draft);
        reduced.Lines.Select(l => (l.Quantity, l.IsReturn)).OrderBy(l => l.Quantity).ShouldBe([(-1m, true), (2m, false)]);
        var vials = reduced.Lines.Single(l => !l.IsReturn);
        reduced.Lines.Single(l => l.IsReturn).NetAmount.ShouldBe(-vials.NetAmount / 2);

        // The final bill holds the company's care alone, and no bill of returns waits for the patient.
        var final = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        final.IsFinalBill.ShouldBeTrue();
        final.Lines.ShouldHaveSingleItem().Quantity.ShouldBe(10m);
        (await BillsAsync(billing, admission.Id)).Select(b => b.Id).Order().ShouldBe(new[] { draft.Id, final.Id }.Order());

        // The family pays the vial used; the company pays its care and nothing of the vials.
        var interim = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(reduced.Version));
        (interim.PayerId, interim.PatientAmount).ShouldBe(((Guid?)null, Math.Round(vials.NetAmount / 2, 0, MidpointRounding.AwayFromZero)));
        final = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{final.Id}/finalize", new BillVersionRequest(final.Version));
        (final.PayerId, final.PatientAmount, final.PayerAmount).ShouldBe((company.Id, 0m, final.NetAmount));
    }

    [Fact]
    public async Task A_partial_return_on_a_draft_interim_bill_takes_back_its_share_of_the_lines_rupee_discount()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var (admission, account) = await AdmitAsync(PayerType.Self, null);
        var injection = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        var issue = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, injection, 2m, "pharmacy.ip", issue);
        var draft = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/interim-bills", new CreateInterimBillRequest(null));

        // ₹200 off the two vials on the draft, within the administrator's own limit.
        await WithAdminDiscountLimitAsync(async admin =>
        {
            var outcome = await admin.PostAsync<DiscountOutcome>($"/api/v1/billing/bills/{draft.Id}/discount",
                new ApplyDiscountRequest(null, null, [new LineDiscountInput(draft.Lines.Single().Id, null, 200m)], "Staff relative", draft.Version));
            outcome.Applied.ShouldBeTrue();
        });
        (await BillOfAsync(billing, draft)).Lines.Single().LineDiscountAmount.ShouldBe(200m);

        // One vial comes back: the vial kept keeps its half of the discount, and the patient pays for it less ₹100, not ₹200.
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", Guid.NewGuid().ToString(), returnOfIssueLine: issue);
        var reduced = await BillOfAsync(billing, draft);
        var vials = reduced.Lines.Single(l => !l.IsReturn);
        (vials.LineDiscountAmount, reduced.Lines.Single(l => l.IsReturn).LineDiscountAmount).ShouldBe((100m, 0m));
        reduced.TaxableAmount.ShouldBe(vials.GrossAmount / 2 - vials.TariffDiscountAmount / 2 - 100m);

        // The other vial comes back too: nothing is kept, so no discount is left and nothing is charged.
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", Guid.NewGuid().ToString(), returnOfIssueLine: issue);
        var emptied = await BillOfAsync(billing, draft);
        emptied.Lines.Single(l => !l.IsReturn).LineDiscountAmount.ShouldBe(0m);
        (emptied.TaxableAmount, emptied.NetAmount).ShouldBe((0m, 0m));
    }

    [Fact]
    public async Task Vials_back_one_at_a_time_after_their_interim_bill_give_back_the_discount_left_on_the_vials_it_held_and_no_more()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var (admission, account) = await AdmitAsync(PayerType.Self, null);
        var injection = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        var issue = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, injection, 3m, "pharmacy.ip", issue);
        var draft = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/interim-bills", new CreateInterimBillRequest(null));

        // ₹100 off the three vials. One comes back while the bill is a draft, and the two kept keep ₹66.67 of it.
        BillDetail? finalized = null;
        await WithAdminDiscountLimitAsync(async admin =>
        {
            var outcome = await admin.PostAsync<DiscountOutcome>($"/api/v1/billing/bills/{draft.Id}/discount",
                new ApplyDiscountRequest(null, null, [new LineDiscountInput(draft.Lines.Single().Id, null, 100m)], "Staff relative", draft.Version));
            outcome.Applied.ShouldBeTrue();
            await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", Guid.NewGuid().ToString(), returnOfIssueLine: issue);
            var reduced = await admin.GetAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}");
            reduced.Lines.Single(l => !l.IsReturn).LineDiscountAmount.ShouldBe(66.67m);
            finalized = await admin.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(reduced.Version));
        });

        var interim = finalized.ShouldNotBeNull();
        await OpenShiftAsync(billing);
        await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new CollectPaymentRequest(
            interim.Id, [new PaymentLineInput(PaymentMode.Upi, interim.DueAmount, "UTR" + Digits(9), null, null, null, null, null)], null));

        // The other two come back after it, one at a time. The stay pays for itself, so its final bill takes both: each gives
        // back half the ₹66.67 left on the two vials, ₹33.34 then ₹33.33, all of it together. Worked out over the three vials
        // the line sold, each gave back ₹22.22, and the family was refunded ₹22.23 more than it paid.
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", Guid.NewGuid().ToString(), returnOfIssueLine: issue);
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", Guid.NewGuid().ToString(), returnOfIssueLine: issue);
        var final = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        final.Lines.ShouldAllBe(l => l.IsReturn);
        final.Lines.Select(l => l.LineDiscountAmount).Order().ShouldBe([-33.34m, -33.33m]);
        final.Lines.Sum(l => l.NetAmount).ShouldBe(-interim.Lines.Sum(l => l.NetAmount));
        final = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{final.Id}/finalize", new BillVersionRequest(final.Version));
        var paid = await BillOfAsync(billing, interim);
        (final.PatientAmount, final.RefundableAmount).ShouldBe((-paid.PaidAmount, paid.PaidAmount));
    }

    [Fact]
    public async Task A_return_whose_interim_bill_is_cancelled_follows_its_service_to_the_final_bill_so_nobody_pays_for_it_or_is_refunded_it_twice()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var company = await CompanyAsync();
        var (admission, account) = await AdmitAsync(PayerType.Self, null);
        var injection = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        var issue = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, injection, 1m, "pharmacy.ip", issue);
        var (interim, paid) = await InterimBillPaidAsync(billing, account);
        await MoveToCompanyAsync(billing, account, company.Id);
        await PharmacyPostsAsync(admission, account, $"Inj. Ceftriaxone 1 g (batch CF{Letters(6)})", 10m, "pharmacy.ip", Guid.NewGuid().ToString());
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", Guid.NewGuid().ToString(), returnOfIssueLine: issue);

        // The final bill is prepared: the return waits on a bill of its own, to refund the patient what the interim bill took.
        var final = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        var refund = await RefundBillAsync(billing, admission.Id, final.Id);
        refund.Lines.ShouldHaveSingleItem().IsReturn.ShouldBeTrue();

        // The company takes the whole stay: the interim bill is cancelled, and what the family paid on it is to be refunded.
        var cancelled = await admin.PostAsync<BillDetail>($"/api/v1/billing/bills/{interim.Id}/cancel", new CancelBillRequest("The company pays the whole stay", paid.Version));
        cancelled.Refunds.ShouldHaveSingleItem().Amount.ShouldBe(paid.PaidAmount);

        // The injection is on no finalized bill now, so its return no longer refunds the patient on a bill of its own. The patient
        // is still in, so the desk is told the final bill takes it, at discharge and not during the stay.
        using (var refused = await billing.SendRawAsync(HttpMethod.Post, $"/api/v1/billing/bills/{refund.Id}/finalize", new BillVersionRequest(refund.Version)))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await ProblemAsync(refused)).ShouldBe(("billing.return_moved",
                $"Returned: {injection} returns a service that is no longer on a finalized bill (its interim bill was cancelled or discarded): " +
                "the final bill takes the return with that service. Prepare the final bill once the patient's discharge is initiated."));
        }

        // Prepared again, the final bill takes the injection and its return together: the company pays nothing for what came
        // back, and the bill of returns is gone, so the family gets back only what it paid on the cancelled interim bill.
        final = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        final.Lines.Where(l => l.Description == injection || l.Description == $"Returned: {injection}").Select(l => l.Quantity).Order().ShouldBe([-1m, 1m]);
        final.Lines.Where(l => l.Description == injection || l.Description == $"Returned: {injection}").Sum(l => l.NetAmount).ShouldBe(0m);
        final = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{final.Id}/finalize", new BillVersionRequest(final.Version));
        (final.PayerId, final.PatientAmount, final.RefundableAmount).ShouldBe((company.Id, 0m, 0m));
        final.PayerAmount.ShouldBe(final.Lines.Single(l => l.Quantity == 10m).NetAmount);
        (await BillsAsync(billing, admission.Id)).Select(b => b.Id).Order().ShouldBe(new[] { interim.Id, final.Id }.Order());
    }

    [Fact]
    public async Task An_interim_bill_whose_return_was_refunded_on_a_bill_of_its_own_is_not_cancelled()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var company = await CompanyAsync();
        var (admission, account) = await AdmitAsync(PayerType.Self, null);
        var injection = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        var issue = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, injection, 1m, "pharmacy.ip", issue);
        var (interim, paid) = await InterimBillPaidAsync(billing, account);
        await MoveToCompanyAsync(billing, account, company.Id);

        // The injection comes back and the patient is refunded it on a bill of its own (the stay has nothing else to bill).
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", Guid.NewGuid().ToString(), returnOfIssueLine: issue);
        var refund = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        refund.IsFinalBill.ShouldBeFalse();
        await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{refund.Id}/finalize", new BillVersionRequest(refund.Version));

        // Cancelled, the interim bill would free the injection to be billed to the company while the patient keeps that refund.
        using var refused = await admin.SendRawAsync(HttpMethod.Post, $"/api/v1/billing/bills/{interim.Id}/cancel", new CancelBillRequest("The company pays the whole stay", paid.Version));
        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await CodeAsync(refused)).ShouldBe("billing.bill_return_credited_elsewhere");
        (await BillOfAsync(billing, interim)).Status.ShouldBe(BillStatus.Paid);
    }

    [Fact]
    public async Task A_return_is_credited_at_the_concession_its_issue_had_not_at_the_plan_the_stay_moved_onto()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var (company, planId) = await ConcessionCompanyAsync();
        var (admission, account) = await AdmitAsync(PayerType.Self, null);
        var injection = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        var issue = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, injection, 1m, "pharmacy.ip", issue);
        var (interim, paid) = await InterimBillPaidAsync(billing, account);
        var sold = interim.Lines.Single();

        // The stay moves onto a company whose plan gives 10% off medicines.
        await MoveToCompanyAsync(billing, account, company.Id);
        (await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/{account.Id}")).TariffPlanId.ShouldBe(planId);

        // Sent back now, the injection is credited at what it was charged, not at the company's 10% off: the patient is
        // refunded what the patient paid.
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", Guid.NewGuid().ToString(), returnOfIssueLine: issue);
        var refund = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        refund.IsFinalBill.ShouldBeFalse();
        refund.Lines.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            l => l.GrossAmount.ShouldBe(-sold.GrossAmount), l => l.TariffDiscountAmount.ShouldBe(-sold.TariffDiscountAmount), l => l.NetAmount.ShouldBe(-sold.NetAmount));
        refund = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{refund.Id}/finalize", new BillVersionRequest(refund.Version));
        (refund.PatientAmount, refund.RefundableAmount).ShouldBe((-paid.PatientAmount, paid.PatientAmount));
    }

    [Fact]
    public async Task Repricing_the_stays_unbilled_charges_on_a_new_plan_leaves_a_return_at_the_concession_its_issue_had()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var (company, planId) = await ConcessionCompanyAsync();
        var (admission, account) = await AdmitAsync(PayerType.Self, null);
        var injection = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        var issue = Guid.NewGuid().ToString();
        var returnLine = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, injection, 1m, "pharmacy.ip", issue);
        await InterimBillPaidAsync(billing, account);
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", returnLine, returnOfIssueLine: issue);

        // The pharmacy prices its returns itself; a return priced from the stay's plan instead is kept just the same.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Charge>().IgnoreQueryFilters()
                .Where(c => c.SourceModule == "pharmacy.ip.return" && c.SourceReference == returnLine)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.PriceSource, PriceSource.BasePrice), Ct)).ShouldBe(1);
        }

        // The stay moves onto the company, its unbilled charges re-priced on the company's plan, 10% off medicines: the return
        // keeps the concession its issue had, so the patient is refunded what the patient paid.
        await server.VerifiedPolicyAsync(account.PatientId, company.Id);
        var current = await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/{account.Id}");
        (await server.UpdateStayAsync(billing, account.Id, new UpdateIpAccountRequest(
            current.EstimatedAmount, PayerType.Corporate, company.Id, null, null, RepriceUnbilledCharges: true, Notes: null, current.Version))).TariffPlanId.ShouldBe(planId);

        await using (var scope = server.Services.CreateAsyncScope())
        {
            var charges = scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Charge>().IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.AdmissionId == admission.Id);
            var issued = await charges.SingleAsync(c => c.SourceModule == "pharmacy.ip" && c.SourceReference == issue, Ct);
            var returned = await charges.SingleAsync(c => c.SourceModule == "pharmacy.ip.return" && c.SourceReference == returnLine, Ct);
            (returned.DiscountPercent, returned.TariffPlanId, returned.NetAmount).ShouldBe((issued.DiscountPercent, issued.TariffPlanId, -issued.NetAmount));
        }
    }

    [Fact]
    public async Task A_return_keeps_only_a_charge_it_can_return_of_its_own_stay_and_is_placed_by_its_name_otherwise()
    {
        var (admission, account) = await AdmitAsync(PayerType.Self, null);
        var (other, otherAccount) = await AdmitAsync(PayerType.Self, null);
        var injection = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        var issue = Guid.NewGuid().ToString();
        var othersIssue = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, injection, 3m, "pharmacy.ip", issue);
        await PharmacyPostsAsync(other, otherAccount, injection, 1m, "pharmacy.ip", othersIssue);

        // Three vials come back, naming their own stay's issue, another patient's issue, and an issue that was never charged.
        var own = Guid.NewGuid().ToString();
        var othersStay = Guid.NewGuid().ToString();
        var unknown = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", own, returnOfIssueLine: issue);
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", othersStay, returnOfIssueLine: othersIssue);
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", unknown, returnOfIssueLine: Guid.NewGuid().ToString());

        // Only the first keeps the charge it names; the others are credited by their name, as a return that names none.
        var returnOf = await ReturnOfAsync(admission.Id);
        returnOf[own].ShouldBe(await ChargeIdAsync("pharmacy.ip", issue));
        returnOf[othersStay].ShouldBeNull();
        returnOf[unknown].ShouldBeNull();
    }

    [Fact]
    public async Task A_self_paying_stays_final_bill_nets_the_return_of_what_an_interim_bill_charged_and_once_the_stay_is_on_a_payer_the_return_goes_to_a_bill_of_returns()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var company = await CompanyAsync();
        var (admission, account) = await AdmitAsync(PayerType.Self, null);
        var injection = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        var issue = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, injection, 1m, "pharmacy.ip", issue);
        var (interim, paid) = await InterimBillPaidAsync(billing, account);
        var value = interim.Lines.Single(l => l.Description == injection).NetAmount;
        await PharmacyPostsAsync(admission, account, $"Inj. Ceftriaxone 1 g (batch CF{Letters(6)})", 10m, "pharmacy.ip", Guid.NewGuid().ToString());
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", Guid.NewGuid().ToString(), returnOfIssueLine: issue);

        // The stay pays for itself: its final bill takes the return with the care, so the family pays the care less what it
        // paid for the injection, on the one bill, and no separate bill of returns waits to be refunded.
        var final = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        final.IsFinalBill.ShouldBeTrue();
        final.Lines.Single(l => l.IsReturn).NetAmount.ShouldBe(-value);
        final.Lines.Single(l => !l.IsReturn).Quantity.ShouldBe(10m);
        (await BillsAsync(billing, admission.Id)).Select(b => b.Id).Order().ShouldBe(new[] { interim.Id, final.Id }.Order());

        // The stay then moves onto the company. Prepared again, the final bill is the company's, and the return leaves it for a
        // bill of returns: the company is not credited with what the family paid.
        await MoveToCompanyAsync(billing, account, company.Id);
        final = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        (final.IsFinalBill, final.PayerId).ShouldBe((true, (Guid?)company.Id));
        final.Lines.ShouldHaveSingleItem().Quantity.ShouldBe(10m);
        var refund = await RefundBillAsync(billing, admission.Id, final.Id);
        refund.Lines.ShouldHaveSingleItem().ShouldSatisfyAllConditions(l => l.IsReturn.ShouldBeTrue(), l => l.NetAmount.ShouldBe(-value));
        final = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{final.Id}/finalize", new BillVersionRequest(final.Version));
        (final.PayerId, final.PatientAmount, final.PayerAmount).ShouldBe((company.Id, 0m, final.NetAmount));
        refund = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{refund.Id}/finalize", new BillVersionRequest(refund.Version));
        (refund.PatientAmount, refund.RefundableAmount).ShouldBe((-paid.PatientAmount, paid.PatientAmount));
    }

    [Fact]
    public async Task A_return_from_before_the_upgrade_left_on_the_draft_final_bill_goes_to_the_patients_bill_of_returns_once_the_stay_is_on_a_payer()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var company = await CompanyAsync();
        var (admission, account) = await AdmitAsync(PayerType.Self, null);
        var injection = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        var issue = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, injection, 1m, "pharmacy.ip", issue);
        var (interim, paid) = await InterimBillPaidAsync(billing, account);
        var value = interim.Lines.Single(l => l.Description == injection).NetAmount;
        await PharmacyPostsAsync(admission, account, $"Inj. Ceftriaxone 1 g (batch CF{Letters(6)})", 10m, "pharmacy.ip", Guid.NewGuid().ToString());
        var returnLine = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", returnLine, returnOfIssueLine: issue);

        // As before the upgrade: the draft final bill holds the return, which names no charge (the migration could not link it).
        var draft = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        draft.Lines.ShouldContain(l => l.IsReturn);
        await ForgetWhatItReturnsAsync(returnLine);
        (await ReturnOfAsync(admission.Id))[returnLine].ShouldBeNull();

        // The stay moves onto the company. Staged again, the final bill lets go of the return: by its name the interim bill the
        // family paid charged it, so it goes to the family's bill of returns, and the company pays for the care alone.
        await MoveToCompanyAsync(billing, account, company.Id);
        var final = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        (final.Id, final.PayerId).ShouldBe((draft.Id, (Guid?)company.Id));
        final.Lines.ShouldHaveSingleItem().Quantity.ShouldBe(10m);
        var refund = await RefundBillAsync(billing, admission.Id, final.Id);
        refund.Lines.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            l => l.Description.ShouldBe($"Returned: {injection}"), l => l.NetAmount.ShouldBe(-value));
        final = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{final.Id}/finalize", new BillVersionRequest(final.Version));
        (final.PayerId, final.PatientAmount, final.PayerAmount).ShouldBe((company.Id, 0m, final.NetAmount));
        refund = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{refund.Id}/finalize", new BillVersionRequest(refund.Version));
        (refund.PatientAmount, refund.RefundableAmount).ShouldBe((-paid.PatientAmount, paid.PatientAmount));

        // Refunded by its name, the return keeps its interim bill from being cancelled, as one that names its charge does.
        using var refused = await admin.SendRawAsync(HttpMethod.Post, $"/api/v1/billing/bills/{interim.Id}/cancel", new CancelBillRequest("The company pays the whole stay", paid.Version));
        refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync(Ct));
        (await CodeAsync(refused)).ShouldBe("billing.bill_return_credited_elsewhere");
    }

    [Fact]
    public async Task A_return_from_before_the_upgrade_on_the_bill_of_returns_whose_interim_bill_is_cancelled_is_checked_by_its_name_and_goes_back_to_the_final_bill()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var company = await CompanyAsync();
        var (admission, account) = await AdmitAsync(PayerType.Self, null);
        var injection = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        var issue = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, injection, 1m, "pharmacy.ip", issue);
        var (interim, paid) = await InterimBillPaidAsync(billing, account);
        await MoveToCompanyAsync(billing, account, company.Id);
        await PharmacyPostsAsync(admission, account, $"Inj. Ceftriaxone 1 g (batch CF{Letters(6)})", 10m, "pharmacy.ip", Guid.NewGuid().ToString());
        var returnLine = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", returnLine, returnOfIssueLine: issue);

        // The return waits on the bill of returns, and names no charge: the name rule put it there.
        var final = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        var refund = await RefundBillAsync(billing, admission.Id, final.Id);
        refund.Lines.ShouldHaveSingleItem().IsReturn.ShouldBeTrue();
        await ForgetWhatItReturnsAsync(returnLine);

        // The company takes the whole stay: the interim bill is cancelled (the return is on a draft, credited nowhere yet).
        await admin.PostAsync<BillDetail>($"/api/v1/billing/bills/{interim.Id}/cancel", new CancelBillRequest("The company pays the whole stay", paid.Version));

        // By its name nothing finalized charged the injection any more, so the bill of returns does not refund it.
        using (var refused = await billing.SendRawAsync(HttpMethod.Post, $"/api/v1/billing/bills/{refund.Id}/finalize", new BillVersionRequest(refund.Version)))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync(Ct));
            (await ProblemAsync(refused)).ShouldBe(("billing.return_moved",
                $"Returned: {injection} names a service that no finalized interim bill alone charged any more (an older return, placed by its name): " +
                "the final bill takes the return with that service. Prepare the final bill once the patient's discharge is initiated."));
        }

        // Prepared again, the final bill takes the injection and its return together, and the bill of returns is gone.
        final = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        final.Lines.Where(l => l.Description == injection || l.Description == $"Returned: {injection}").Select(l => l.Quantity).Order().ShouldBe([-1m, 1m]);
        final.Lines.Where(l => l.Description == injection || l.Description == $"Returned: {injection}").Sum(l => l.NetAmount).ShouldBe(0m);
        (await BillsAsync(billing, admission.Id)).Select(b => b.Id).Order().ShouldBe(new[] { interim.Id, final.Id }.Order());
        final = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{final.Id}/finalize", new BillVersionRequest(final.Version));
        (final.PayerId, final.PatientAmount, final.RefundableAmount).ShouldBe((company.Id, 0m, 0m));
        final.PayerAmount.ShouldBe(final.Lines.Single(l => l.Quantity == 10m).NetAmount);
    }

    [Fact]
    public async Task A_bill_of_returns_finalized_while_its_interim_bill_is_cancelled_waits_for_the_cancellation_and_is_refused()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var company = await CompanyAsync();
        var (interim, refund, issue, _) = await ReturnOnItsOwnAsync(billing, company.Id);
        var issued = await ChargeIdAsync("pharmacy.ip", issue);

        // The cancellation of the interim bill has freed the injection and not yet committed, as for the moment its save takes.
        await using (var cancelling = await HeldTransaction.HoldAsync(server,
                         $"UPDATE billing.charges SET status = 'Unbilled', bill_id = NULL WHERE id = {issued} AND bill_id = {interim.Id}"))
        {
            var finalizing = billing.SendRawAsync(HttpMethod.Post, $"/api/v1/billing/bills/{refund.Id}/finalize", new BillVersionRequest(refund.Version));
            await HeldTransaction.WaitUntilWaitedOnAsync(server);
            finalizing.IsCompleted.ShouldBeFalse("the finalization waits for the cancellation");

            // The cancellation commits: the finalization then finds the injection on no finalized bill, and does not refund it.
            await cancelling.CommitAsync();
            using var refused = await finalizing;
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync(Ct));
            (await CodeAsync(refused)).ShouldBe("billing.return_moved");
        }

        (await BillOfAsync(billing, refund)).Status.ShouldBe(BillStatus.Draft);

        // The test played only the cancellation's save: the injection goes back on its interim bill.
        await PutChargeAsync(issued, ChargeStatus.Billed, interim.Id);
    }

    [Fact]
    public async Task An_interim_bill_cancelled_while_its_bill_of_returns_is_finalized_waits_for_the_finalization_and_is_refused()
    {
        var billing = await server.SignInAsync(Users.Billing);
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var company = await CompanyAsync();
        var (interim, refund, issue, returnLine) = await ReturnOnItsOwnAsync(billing, company.Id);
        var issued = await ChargeIdAsync("pharmacy.ip", issue);
        var returned = await ChargeIdAsync("pharmacy.ip.return", returnLine);

        // The finalization of the bill of returns has locked the injection and billed its return, and not yet committed.
        await using (var finalizing = await HeldTransaction.HoldAsync(server, $"""
                         WITH locked AS MATERIALIZED (SELECT id FROM billing.charges WHERE id = {issued} FOR UPDATE)
                         UPDATE billing.charges SET status = 'Billed' WHERE id = {returned} AND EXISTS (SELECT 1 FROM locked)
                         """))
        {
            var cancelling = admin.SendRawAsync(HttpMethod.Post, $"/api/v1/billing/bills/{interim.Id}/cancel", new CancelBillRequest("The company pays the whole stay", interim.Version));
            await HeldTransaction.WaitUntilWaitedOnAsync(server);
            cancelling.IsCompleted.ShouldBeFalse("the cancellation waits for the finalization");

            // The finalization commits: the cancellation then finds the return credited, and the interim bill stands.
            await finalizing.CommitAsync();
            using var refused = await cancelling;
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, await refused.Content.ReadAsStringAsync(Ct));
            (await CodeAsync(refused)).ShouldBe("billing.bill_return_credited_elsewhere");
        }

        (await BillOfAsync(billing, interim)).Status.ShouldBe(BillStatus.Paid);

        // The test played only the finalization's save: the return waits on the bill of returns again.
        await PutChargeAsync(returned, ChargeStatus.Unbilled, refund.Id);
    }

    /// <summary>A company that pays for its staff's care in full, not registered for GST.</summary>
    private async Task<PayerDetail> CompanyAsync()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        return await server.CreatePayerAsync(admin, new SavePayerRequest(
            "CO" + Letters(8), $"Vaigai Mills {Letters(5)}", PayerCategory.Corporate, "Ramesh Pandian", "9876543210", null, null, null, null,
            CreditDays: 30, DefaultCoPayPercent: 0m, PortalUrl: null, IsActive: true, Notes: null, Version: null));
    }

    /// <summary>
    /// A new patient admitted under the doctor to a bed of the male general ward, on the payer (with a policy verified by
    /// someone other than whoever recorded it) or paying for himself; and the stay's IP account.
    /// </summary>
    private async Task<(AdmissionCreated Admission, IpAccountDetail Account)> AdmitAsync(PayerType payerType, Guid? payerId)
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var doctor = await server.SignInAsync(Users.Doctor);
        var billing = await server.SignInAsync(Users.Billing);
        var surname = Letters(8);
        var patient = (await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mr.", FirstName: TestPatients.FirstName("Murugan"), MiddleName: null, LastName: surname[0] + surname[1..].ToLowerInvariant(),
            Gender: Gender.Male, DateOfBirth: new DateOnly(1960, 1, 1).AddDays(Random.Shared.Next(365 * 10)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null, GuardianName: null,
            GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null, EmergencyContactRelation: null, Occupation: null,
            Religion: null, Nationality: null, PreferredLanguage: null, Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null,
            PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false))).Id;
        if (payerId is { } coveredBy)
        {
            await server.VerifiedPolicyAsync(patient, coveredBy);
        }

        var consultantId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var ward = (await frontOffice.GetAsync<List<WardDto>>("/api/v1/inpatient/wards")).Single(w => w.Code == "GWM");
        var bed = await TestBeds.AddAsync(server, ward.Id);
        var admission = await frontOffice.PostAsync<AdmissionCreated>("/api/v1/inpatient/admissions", new AdmitPatientRequest(
            PatientId: patient, BedId: bed.BedId, Type: AdmissionType.Elective, Source: AdmissionSource.OutPatient, SourceVisitId: null,
            DepartmentId: null, AdmittingPractitionerId: consultantId, ConsultantPractitionerId: consultantId,
            ProvisionalDiagnosis: "Community-acquired pneumonia", ReferredBy: null, PayerType: payerType, PayerId: payerId, PolicyNumber: null,
            IsMlc: false, MlcNumber: null, ExpectedDischargeDate: null, AttendantName: null, AttendantRelation: null, AttendantPhone: null,
            AdmittedAt: null, Notes: null));
        var account = await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/by-admission/{admission.Id}");
        account.PayerId.ShouldBe(payerId);
        return (admission, account);
    }

    /// <summary>
    /// The IP pharmacy's charge of an issue line (<paramref name="quantity"/> 1) or of its return (-1), under its medicines
    /// service at <paramref name="unitPrice"/> (<see cref="Price"/> unless given) a unit, posted as the pharmacy posts it
    /// through <see cref="IChargePoster"/>.
    /// </summary>
    private async Task PharmacyPostsAsync(
        AdmissionCreated admission, IpAccountDetail account, string description, decimal quantity, string sourceModule, string sourceReference,
        string? returnOfIssueLine = null, decimal unitPrice = Price, Guid? serviceItemId = null)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var medicines = serviceItemId ?? await db.Set<ServiceItem>().Where(s => s.Code == "PHARM-MED").Select(s => s.Id).SingleAsync(Ct);
        var posted = await scope.ServiceProvider.GetRequiredService<IChargePoster>().PostAsync(new ChargeRequest
        {
            PatientId = account.PatientId,
            VisitId = admission.VisitId,
            AdmissionId = admission.Id,
            ServiceItemId = medicines,
            Quantity = quantity,
            UnitPriceOverride = unitPrice,
            Description = description,
            SourceModule = sourceModule,
            SourceReference = sourceReference,
            ReturnOf = returnOfIssueLine is null ? null : new ChargeSource("pharmacy.ip", returnOfIssueLine),
            ServiceDate = DateTimeOffset.UtcNow,
        }, Ct);
        posted.IsSuccess.ShouldBeTrue(posted.Error?.Message);
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>The billing desk bills what the stay has so far on an interim bill, finalizes it, and the family pays it.</summary>
    private async Task<(BillDetail Interim, BillDetail Paid)> InterimBillPaidAsync(ApiClient billing, IpAccountDetail account)
    {
        var draft = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/interim-bills", new CreateInterimBillRequest(null));
        var interim = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
        (interim.PayerId, interim.PayerAmount).ShouldBe(((Guid?)null, 0m));
        await OpenShiftAsync(billing);
        await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new CollectPaymentRequest(
            interim.Id, [new PaymentLineInput(PaymentMode.Upi, interim.DueAmount, "UTR" + Digits(9), null, null, null, null, null)], null));
        return (interim, await BillOfAsync(billing, interim));
    }

    /// <summary>
    /// An interim bill with 10% off, which the hospital administrator gives and finalizes within a 10% limit of their own
    /// (finalizing re-checks the discount against the finalizer's limit), and which the family pays.
    /// </summary>
    private async Task<BillDetail> DiscountedInterimBillPaidAsync(ApiClient billing, IpAccountDetail account)
    {
        var draft = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/interim-bills", new CreateInterimBillRequest(null));
        BillDetail? interim = null;
        await WithAdminDiscountLimitAsync(async admin =>
        {
            var outcome = await admin.PostAsync<DiscountOutcome>($"/api/v1/billing/bills/{draft.Id}/discount", new ApplyDiscountRequest(10m, null, null, "Staff relative", draft.Version));
            outcome.Applied.ShouldBeTrue();
            var discounted = await admin.GetAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}");
            discounted.BillDiscountAmount.ShouldBeGreaterThan(0m);
            interim = await admin.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(discounted.Version));
        });

        var finalized = interim.ShouldNotBeNull();
        await OpenShiftAsync(billing);
        await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new CollectPaymentRequest(
            finalized.Id, [new PaymentLineInput(PaymentMode.Upi, finalized.DueAmount, "UTR" + Digits(9), null, null, null, null, null)], null));
        return await BillOfAsync(billing, finalized);
    }

    /// <summary>
    /// Runs <paramref name="act"/> with the hospital administrator given a 10% discount limit of their own, as
    /// <c>BillingDeskApprovalTests</c> gives it (by default nobody discounts on their own authority), and takes it away after.
    /// </summary>
    private async Task WithAdminDiscountLimitAsync(Func<ApiClient, Task> act)
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var accountant = await server.SignInAsync(Users.Accountant);
        var superAdmin = await server.SignInAsync(Users.Admin);
        var adminId = (await admin.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("id").GetGuid();
        await server.SaveDiscountLimitAsync(accountant, new SaveDiscountLimitRequest(adminId, 10m, null, "Counter cover"));
        try
        {
            await act(admin);
        }
        finally
        {
            // Removing the limit lowers it to the default: made at once.
            var limit = (await superAdmin.GetAsync<List<DiscountLimitDto>>(Limits)).Single(l => l.UserId == adminId);
            using var removed = await superAdmin.SendRawAsync(HttpMethod.Delete, $"{Limits}/{limit.Id}", null);
            removed.StatusCode.ShouldBe(HttpStatusCode.NoContent, await removed.Content.ReadAsStringAsync(Ct));
        }
    }

    /// <summary>A company whose own plan gives 10% off every service that allows a concession (medicines among them), and that plan.</summary>
    private async Task<(PayerDetail Company, Guid PlanId)> ConcessionCompanyAsync()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var plan = await server.SaveTariffPlanAsync(admin, new SaveTariffPlanRequest(
            "WR" + Letters(8), $"Company plan {Letters(6)}", TariffType.Corporate, null, null, 10m, false, true, null, null, null, "The company's agreed concession"));
        var company = await server.CreatePayerAsync(admin, new SavePayerRequest(
            "CO" + Letters(8), $"Madura Mills {Letters(5)}", PayerCategory.Corporate, "Ramesh Pandian", "9876543210", null, null, null, plan.Id,
            CreditDays: 30, DefaultCoPayPercent: 0m, PortalUrl: null, IsActive: true, Notes: null, Version: null));
        return (company, plan.Id);
    }

    /// <summary>Each return of the admission, by its source reference, and the charge it names as the one it returns.</summary>
    private async Task<Dictionary<string, Guid?>> ReturnOfAsync(Guid admissionId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Charge>().IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.AdmissionId == admissionId && c.Quantity < 0m)
            .ToDictionaryAsync(c => c.SourceReference, c => c.ReturnOfChargeId, Ct);
    }

    /// <summary>The charge of a module's source line.</summary>
    private async Task<Guid> ChargeIdAsync(string sourceModule, string sourceReference)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Charge>().IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.SourceModule == sourceModule && c.SourceReference == sourceReference).Select(c => c.Id).SingleAsync(Ct);
    }

    /// <summary>
    /// The return of the IP pharmacy's return line as one posted before returns named their charge, or one the migration could
    /// not link, holds it: it names no charge.
    /// </summary>
    private async Task ForgetWhatItReturnsAsync(string returnLine)
    {
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Charge>().IgnoreQueryFilters()
                .Where(c => c.SourceModule == "pharmacy.ip.return" && c.SourceReference == returnLine)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.ReturnOfChargeId, (Guid?)null), Ct))
            .ShouldBe(1);
    }

    /// <summary>Puts a charge back as it was before a transaction of the test played another's save: its status and its bill.</summary>
    private async Task PutChargeAsync(Guid chargeId, ChargeStatus status, Guid? billId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Charge>().IgnoreQueryFilters()
                .Where(c => c.Id == chargeId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, status).SetProperty(c => c.BillId, billId), Ct))
            .ShouldBe(1);
    }

    /// <summary>
    /// A self-paying stay whose ₹3,000 injection the family paid on an interim bill, moved onto the company, and the injection
    /// sent back: with nothing else to bill, the final-bill call gives back the bill of returns that holds it. The interim bill as
    /// paid, that bill of returns, and the pharmacy's issue and return lines.
    /// </summary>
    private async Task<(BillDetail Interim, BillDetail Refund, string Issue, string ReturnLine)> ReturnOnItsOwnAsync(ApiClient billing, Guid companyId)
    {
        var (admission, account) = await AdmitAsync(PayerType.Self, null);
        var injection = $"Inj. Meropenem 1 g (batch MR{Letters(6)})";
        var issue = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, injection, 1m, "pharmacy.ip", issue);
        var (_, paid) = await InterimBillPaidAsync(billing, account);
        await MoveToCompanyAsync(billing, account, companyId);
        var returnLine = Guid.NewGuid().ToString();
        await PharmacyPostsAsync(admission, account, $"Returned: {injection}", -1m, "pharmacy.ip.return", returnLine, returnOfIssueLine: issue);
        var refund = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        refund.IsFinalBill.ShouldBeFalse();
        refund.Lines.ShouldHaveSingleItem().IsReturn.ShouldBeTrue();
        return (paid, refund, issue, returnLine);
    }

    /// <summary>The stay is put on the company (an insurer, corporate or scheme payer, with the patient's verified policy), after an interim bill.</summary>
    private async Task MoveToCompanyAsync(ApiClient billing, IpAccountDetail account, Guid companyId)
    {
        await server.VerifiedPolicyAsync(account.PatientId, companyId);
        var current = await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/{account.Id}");
        (await server.UpdateStayAsync(billing, account.Id, new UpdateIpAccountRequest(
            current.EstimatedAmount, PayerType.Corporate, companyId, null, null, RepriceUnbilledCharges: false, Notes: null, current.Version))).PayerId.ShouldBe(companyId);
    }

    /// <summary>The draft self-pay bill of a stay that is neither its final bill nor finalized: the one that holds the returns.</summary>
    private static async Task<BillDetail> RefundBillAsync(ApiClient billing, Guid admissionId, Guid finalBillId)
    {
        var drafts = (await BillsAsync(billing, admissionId)).Where(b => b.Id != finalBillId && !b.IsFinalBill && b.Status == BillStatus.Draft).ToList();
        return await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{drafts.ShouldHaveSingleItem().Id}");
    }

    /// <summary>The billing desk prepares the stay's final bill and finalizes it.</summary>
    private static async Task<BillDetail> FinalBillAsync(ApiClient billing, IpAccountDetail account)
    {
        var draft = await billing.PostAsync<BillDetail>($"/api/v1/billing/ip-accounts/{account.Id}/final-bill");
        draft.IsFinalBill.ShouldBeTrue();
        return await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
    }

    private static Task<BillDetail> BillOfAsync(ApiClient client, BillDetail bill) => client.GetAsync<BillDetail>($"/api/v1/billing/bills/{bill.Id}");

    /// <summary>The billing desk's counter shift, opened if no test has opened it yet: money is collected on a shift.</summary>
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

    private static async Task<List<ChargeDto>> ChargesAsync(ApiClient billing, Guid admissionId) =>
        (await billing.GetAsync<PagedResult<ChargeDto>>($"/api/v1/billing/charges?admissionId={admissionId}&pageSize=200"))
        .Items.Where(c => c.Status != ChargeStatus.Cancelled).ToList();

    private static async Task<string?> CodeAsync(HttpResponseMessage response) => (await ProblemAsync(response)).Code;

    /// <summary>A refusal's code and what it tells the billing desk.</summary>
    private static async Task<(string? Code, string? Detail)> ProblemAsync(HttpResponseMessage response)
    {
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(ApiClient.Json, Ct);
        return (problem.TryGetProperty("code", out var code) ? code.GetString() : null, problem.TryGetProperty("detail", out var detail) ? detail.GetString() : null);
    }

    private static string Letters(int length) => new([.. Enumerable.Range(0, length).Select(_ => (char)('A' + Random.Shared.Next(26)))]);

    private static string Digits(int length) => new([.. Enumerable.Range(0, length).Select(_ => (char)('0' + Random.Shared.Next(10)))]);
}
