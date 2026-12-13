using System.Net;
using System.Net.Http.Json;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Features.Insurance;
using HyFib.HealthCare360.Modules.Billing.Features.Payments;
using HyFib.HealthCare360.Modules.Billing.Features.Shifts;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A patient's charges and bills name the services they had and who gave them, so they follow the restricted-record rule
/// (EHR-07) as the bill itself does: the billing desk, which may not open a restricted (VIP) record, is refused a VIP
/// patient's charges, and every change to the VIP's bill (each change answers with the bill), with nothing changed; the bill
/// list names the VIP by initials only; a request for approval kept for others names the VIP the same way; and each look at
/// a patient's charges, and each list of bills, is recorded as access. The hospital administrator, who may open the record,
/// sees and changes it as before.
/// </summary>
public sealed class BillingRestrictedRecordTests(HospitalServer server)
{
    private const string Charges = "/api/v1/billing/charges";
    private const string Bills = "/api/v1/billing/bills";
    private const string Accounts = "/api/v1/billing/ip-accounts";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_billing_desk_is_refused_a_vip_patients_charges_and_bill_changes_and_sees_the_name_as_initials()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var vip = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Rajiv", "Billed" + BillingStay.Letters(8), isVip: true);
        var service = await BillingStay.ServiceAsync(server, "Rhinoplasty review (restricted test)", 700m);

        // The hospital administrator, who may open restricted records, charges the service and drafts the bill.
        var charge = await admin.PostAsync<ChargeDto>(Charges, new PostChargeRequest(vip.Id, null, null, service.Id, 1m, null, null, null, null, null));
        var draft = await admin.PostAsync<BillDetail>(Bills, new CreateBillRequest(null, vip.Id, null));
        draft.Lines.ShouldContain(l => l.ChargeId == charge.Id);

        // The billing desk: refused the charges, by patient and by id, and a new one; told only that the record is restricted.
        foreach (var path in new[] { $"{Charges}?patientId={vip.Id}", $"{Charges}/{charge.Id}" })
        {
            await RefusedAsync(billing, HttpMethod.Get, path, null);
        }

        await RefusedAsync(billing, HttpMethod.Post, Charges, new PostChargeRequest(vip.Id, null, null, service.Id, 1m, null, null, null, null, null));
        await RefusedAsync(billing, HttpMethod.Post, $"{Charges}/{charge.Id}/cancel", new CancelChargeRequest("Charged by mistake"));

        // Every change to the bill is refused, and changes nothing: each would answer with the bill and its services.
        await RefusedAsync(billing, HttpMethod.Post, $"{Bills}/{draft.Id}/lines", new AddBillLineRequest(service.Id, 1m, null, null, null, null, draft.Version));
        await RefusedAsync(billing, HttpMethod.Post, $"{Bills}/{draft.Id}/refresh", new BillVersionRequest(draft.Version));
        await RefusedAsync(billing, HttpMethod.Put, $"{Bills}/{draft.Id}/package", new SetBillPackageRequest(null, draft.Version));
        await RefusedAsync(billing, HttpMethod.Post, $"{Bills}/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
        await RefusedAsync(billing, HttpMethod.Delete, $"{Bills}/{draft.Id}?version={draft.Version}", null);
        await RefusedAsync(billing, HttpMethod.Post, Bills, new CreateBillRequest(null, vip.Id, null));
        var unchanged = await admin.GetAsync<BillDetail>($"{Bills}/{draft.Id}");
        (unchanged.Status, unchanged.Version, unchanged.Lines.Count).ShouldBe((draft.Status, draft.Version, draft.Lines.Count));

        // The bill list names the VIP by initials to the desk, as patient search does; the UHID stays. The administrator sees the name.
        var listed = (await billing.GetAsync<PagedResult<BillListItem>>($"{Bills}?patientId={vip.Id}")).Items.ShouldHaveSingleItem();
        (listed.PatientName, listed.Uhid).ShouldBe((PatientNames.Restricted(vip.FullName), vip.Uhid));
        (await billing.GetAsync<PagedResult<BillListItem>>($"{Bills}?search={vip.LastName}")).Items
            .ShouldAllBe(b => b.PatientName != vip.FullName);
        (await admin.GetAsync<PagedResult<BillListItem>>($"{Bills}?patientId={vip.Id}")).Items.ShouldHaveSingleItem().PatientName.ShouldBe(vip.FullName);

        // What the patient owes, and for which bills, is opened as the bills are: refused to the desk, read by the administrator.
        await RefusedAsync(billing, HttpMethod.Get, $"/api/v1/billing/patients/{vip.Id}/dues", null);
        (await admin.GetAsync<PatientDues>($"/api/v1/billing/patients/{vip.Id}/dues")).PatientId.ShouldBe(vip.Id);

        // The administrator lists the charges, recorded as access to the record, as the dues are; each list of bills is recorded
        // with whom it showed.
        (await admin.GetAsync<PagedResult<ChargeDto>>($"{Charges}?patientId={vip.Id}")).Items.ShouldContain(c => c.Id == charge.Id);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var events = scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking();
            (await events.CountAsync(e => e.Action == "patient.accessed" && e.PatientId == vip.Id && e.Summary == "Viewed the patient's charges", Ct))
                .ShouldBe(1, "the desk was refused before anything was read");
            (await events.CountAsync(e => e.Action == "patient.accessed" && e.PatientId == vip.Id && e.Summary == "Viewed the patient's dues", Ct))
                .ShouldBe(1, "the desk was refused before the dues were read");
            var searches = await events.Where(e => e.Action == "bill.searched" && e.Category == AuditCategories.PhiAccess).ToListAsync(Ct);
            searches.Count(e => e.Details != null && e.Details.Contains(vip.Id.ToString(), StringComparison.Ordinal)).ShouldBeGreaterThanOrEqualTo(2);
        }

        // Cleared away: the administrator discards the draft.
        using var discarded = await admin.SendRawAsync(HttpMethod.Delete, $"{Bills}/{unchanged.Id}?version={unchanged.Version}");
        discarded.IsSuccessStatusCode.ShouldBeTrue(await discarded.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>
    /// A stay's account names the patient, the services they had and what they owe: the billing desk is refused a VIP's stay,
    /// read or changed, with nothing changed, and its list names the VIP by initials; each list of stays, and each look at one,
    /// is recorded as access.
    /// </summary>
    [Fact]
    public async Task The_billing_desk_is_refused_a_vip_patients_stay_and_sees_the_name_as_initials_in_the_list()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        await using var stay = await BillingStay.AdmitAsync(server, vip: true);
        var account = await stay.AccountAsync(admin);

        // The desk is refused the stay's account, by id and by admission, its running bill, package and clearance.
        foreach (var path in new[]
                 {
                     $"{Accounts}/{account.Id}", $"{Accounts}/by-admission/{stay.AdmissionId}", $"{Accounts}/{account.Id}/running-bill",
                     $"{Accounts}/{account.Id}/package-status", $"{Accounts}/{account.Id}/clearance",
                 })
        {
            await RefusedAsync(billing, HttpMethod.Get, path, null);
        }

        // And every change to it, which changes nothing: no bill drafted, the payer, estimate and package as they were.
        await RefusedAsync(billing, HttpMethod.Post, $"{Accounts}/{account.Id}/interim-bills", new CreateInterimBillRequest(null));
        await RefusedAsync(billing, HttpMethod.Post, $"{Accounts}/{account.Id}/final-bill", null);
        await RefusedAsync(billing, HttpMethod.Post, $"{Accounts}/{account.Id}/settle", null);
        await RefusedAsync(billing, HttpMethod.Put, $"{Accounts}/{account.Id}", new UpdateIpAccountRequest(
            account.EstimatedAmount + 10_000m, PayerType.Self, null, null, null, RepriceUnbilledCharges: false, Notes: null, account.Version));
        await RefusedAsync(billing, HttpMethod.Put, $"{Accounts}/{account.Id}/package", new AssignPackageRequest(null, account.Version));
        (await admin.GetAsync<PagedResult<BillListItem>>($"{Bills}?admissionId={stay.AdmissionId}")).Items.ShouldBeEmpty();
        var unchanged = await stay.AccountAsync(admin);
        (unchanged.Version, unchanged.EstimatedAmount).ShouldBe((account.Version, account.EstimatedAmount));

        // The list of stays names the VIP by initials to the desk, the UHID kept; the administrator sees the name.
        var listed = (await billing.GetAsync<PagedResult<IpAccountListItem>>($"{Accounts}?search={account.AdmissionNumber}")).Items.ShouldHaveSingleItem();
        (listed.PatientName, listed.Uhid).ShouldBe((PatientNames.Restricted(stay.Patient.FullName), stay.Patient.Uhid));
        (await admin.GetAsync<PagedResult<IpAccountListItem>>($"{Accounts}?search={account.AdmissionNumber}")).Items.ShouldHaveSingleItem()
            .PatientName.ShouldBe(stay.Patient.FullName);

        // Each list is recorded as PHI access with whom it showed; the administrator's looks at the stay as access to the record.
        await using var scope = server.Services.CreateAsyncScope();
        var events = scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking();
        var searches = await events.Where(e => e.Action == "ip_account.searched" && e.Category == AuditCategories.PhiAccess).ToListAsync(Ct);
        searches.Count(e => e.Details != null && e.Details.Contains(stay.PatientId.ToString(), StringComparison.Ordinal)).ShouldBeGreaterThanOrEqualTo(2);
        (await events.CountAsync(e => e.Action == "patient.accessed" && e.PatientId == stay.PatientId
                                      && e.Summary == $"Viewed the IP account of admission {account.AdmissionNumber}", Ct))
            .ShouldBe(2, "the administrator read it twice; the desk was refused before anything was read");
    }

    [Fact]
    public async Task A_request_to_cancel_a_vip_patients_charge_names_the_patient_by_initials()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var vip = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Meera", "Veiled" + BillingStay.Letters(8), isVip: true);
        var service = await BillingStay.ServiceAsync(server, "Laser session (restricted test)", 5_000m);
        var charge = await admin.PostAsync<ChargeDto>(Charges, new PostChargeRequest(vip.Id, null, null, service.Id, 1m, null, null, null, null, null));

        // Worth more than the desk cancels alone: asked for, and the request (read by approvers who may not open the record)
        // names the patient by initials.
        using var asked = await admin.SendRawAsync(HttpMethod.Post, $"{Charges}/{charge.Id}/cancel", new CancelChargeRequest("Charged twice"));
        asked.StatusCode.ShouldBe(HttpStatusCode.Accepted, await asked.Content.ReadAsStringAsync(Ct));
        var request = (await asked.Content.ReadFromJsonAsync<ApprovalRequestDto>(ApiClient.Json, Ct)).ShouldNotBeNull();
        request.Summary.ShouldNotContain(vip.LastName);
        request.Details.ShouldAllBe(d => !d.Value.Contains(vip.LastName));
        request.Details.Single(d => d.Label == "Patient").Value.ShouldBe($"{PatientNames.Restricted(vip.FullName)} ({vip.Uhid})");
        await admin.PostAsync<ApprovalRequestDto>($"/api/v1/approvals/{request.Id}/withdraw", new WithdrawApprovalRequest(request.Version));
    }

    /// <summary>
    /// A receipt, a refund and an advance name the patient and what they paid for: the desk is refused a VIP's, read or taken,
    /// and the receipt and refund lists name the VIP by initials; the administrator's looks are recorded as access.
    /// </summary>
    [Fact]
    public async Task The_billing_desk_is_refused_a_vip_patients_receipts_refunds_and_advances_and_sees_the_name_as_initials()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        await using var stay = await BillingStay.AdmitAsync(server, vip: true);
        await stay.ChargeAsync(admin, (await BillingStay.ServiceAsync(server, "Dressing (restricted test)", 1_000m)).Id);
        var account = await stay.AccountAsync(admin);
        var draft = await admin.PostAsync<BillDetail>($"{Accounts}/{account.Id}/interim-bills", new CreateInterimBillRequest(null));
        var interim = await admin.PostAsync<BillDetail>($"{Bills}/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
        var upi = new PaymentLineInput(PaymentMode.Upi, 600m, "UTR" + BillingStay.Letters(9), null, null, null, null, null);
        using (var current = await admin.SendRawAsync(HttpMethod.Get, "/api/v1/billing/shifts/current"))
        {
            current.EnsureSuccessStatusCode();
            if (current.StatusCode == HttpStatusCode.NoContent)
            {
                await admin.PostAsync<ShiftDto>("/api/v1/billing/shifts/open", new OpenShiftRequest("OP billing", 0m));
            }
        }

        // The administrator takes an advance for the stay, and asks to give part of it back.
        var receipt = await admin.PostAsync<ReceiptDto>($"{Accounts}/{account.Id}/deposits", new CollectDepositRequest([upi], null));
        var refundId = (await admin.PostAsync<System.Text.Json.JsonElement>("/api/v1/billing/refunds",
            new RequestRefundRequest(null, account.Id, 100m, "Family asked for part of the advance back"))).GetProperty("id").GetGuid();

        // Refused, read or taken, with nothing taken.
        await RefusedAsync(billing, HttpMethod.Get, $"/api/v1/billing/receipts/{receipt.Id}", null);
        await RefusedAsync(billing, HttpMethod.Get, $"/api/v1/billing/refunds/{refundId}", null);
        await RefusedAsync(billing, HttpMethod.Get, $"/api/v1/billing/patients/{stay.PatientId}/advances", null);
        await RefusedAsync(billing, HttpMethod.Post, "/api/v1/billing/receipts", new CollectPaymentRequest(interim.Id, [upi with { Reference = "UTR" + BillingStay.Letters(9) }], null));
        await RefusedAsync(billing, HttpMethod.Post, $"{Accounts}/{account.Id}/deposits",
            new CollectDepositRequest([new PaymentLineInput(PaymentMode.Upi, 500m, "UTR123456789", null, null, null, null, null)], null));
        await RefusedAsync(billing, HttpMethod.Post, $"{Bills}/{interim.Id}/adjust-advance", new AdjustAdvanceRequest(Guid.NewGuid(), null, interim.Version));
        // Nor are the refund and reversal actions taken for the VIP: asking to reverse the receipt or for another refund, and
        // (by the accountant, who approves refunds but may not open the record) approving or rejecting the refund, paying it
        // out or recording it as not paid out.
        var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
        await RefusedAsync(billing, HttpMethod.Post, $"/api/v1/billing/receipts/{receipt.Id}/reversal",
            new ReverseReceiptRequest([receipt.Payments.ShouldHaveSingleItem().Id], ReversalReason.NotSettled, "Not in the bank statement"));
        await RefusedAsync(billing, HttpMethod.Post, "/api/v1/billing/refunds", new RequestRefundRequest(null, account.Id, 50m, "Family asked for more back"));
        await RefusedAsync(accountant, HttpMethod.Post, $"/api/v1/billing/refunds/{refundId}/approve", new ApproveRefundRequest("Agreed"));
        await RefusedAsync(accountant, HttpMethod.Post, $"/api/v1/billing/refunds/{refundId}/reject", new RejectRefundRequest("Not agreed"));
        await RefusedAsync(billing, HttpMethod.Post, $"/api/v1/billing/refunds/{refundId}/pay", new PayRefundRequest(PaymentMode.Upi, "UTR987654321"));
        await RefusedAsync(billing, HttpMethod.Post, $"/api/v1/billing/refunds/{refundId}/not-paid", new ReverseRefundRequest(ReversalReason.NotSettled, "Never reached the family"));
        (await admin.GetAsync<RefundDto>($"/api/v1/billing/refunds/{refundId}")).Status.ShouldBe(RefundStatus.Requested);

        (await admin.GetAsync<BillDetail>($"{Bills}/{interim.Id}")).PaidAmount.ShouldBe(0m);
        (await stay.AccountAsync(admin)).DepositBalance.ShouldBe(600m);

        // The lists name the VIP by initials to the desk; the administrator sees the name.
        var name = PatientNames.Restricted(stay.Patient.FullName);
        (await billing.GetAsync<PagedResult<ReceiptListItem>>($"/api/v1/billing/receipts?patientId={stay.PatientId}")).Items
            .ShouldHaveSingleItem().PatientName.ShouldBe(name);
        (await billing.GetAsync<PagedResult<RefundDto>>($"/api/v1/billing/refunds?patientId={stay.PatientId}")).Items
            .ShouldHaveSingleItem().PatientName.ShouldBe(name);
        (await admin.GetAsync<PagedResult<ReceiptListItem>>($"/api/v1/billing/receipts?patientId={stay.PatientId}")).Items
            .ShouldHaveSingleItem().PatientName.ShouldBe(stay.Patient.FullName);

        // The administrator opens them, each look recorded as access.
        (await admin.GetAsync<ReceiptDto>($"/api/v1/billing/receipts/{receipt.Id}")).Id.ShouldBe(receipt.Id);
        (await admin.GetAsync<RefundDto>($"/api/v1/billing/refunds/{refundId}")).Id.ShouldBe(refundId);
        await using var scope = server.Services.CreateAsyncScope();
        var events = scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking();
        (await events.CountAsync(e => e.Action == "patient.accessed" && e.PatientId == stay.PatientId
                                      && (e.Summary == $"Viewed receipt {receipt.ReceiptNumber}" || e.Summary!.StartsWith("Viewed refund ") || e.Summary == "Collected an in-patient advance"), Ct))
            .ShouldBe(4, "the administrator's advance and three looks (the refund twice); the desk was refused before anything was read or taken");
    }

    /// <summary>
    /// A pre-authorisation names the patient, the diagnosis and the planned procedure: the insurance desk, which may not open a
    /// restricted record, is refused a VIP's, read or acted on, and its list names the VIP by initials.
    /// </summary>
    [Fact]
    public async Task The_insurance_desk_is_refused_a_vip_patients_pre_authorisation_and_sees_the_name_as_initials()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var desk = await server.SignInAsync(HospitalServer.Users.InsuranceDesk);
        var insurer = await BillingStay.InsurerAsync(server, "Veiled Health");
        PolicyDto? policy = null;
        await using var stay = await BillingStay.AdmitAsync(server, PayerType.Insurance, insurer.Id, async patient => policy = await server.VerifiedPolicyAsync(patient, insurer.Id), vip: true);
        var request = new SavePreAuthRequest(policy!.Id, stay.AdmissionId, null, 40_000m, "L03.1 Cellulitis of other parts of limb (right leg)", null, "Cellulitis of the right leg; debridement.", 4, null, null);
        await RefusedAsync(desk, HttpMethod.Post, "/api/v1/insurance/preauths", request);
        var id = (await admin.PostAsync<System.Text.Json.JsonElement>("/api/v1/insurance/preauths", request)).GetProperty("id").GetGuid();

        await RefusedAsync(desk, HttpMethod.Get, $"/api/v1/insurance/preauths/{id}", null);
        await RefusedAsync(desk, HttpMethod.Post, $"/api/v1/insurance/preauths/{id}/submit", null);
        (await admin.GetAsync<PreAuthDetail>($"/api/v1/insurance/preauths/{id}")).Status.ShouldBe(PreAuthStatus.Draft);
        (await desk.GetAsync<PagedResult<PreAuthListItem>>($"/api/v1/insurance/preauths?admissionId={stay.AdmissionId}")).Items
            .ShouldHaveSingleItem().PatientName.ShouldBe(PatientNames.Restricted(stay.Patient.FullName));
        await admin.PostAsync($"/api/v1/insurance/preauths/{id}/submit");
    }

    /// <summary>Refused as a restricted record (403 <c>patient.restricted</c>), naming nothing of the patient's services.</summary>
    private static async Task RefusedAsync(ApiClient client, HttpMethod method, string path, object? body)
    {
        using var response = await client.SendRawAsync(method, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {path}: {text}");
        text.ShouldContain("patient.restricted");
        text.ShouldNotContain("(restricted test)");
    }
}
