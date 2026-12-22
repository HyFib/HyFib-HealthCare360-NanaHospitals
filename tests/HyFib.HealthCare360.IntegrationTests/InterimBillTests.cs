using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Features.Insurance;
using HyFib.HealthCare360.Modules.Billing.Features.Packages;
using HyFib.HealthCare360.Modules.Billing.Features.Payments;
using HyFib.HealthCare360.Modules.Billing.Features.Shifts;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Inpatient.Features.Admissions;
using HyFib.HealthCare360.Modules.Inpatient.Features.Beds;
using HyFib.HealthCare360.Modules.Inpatient.Features.Discharge;
using HyFib.HealthCare360.Modules.Inpatient.Features.Masters;
using HyFib.HealthCare360.Modules.Inpatient.Services;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.Extensions.DependencyInjection;
using CounterSaleLine = HyFib.HealthCare360.Modules.Pharmacy.Features.Sales.CounterSaleLine;
using CounterSaleRequest = HyFib.HealthCare360.Modules.Pharmacy.Features.Sales.CounterSaleRequest;
using PharmacyPaymentMode = HyFib.HealthCare360.Modules.Pharmacy.Domain.PaymentMode;
using PharmacySaleCreated = HyFib.HealthCare360.Modules.Pharmacy.Features.Sales.PharmacySaleCreated;
using SalePayment = HyFib.HealthCare360.Modules.Pharmacy.Domain.SalePayment;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Interim bills (IPB-05) through the real API. A self-paying patient's stay is billed in parts while he is in: an
/// interim bill takes the services not billed yet up to a day, no later bill carries them again, and the final bill holds
/// only what no interim bill took. Insured, scheme and package stays are billed once, at discharge: the payer's share
/// and the package's cover are worked out over the whole stay on the final bill, so they get no interim bill.
/// </summary>
public sealed class InterimBillTests(HospitalServer server)
{
    private const decimal Advance = 10_000m;

    private const string NothingLeftToBill = "Discharge initiated — nothing left to bill";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_self_paying_stay_is_billed_in_parts_and_the_final_bill_carries_only_what_no_interim_bill_took()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);

        // Admitted at 10:00 (IST) the day before yesterday, recorded as a late entry, so the stay crosses two midnights.
        var today = server.Today;
        var dayBefore = today.AddDays(-2);
        var yesterday = today.AddDays(-1);
        var patientId = await RegisterPatientAsync(frontOffice);
        var admission = await AdmitAsync(frontOffice, doctor, patientId, PayerType.Self, null, IndiaClock.AtLocal(dayBefore, new TimeOnly(10, 0)));
        var account = await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/by-admission/{admission.Id}");
        account.PayerType.ShouldBe(PayerType.Self);
        account.PayerId.ShouldBeNull();
        account.PackageId.ShouldBeNull();

        // Billing counter: takes an advance at admission.
        var shift = await OpenShiftAsync(billing);
        var deposit = await billing.PostAsync<ReceiptDto>($"/api/v1/billing/ip-accounts/{account.Id}/deposits",
            new CollectDepositRequest([Cash(Advance)], "Advance at admission", SurgeryEstimate: 400_000m));
        deposit.Purpose.ShouldBe(ReceiptPurpose.Deposit);
        (deposit.SurgeryEstimate, deposit.AdvancesPaid).ShouldBe((400_000m, Advance));

        // Raised for an advance by payment link, the estimate is the stay's from then on; the receipt keeps what it said.
        await billing.PutAsync($"/api/v1/billing/ip-accounts/{account.Id}/surgery-estimate", new SurgeryEstimateRequest(450_000m, (await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/{account.Id}")).Version));
        (await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/{account.Id}")).SurgeryEstimate.ShouldBe(450_000m);
        (await billing.GetAsync<ReceiptDto>($"/api/v1/billing/receipts/{deposit.Id}")).SurgeryEstimate.ShouldBe(400_000m);
        deposit.AdmissionNumber.ShouldBe(admission.AdmissionNumber, "the receipt prints the IPD number beside the UHID");
        await AdvanceIsListedAsync(billing, account, deposit);

        // The stay: every midnight spent in the bed is charged a bed day and a nursing day, and the consultant's visits
        // yesterday and today are charged. (A visit must be entered within 48 hours of it, and the evening of the day of
        // admission may be further back than that by now, so none is entered for that day.) The bed-day job runs hourly;
        // it is run here, so what the bills below carry does not depend on when it wakes.
        await RecordVisitAsync(doctor, admission.Id, IndiaClock.AtLocal(yesterday, new TimeOnly(11, 0)));
        await RecordVisitAsync(doctor, admission.Id, null);
        await PostDueBedDaysAsync(admission.Id);

        var charges = await ChargesAsync(billing, admission.Id);
        var upToYesterday = charges.Where(c => IndiaClock.LocalDate(c.ServiceDate) <= yesterday).ToList();
        upToYesterday.Select(c => (IndiaClock.LocalDate(c.ServiceDate), c.ServiceCode)).Order().ToArray().ShouldBe([
            (dayBefore, "BED-GEN"), (dayBefore, "NURS-DAY"),
            (yesterday, "BED-GEN"), (yesterday, "NURS-DAY"), (yesterday, "VISIT-DR"),
        ]);
        var todaysVisit = charges.Where(c => IndiaClock.LocalDate(c.ServiceDate) == today).ShouldHaveSingleItem();
        todaysVisit.ServiceCode.ShouldBe("VISIT-DR");

        // Billing desk: an interim bill of everything up to yesterday, that day included. It is an in-patient bill but not
        // the final bill, and with no payer the patient pays all of it.
        var interim = await billing.PostAsync<BillDetail>(Path(account, "interim-bills"), new CreateInterimBillRequest(yesterday));
        interim.Type.ShouldBe(BillType.InPatient);
        interim.IsFinalBill.ShouldBeFalse();
        interim.Status.ShouldBe(BillStatus.Draft);
        interim.AdmissionId.ShouldBe(admission.Id);
        interim.IpAccountId.ShouldBe(account.Id);
        interim.Lines.Select(l => l.ChargeId).Order().ToArray()
            .ShouldBe(upToYesterday.Select(c => c.Id).Order().ToArray(), "every service up to yesterday, and not today's visit");
        interim.NetAmount.ShouldBe(upToYesterday.Sum(c => c.NetAmount));
        interim.PayerId.ShouldBeNull();
        interim.PayerAmount.ShouldBe(0m);
        interim.PatientAmount.ShouldBe(interim.NetAmount);

        // The draft holds its services: a second interim bill of the same days finds nothing left to bill.
        await RefusedAsync(billing, account, yesterday, "billing.nothing_to_bill");

        // Finalized, it takes an in-patient bill number and its services are billed; today's visit is still to be billed.
        interim = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{interim.Id}/finalize", new BillVersionRequest(interim.Version));
        interim.Status.ShouldBe(BillStatus.Finalized);
        interim.BillNumber.ShouldNotBeNull().ShouldMatch(@"IB\d{8}$", "in-patient bills are numbered {FAC}IB{YY}{SEQ:6}, within the 16 characters of GST rule 46");
        interim.DueAmount.ShouldBe(interim.PatientAmount);
        // Pharmacy counter: the family buys medicine on credit during the stay, part paid. The bills of the stay show it.
        var pharmacist = await server.SignInAsync(HospitalServer.Users.Pharmacist);
        var medicine = await OwnMedicine.OnTheShelfAsync(server, pharmacist, tablets: 10m, mrp: 32m);
        var counterBill = await pharmacist.PostAsync<PharmacySaleCreated>("/api/v1/pharmacy/sales/counter", new CounterSaleRequest(
            medicine.StoreId, patientId, null, null, null, [new CounterSaleLine(medicine.ItemId, 3m, medicine.Batch.BatchId)], 0m,
            [new SalePayment(PharmacyPaymentMode.Cash, 40m, null), new SalePayment(PharmacyPaymentMode.Credit, 56m, null)], false));

        var running = await billing.GetAsync<RunningBill>(Path(account, "running-bill"));
        var owed = running.PharmacyCredits.ShouldNotBeNull().ShouldHaveSingleItem();
        (owed.InvoiceNumber, owed.Net, owed.Paid, owed.Due).ShouldBe((counterBill.InvoiceNumber, 96m, 40m, 56m));
        running.NetTotal.ShouldBe(charges.Sum(c => c.NetAmount), "the counter's bill is the pharmacy's own, in none of the hospital's amounts");
        running.Lines.ToDictionary(l => l.ServiceCode + l.ChargeId, l => l.Head).Where(l => l.Value == BillHead.Rooms).ShouldAllBe(l => l.Key.StartsWith("BED-GEN"));
        running.Lines.Count(l => l.Head == BillHead.Rooms).ShouldBe(charges.Count(c => c.ServiceCode == "BED-GEN"));
        running.Lines.Where(l => l.BillId == interim.Id).Select(l => (l.ChargeId, l.Status)).Order().ToArray()
            .ShouldBe(upToYesterday.Select(c => (c.Id, ChargeStatus.Billed)).Order().ToArray());
        running.UnbilledNet.ShouldBe(todaysVisit.NetAmount);

        // Billing counter: the family pays the interim bill.
        await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new CollectPaymentRequest(interim.Id, [Cash(interim.DueAmount)], "Interim bill"));
        (await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{interim.Id}")).Status.ShouldBe(BillStatus.Paid);

        // Without a day, an interim bill takes everything up to today: here today's visit alone. It is left in draft.
        var second = await billing.PostAsync<BillDetail>(Path(account, "interim-bills"), new CreateInterimBillRequest(null));
        second.IsFinalBill.ShouldBeFalse();
        second.Lines.ShouldHaveSingleItem().ChargeId.ShouldBe(todaysVisit.Id);

        // Doctor: orders a dressing before discharge (Billing charges a procedure when it is ordered).
        var dressing = await OrderDressingAsync(doctor, billing, patientId, admission);

        // Nurse: initiates the discharge. The final bill drafted then holds the dressing alone: every other service of the
        // stay is on an interim bill. No midnight has passed since the last bed day, so none is charged. The desk is told
        // the draft interim bill is to be finalized too.
        await nurse.PostAsync<DischargeResult>($"/api/v1/inpatient/admissions/{admission.Id}/discharge/initiate",
            new InitiateDischargeRequest(today, "Discharge advised on the ward round"));
        (await NoticesAsync(billing, account, "Discharge initiated — final bill drafted")).ShouldHaveSingleItem()
            .ShouldContain("A draft interim bill holds services too");
        var final = await billing.PostAsync<BillDetail>(Path(account, "final-bill"));
        final.IsFinalBill.ShouldBeTrue();
        final.Lines.ShouldHaveSingleItem().ChargeId.ShouldBe(dressing.Id, "no service is billed twice");
        final = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{final.Id}/finalize", new BillVersionRequest(final.Version));
        final.DueAmount.ShouldBe(dressing.NetAmount);
        (final.AdmissionNumber, final.VisitNumber).ShouldBe((admission.AdmissionNumber, null));

        // The advance pays finalized bills only: settled now, it would leave today's visit unpaid and refund the rest. The
        // account is settled once the draft interim bill is finalized.
        await RefusedAsync(billing, Path(account, "settle"), "billing.interim_bill_draft");
        second = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{second.Id}/finalize", new BillVersionRequest(second.Version));
        second.DueAmount.ShouldBe(todaysVisit.NetAmount);

        // The final bill holds the dressing alone, but its print is the account of the whole stay: the three bills, what they
        // come to, and the family's money (the paid interim bill and the advance) taken off it once.
        var overall = interim.NetAmount + second.NetAmount + final.NetAmount;
        var printed = (await billing.GetAsync<PrintableDocumentDto>($"/api/v1/billing/bills/{final.Id}/document")).Html;
        printed.ShouldContain(admission.AdmissionNumber);
        printed.ShouldContain("Stay summary: the whole stay");
        foreach (var number in new[] { interim.BillNumber, second.BillNumber, final.BillNumber, deposit.ReceiptNumber })
        {
            printed.ShouldContain(number.ShouldNotBeNull());
        }

        printed.ShouldContain($"₹{Money.FormatInr(overall)}");
        printed.ShouldContain($"Pharmacy counter credit bill {counterBill.InvoiceNumber}");
        printed.ShouldContain($"₹{Money.FormatInr(overall + 56m)}", customMessage: "the stay's total adds what the pharmacy counter is owed");
        // The advance is more than the hospital's bills: billing gives the rest of it back, and the pharmacy is still paid.
        var unusedAdvance = Advance - second.DueAmount - final.DueAmount;
        printed.ShouldContain($"<td>Net refund for the stay, both counters together</td><td class=\"num\">₹{Money.FormatInr(unusedAdvance - 56m)}</td>");
        printed.ShouldContain($"<td>Refund at the billing counter</td><td class=\"num\">₹{Money.FormatInr(unusedAdvance)}</td>");
        printed.ShouldContain("<td>Pay at the pharmacy counter</td><td class=\"num\">₹56.00</td>");
        printed.ShouldContain("Discharge advised");
        printed.ShouldNotContain("Discharged:", customMessage: "he has not left yet");
        printed.ShouldContain("<div class=\"title\">Reception copy</div>", customMessage: "the counter's print ends with the copy it keeps");
        (await billing.GetAsync<PrintableDocumentDto>($"/api/v1/billing/bills/{interim.Id}/document")).Html
            .ShouldNotContain("Stay summary", customMessage: "an interim bill is of its own days");

        // Swelling on the evening round keeps him: the discharge is revoked. The final bill is finalized already, yet the
        // account is not settled (nor the advance refunded) while he is in a bed. When the swelling settles, his
        // discharge begins again.
        await nurse.PostAsync<DischargeResult>($"/api/v1/inpatient/admissions/{admission.Id}/discharge/revoke",
            new RevokeDischargeRequest("Swelling around the wound on the evening round"));
        (await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/{account.Id}")).Status.ShouldBe(IpAccountStatus.Open);
        (await NoticesAsync(billing, account, "Discharge revoked — the stay goes on")).ShouldHaveSingleItem()
            .ShouldContain("services from now on go on a supplementary bill");
        await RefusedAsync(billing, Path(account, "settle"), "billing.discharge_not_initiated");
        await nurse.PostAsync<DischargeResult>($"/api/v1/inpatient/admissions/{admission.Id}/discharge/initiate",
            new InitiateDischargeRequest(today, "Swelling settled"));

        // Billing desk: settles the account. The advance pays what is still due on the open interim bill and on the final
        // bill, and what is left of it is to be refunded.
        var settled = await billing.PostAsync<SettlementResult>(Path(account, "settle"));
        settled.FinalBillId.ShouldBe(final.Id);
        settled.AdvanceAdjusted.ShouldBe(second.DueAmount + final.DueAmount);
        settled.RemainingDue.ShouldBe(0m);
        settled.RefundId.ShouldNotBeNull();
        settled.RefundRequested.ShouldBe(Advance - settled.AdvanceAdjusted);
        settled.RefundRequested.ShouldBe(unusedAdvance, "the refund asked for is the one the final bill printed; the pharmacy's bill takes none of it");
        (await billing.GetAsync<RunningBill>(Path(account, "running-bill"))).PharmacyCredits.ShouldNotBeNull().ShouldHaveSingleItem().Due.ShouldBe(56m);
        foreach (var bill in new[] { second, final })
        {
            var paid = await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{bill.Id}");
            paid.Status.ShouldBe(BillStatus.Paid);
            paid.Receipts.ShouldHaveSingleItem().Modes.ShouldBe(nameof(PaymentMode.Advance));
        }

        // Nurse: billing has cleared him, and she completes the discharge.
        (await nurse.GetAsync<DischargeClearanceDto>($"/api/v1/inpatient/admissions/{admission.Id}/discharge/clearance")).Cleared.ShouldBeTrue();
        await nurse.PostAsync<DischargeResult>($"/api/v1/inpatient/admissions/{admission.Id}/discharge/complete",
            new CompleteDischargeRequest(DischargeType.Normal, null, "Discharged home", NotifyPatient: false));
        (await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/{account.Id}")).Status.ShouldBe(IpAccountStatus.Discharged);

        // Interim bills are for the stay: once he has left there are none.
        await RefusedAsync(billing, account, null, "billing.ip_account_inactive");

        await CloseShiftAsync(billing, shift, Advance + interim.NetAmount);
    }

    /// <summary>
    /// A self-paying stay whose interim bills took every service: its discharge begins with nothing left to bill, so no
    /// final bill is drafted, the advance pays the interim bill, the patient is cleared and discharged, and the rest of
    /// the advance is to be refunded. Such a stay could not be discharged: the clearance waited for a final bill, a final
    /// bill with nothing on it cannot be finalized, and the account could not be settled without one.
    /// </summary>
    [Fact]
    public async Task A_stay_whose_interim_bills_took_every_service_is_settled_and_discharged_without_a_final_bill()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);

        // Admitted at 10:00 (IST) yesterday, recorded as a late entry, so the stay crosses one midnight.
        var today = server.Today;
        var admission = await AdmitAsync(
            frontOffice, doctor, await RegisterPatientAsync(frontOffice), PayerType.Self, null, IndiaClock.AtLocal(today.AddDays(-1), new TimeOnly(10, 0)));
        var account = await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/by-admission/{admission.Id}");
        var shift = await OpenShiftAsync(billing);
        await billing.PostAsync<ReceiptDto>($"/api/v1/billing/ip-accounts/{account.Id}/deposits",
            new CollectDepositRequest([Cash(Advance)], "Advance at admission"));

        // The stay: the night's bed and nursing day, and today's ward round.
        await RecordVisitAsync(doctor, admission.Id, null);
        await PostDueBedDaysAsync(admission.Id);
        var charges = await ChargesAsync(billing, admission.Id);
        charges.Select(c => c.ServiceCode).Order().ToArray().ShouldBe(["BED-GEN", "NURS-DAY", "VISIT-DR"]);

        // Billing desk, on the discharge day: an interim bill of everything up to today takes every service of the stay. It
        // is drafted for review.
        var interim = await billing.PostAsync<BillDetail>(Path(account, "interim-bills"), new CreateInterimBillRequest(null));
        interim.Lines.Select(l => l.ChargeId).Order().ToArray().ShouldBe(charges.Select(c => c.Id).Order().ToArray());

        // Management approves discharging him with dues: the family will pay after the weekend.
        var management = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var seen = await management.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/{account.Id}");
        await management.PostAsync(Path(account, "discharge-approval"), new ApproveDischargeWithDuesRequest("Family to pay after the weekend", seen.Version));

        // Nurse: initiates the discharge. No midnight has passed since the bed day, so nothing more is charged, and no final
        // bill is drafted: it would hold nothing, and an empty bill cannot be finalized. The desk is told to finalize the
        // draft interim bill first, and the account is not settled until it is.
        await nurse.PostAsync<DischargeResult>($"/api/v1/inpatient/admissions/{admission.Id}/discharge/initiate",
            new InitiateDischargeRequest(today, "Discharge advised on the ward round"));
        (await BillsAsync(billing, admission.Id)).ShouldHaveSingleItem().Id.ShouldBe(interim.Id);
        (await NoticesAsync(billing, account, NothingLeftToBill)).ShouldHaveSingleItem().ShouldContain("Finalize the draft interim bill");
        await RefusedAsync(billing, Path(account, "settle"), "billing.interim_bill_draft");
        interim = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{interim.Id}/finalize", new BillVersionRequest(interim.Version));
        await RefusedAsync(billing, Path(account, "final-bill"), "billing.billed_on_interim_bills");

        // A fever on the evening round keeps him: the discharge is revoked. The account is open again, so it is not
        // settled (and the advance not refunded) while he is still in a bed, and the approval to discharge him with dues is
        // withdrawn: it was for that discharge, and his dues grow with the stay. When the fever is gone, his discharge
        // begins again.
        var beforeRevoke = await management.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/{account.Id}");
        await nurse.PostAsync<DischargeResult>($"/api/v1/inpatient/admissions/{admission.Id}/discharge/revoke",
            new RevokeDischargeRequest("Fever spike on the evening round"));
        var reopened = await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/{account.Id}");
        (reopened.Status, reopened.DischargeWithDuesApproved, reopened.DischargeApprovalReason).ShouldBe((IpAccountStatus.Open, false, (string?)null));

        // Management, on a screen opened before the revocation, approves again: the account has changed since, and the
        // approval is refused rather than carried to the next discharge, when the dues will be larger.
        using (var stale = await management.SendRawAsync(HttpMethod.Post, Path(account, "discharge-approval"),
                   new ApproveDischargeWithDuesRequest("Family to pay after the weekend", beforeRevoke.Version)))
        {
            stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        }

        (await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/{account.Id}")).DischargeWithDuesApproved.ShouldBeFalse();
        (await NoticesAsync(billing, account, "Discharge revoked — the stay goes on")).ShouldHaveSingleItem()
            .ShouldContain("The approval to discharge with dues is withdrawn: the next discharge needs a new one.");
        (await management.GetAsync<PagedResult<AuditEventDto>>(
                $"/api/v1/admin/audit?patientId={account.PatientId}&action=billing.discharge_with_dues.withdrawn")).Items
            .ShouldHaveSingleItem().EntityId.ShouldBe(account.Id.ToString());
        await RefusedAsync(billing, Path(account, "settle"), "billing.discharge_not_initiated");
        await nurse.PostAsync<DischargeResult>($"/api/v1/inpatient/admissions/{admission.Id}/discharge/initiate",
            new InitiateDischargeRequest(today, "Afebrile overnight"));
        (await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/{account.Id}")).Status.ShouldBe(IpAccountStatus.DischargeInitiated);
        (await NoticesAsync(billing, account, NothingLeftToBill))[0].ShouldContain($"Settle the advance of ₹{Money.FormatInr(Advance)}.");

        // The clearance waits only for the patient's share of the interim bill.
        var clearance = await billing.GetAsync<ClearanceDto>(Path(account, "clearance"));
        (clearance.BilledOnInterimBills, clearance.HasFinalBill, clearance.UnbilledCount, clearance.Cleared).ShouldBe((true, false, 0, false));
        clearance.PatientDue.ShouldBe(interim.DueAmount);
        clearance.Reason.ShouldNotBeNull().ShouldContain("is due from the patient");

        // Billing desk: settles the account. The advance pays the interim bill, and what is left of it is to be refunded.
        var settled = await billing.PostAsync<SettlementResult>(Path(account, "settle"));
        settled.FinalBillId.ShouldBeNull();
        settled.AdvanceAdjusted.ShouldBe(interim.DueAmount);
        settled.RemainingDue.ShouldBe(0m);
        settled.RefundId.ShouldNotBeNull();
        settled.RefundRequested.ShouldBe(Advance - interim.DueAmount);
        (await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{interim.Id}")).Status.ShouldBe(BillStatus.Paid);

        // Nurse: billing has cleared him, and she completes the discharge.
        (await nurse.GetAsync<DischargeClearanceDto>($"/api/v1/inpatient/admissions/{admission.Id}/discharge/clearance")).Cleared.ShouldBeTrue();
        await nurse.PostAsync<DischargeResult>($"/api/v1/inpatient/admissions/{admission.Id}/discharge/complete",
            new CompleteDischargeRequest(DischargeType.Normal, null, "Discharged home", NotifyPatient: false));
        (await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/{account.Id}")).Status.ShouldBe(IpAccountStatus.Discharged);

        await CloseShiftAsync(billing, shift, Advance);
    }

    [Fact]
    public async Task Insured_scheme_and_package_stays_are_billed_once_at_discharge_so_they_get_no_interim_bill()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var doctor = await server.SignInAsync(HospitalServer.Users.Doctor);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var payers = await billing.GetAsync<List<PayerListItem>>("/api/v1/insurance/payers");

        // A cashless admission with an insurer, and a CGHS beneficiary's on credit. The payer's share (co-pay, what it
        // never pays, and at most the amount it approved) is worked out on the final bill, and claimed from it.
        foreach (var (payerType, code) in new[] { (PayerType.Insurance, "STAR"), (PayerType.GovernmentScheme, "CGHS") })
        {
            var payer = payers.Single(p => p.Code == code);
            var (insured, insuredAccount) = await AdmitWithAVisitAsync(frontOffice, doctor, billing, payerType, payer.Id);
            insuredAccount.PayerId.ShouldBe(payer.Id);

            await RefusedAsync(billing, insuredAccount, null, "billing.interim_insured");
            (await BillsAsync(billing, insured.Id)).ShouldBeEmpty();

            // Meanwhile the running bill shows the stay and the payer's estimated share.
            var running = await billing.GetAsync<RunningBill>(Path(insuredAccount, "running-bill"));
            running.UnbilledNet.ShouldBeGreaterThan(0m);
            running.Insurance.ShouldNotBeNull().PayerId.ShouldBe(payer.Id);
        }

        // A self-paying stay at a package: what the package absorbs is worked out over the final bill's services, so the
        // stay is not billed in parts either.
        var package = await PackageAsync(await server.SignInAsync(HospitalServer.Users.HospitalAdmin));
        var (packaged, account) = await AdmitWithAVisitAsync(frontOffice, doctor, billing, PayerType.Self, null);
        account = await server.AssignStayPackageAsync(billing, account.Id, package.Id);

        await RefusedAsync(billing, account, null, "billing.interim_package");
        (await BillsAsync(billing, packaged.Id)).ShouldBeEmpty();

        // Taken off the package, the stay is billed in parts like any self-paying stay.
        account = await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/{account.Id}");
        await billing.PutAsync(Path(account, "package"), new AssignPackageRequest(null, account.Version));
        var interim = await billing.PostAsync<BillDetail>(Path(account, "interim-bills"), new CreateInterimBillRequest(null));
        interim.Lines.ShouldHaveSingleItem().ServiceCode.ShouldBe("VISIT-DR");
        interim.PackageCoveredAmount.ShouldBe(0m);
    }

    // ---------------------------------------------------------------------- steps

    /// <summary>
    /// Billing desk: finds the advance just taken on the list of advances, by the admission number, with the patient, the
    /// consultant and the ward, and downloads the same list. The laboratory may read neither.
    /// </summary>
    private async Task AdvanceIsListedAsync(ApiClient billing, IpAccountDetail account, ReceiptDto deposit)
    {
        var path = $"/api/v1/billing/ip-advances?from={server.Today:yyyy-MM-dd}&to={server.Today:yyyy-MM-dd}&search={account.AdmissionNumber}";
        var list = await billing.GetAsync<IpAdvanceList>(path);
        (list.TotalCount, list.TotalAmount, list.TotalReversed).ShouldBe((1, Advance, 0m));
        var listed = list.Items.ShouldHaveSingleItem();
        (listed.ReceiptNumber, listed.AdmissionNumber, listed.PatientId, listed.IpAccountId).ShouldBe(
            (deposit.ReceiptNumber, account.AdmissionNumber, account.PatientId, account.Id));
        listed.Ward.ShouldNotBeNullOrEmpty();
        listed.Doctor.ShouldNotBeNullOrEmpty();
        listed.Age.ShouldNotBeNullOrEmpty();
        (await billing.GetAsync<IpAdvanceList>($"{path}&page=2")).TotalAmount.ShouldBe(Advance, "the total is of every advance found, whatever the page");
        (await billing.GetAsync<IpAdvanceList>("/api/v1/billing/ip-advances?from=2020-01-01&to=2020-01-31")).Items.ShouldBeEmpty();

        var export = path.Replace("ip-advances", "ip-advances/export", StringComparison.Ordinal);
        using (var file = await billing.SendRawAsync(HttpMethod.Get, export))
        {
            file.EnsureSuccessStatusCode();
            (await file.Content.ReadAsStringAsync(Ct)).ShouldContain(deposit.ReceiptNumber);
        }

        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        using var refused = await lab.SendRawAsync(HttpMethod.Get, path);
        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    /// <summary>
    /// Front office: registers a new patient. The random surname, date of birth and mobile number keep the duplicate check
    /// quiet, as no other patient has them.
    /// </summary>
    private static async Task<Guid> RegisterPatientAsync(ApiClient frontOffice)
    {
        var surname = Letters(8);
        var created = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mr.", FirstName: TestPatients.FirstName("Suresh"), MiddleName: null, LastName: surname[0] + surname[1..].ToLowerInvariant(), Gender: Gender.Male,
            DateOfBirth: new DateOnly(1955, 1, 1).AddDays(Random.Shared.Next(365 * 10)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null,
            BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null, AbhaNumber: null,
            AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false));
        return created.Id;
    }

    /// <summary>Front office: admits the patient under the doctor to a free bed of the male general ward.</summary>
    private async Task<AdmissionCreated> AdmitAsync(
        ApiClient frontOffice, ApiClient doctor, Guid patientId, PayerType payerType, Guid? payerId, DateTimeOffset? admittedAt)
    {
        var consultantId = (await doctor.GetAsync<JsonElement>("/api/v1/auth/me")).GetProperty("practitionerId").GetGuid();
        var ward = (await frontOffice.GetAsync<List<WardDto>>("/api/v1/inpatient/wards")).Single(w => w.Code == "GWM");
        var bed = await TestBeds.AddAsync(server, ward.Id);
        return await frontOffice.PostAsync<AdmissionCreated>("/api/v1/inpatient/admissions", new AdmitPatientRequest(
            PatientId: patientId, BedId: bed.BedId, Type: AdmissionType.Elective, Source: AdmissionSource.OutPatient, SourceVisitId: null,
            DepartmentId: null, AdmittingPractitionerId: consultantId, ConsultantPractitionerId: consultantId,
            ProvisionalDiagnosis: "Cellulitis of the right leg", ReferredBy: null, PayerType: payerType, PayerId: payerId, PolicyNumber: null,
            IsMlc: false, MlcNumber: null, ExpectedDischargeDate: null, AttendantName: null, AttendantRelation: null, AttendantPhone: null,
            AdmittedAt: admittedAt, Notes: null));
    }

    /// <summary>A patient admitted now and seen once by the consultant, with his IP account.</summary>
    private async Task<(AdmissionCreated Admission, IpAccountDetail Account)> AdmitWithAVisitAsync(
        ApiClient frontOffice, ApiClient doctor, ApiClient billing, PayerType payerType, Guid? payerId)
    {
        var patient = await RegisterPatientAsync(frontOffice);
        if (payerId is { } coveredBy)
        {
            // A stay goes on a payer only on the patient's policy with it, verified by someone other than whoever recorded it.
            await server.VerifiedPolicyAsync(patient, coveredBy);
        }

        var admission = await AdmitAsync(frontOffice, doctor, patient, payerType, payerId, null);
        await RecordVisitAsync(doctor, admission.Id, null);
        var account = await billing.GetAsync<IpAccountDetail>($"/api/v1/billing/ip-accounts/by-admission/{admission.Id}");
        account.PayerType.ShouldBe(payerType);
        return (admission, account);
    }

    /// <summary>Doctor: records a ward-round visit at a time of the stay (now when none is given), which is charged.</summary>
    private static async Task RecordVisitAsync(ApiClient doctor, Guid admissionId, DateTimeOffset? visitedAt)
    {
        var visit = await doctor.PostAsync<ConsultantVisitDto>($"/api/v1/inpatient/admissions/{admissionId}/consultant-visits",
            new RecordConsultantVisitRequest(null, visitedAt, "Seen on the ward round"));
        visit.IsCharged.ShouldBeTrue(visit.ChargeError);
    }

    /// <summary>
    /// Charges the bed and nursing days due so far, as the hourly bed-day job (<c>BedDayChargeJob</c>) does: each day is
    /// charged once, whoever posts it first.
    /// </summary>
    private async Task PostDueBedDaysAsync(Guid admissionId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<InpatientChargeService>().PostDueBedDaysAsync(admissionId, null, Ct);
    }

    /// <summary>Doctor: orders a dressing for the in-patient; returns the charge Billing posted for it.</summary>
    private static async Task<ChargeDto> OrderDressingAsync(ApiClient doctor, ApiClient billing, Guid patientId, AdmissionCreated admission)
    {
        var dressing = (await doctor.GetAsync<List<ServiceItemDto>>("/api/v1/masters/lookups/services?search=PROC-DRESS")).Single(s => s.Code == "PROC-DRESS");
        await doctor.PostAsync<OrderDto>("/api/v1/clinical/orders", new PlaceOrderRequest(
            patientId, null, admission.VisitId, admission.Id, OrderPriority.Routine, "Dressing of the leg before discharge",
            [new OrderLineRequest(dressing.Id, null)], null, false));
        return (await ChargesAsync(billing, admission.Id)).Where(c => c.ServiceCode == "PROC-DRESS").ShouldHaveSingleItem();
    }

    /// <summary>The admin: a package for admissions with the bed days and the consultant's visits of a short stay.</summary>
    private async Task<PackageDetail> PackageAsync(ApiClient admin)
    {
        const string name = "Cellulitis care (3 days)";
        var item = await server.CreateServiceAsync(admin, new SaveServiceItemRequest(
            $"SV-{Letters(8)}", name, null, ServiceCategory.Package, null, 9000m, 0m, null, true, false, null, true, null));
        return await server.SavePackageAsync(admin, new SavePackageRequest(
            $"PKG-{Letters(8)}", name, item.Id, 9000m, 3, null, PackageUse.InPatient, null, true,
            [
                new PackageInclusionInput(null, ServiceCategory.BedCharge, 3m, null, "Three bed days"),
                new PackageInclusionInput(null, ServiceCategory.DoctorVisit, 3m, null, "A consultant visit a day"),
            ],
            null));
    }

    /// <summary>Billing desk: asks for an interim bill and is refused with the rule's code (422).</summary>
    private static Task RefusedAsync(ApiClient billing, IpAccountDetail account, DateOnly? upTo, string code) =>
        RefusedAsync(billing, Path(account, "interim-bills"), code, new CreateInterimBillRequest(upTo));

    /// <summary>Billing desk: posts to <paramref name="path"/> and is refused with the rule's code (422).</summary>
    private static async Task RefusedAsync(ApiClient billing, string path, string code, object? body = null)
    {
        using var response = await billing.SendRawAsync(HttpMethod.Post, path, body);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadAsStringAsync(Ct)).ShouldContain(code);
    }

    /// <summary>
    /// Billing counter: opens the cashier's shift for the money this test collects (counter money needs one); null when a
    /// shift is open already.
    /// </summary>
    private static async Task<ShiftDto?> OpenShiftAsync(ApiClient billing)
    {
        using var current = await billing.SendRawAsync(HttpMethod.Get, "/api/v1/billing/shifts/current");
        current.EnsureSuccessStatusCode();
        return current.StatusCode == HttpStatusCode.NoContent
            ? await billing.PostAsync<ShiftDto>("/api/v1/billing/shifts/open", new OpenShiftRequest("IP billing", 0m))
            : null;
    }

    /// <summary>Closes the shift the test opened, with exactly the cash it took, so no other test finds it open.</summary>
    private static async Task CloseShiftAsync(ApiClient billing, ShiftDto? opened, decimal cash)
    {
        if (opened is null)
        {
            return;
        }

        var shift = await billing.GetAsync<ShiftDto>($"/api/v1/billing/shifts/{opened.Id}");
        shift.ExpectedCash.ShouldBe(cash);
        var closed = await billing.PostAsync<ShiftDto>($"/api/v1/billing/shifts/{opened.Id}/close", new CloseShiftRequest(cash, null, shift.Version));
        closed.Variance.ShouldBe(0m);
    }

    // ---------------------------------------------------------------------- look-ups

    private static async Task<List<ChargeDto>> ChargesAsync(ApiClient billing, Guid admissionId) =>
        (await billing.GetAsync<PagedResult<ChargeDto>>($"/api/v1/billing/charges?admissionId={admissionId}&pageSize=200"))
        .Items.Where(c => c.Status != ChargeStatus.Cancelled).ToList();

    private static async Task<IReadOnlyList<BillListItem>> BillsAsync(ApiClient billing, Guid admissionId) =>
        (await billing.GetAsync<PagedResult<BillListItem>>($"/api/v1/billing/bills?admissionId={admissionId}")).Items;

    /// <summary>What the billing desk was told about the account under this title, the latest first.</summary>
    private static async Task<List<string>> NoticesAsync(ApiClient billing, IpAccountDetail account, string title) =>
        [.. (await billing.GetAsync<PagedResult<UserNotificationDto>>("/api/v1/notifications?pageSize=200")).Items
            .Where(n => n.Link == $"/billing/ip-accounts/{account.Id}" && n.Title == title)
            .OrderByDescending(n => n.CreatedAt)
            .Select(n => n.Body ?? string.Empty)];

    private static string Path(IpAccountDetail account, string action) => $"/api/v1/billing/ip-accounts/{account.Id}/{action}";

    private static PaymentLineInput Cash(decimal amount) => new(PaymentMode.Cash, amount, null, null, null, null, null, null);

    private static string Letters(int length) => new([.. Enumerable.Range(0, length).Select(_ => (char)('A' + Random.Shared.Next(26)))]);

    private static string Digits(int length) => new([.. Enumerable.Range(0, length).Select(_ => (char)('0' + Random.Shared.Next(10)))]);
}
