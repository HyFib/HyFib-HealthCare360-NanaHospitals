using System.Net;
using System.Net.Http.Json;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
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

        // The administrator lists the charges, recorded as access to the record; each list of bills is recorded with whom it showed.
        (await admin.GetAsync<PagedResult<ChargeDto>>($"{Charges}?patientId={vip.Id}")).Items.ShouldContain(c => c.Id == charge.Id);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var events = scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>().AsNoTracking();
            (await events.CountAsync(e => e.Action == "patient.accessed" && e.PatientId == vip.Id && e.Summary == "Viewed the patient's charges", Ct))
                .ShouldBe(1, "the desk was refused before anything was read");
            var searches = await events.Where(e => e.Action == "bill.searched" && e.Category == AuditCategories.PhiAccess).ToListAsync(Ct);
            searches.Count(e => e.Details != null && e.Details.Contains(vip.Id.ToString(), StringComparison.Ordinal)).ShouldBeGreaterThanOrEqualTo(2);
        }

        // Cleared away: the administrator discards the draft.
        using var discarded = await admin.SendRawAsync(HttpMethod.Delete, $"{Bills}/{unchanged.Id}?version={unchanged.Version}");
        discarded.IsSuccessStatusCode.ShouldBeTrue(await discarded.Content.ReadAsStringAsync(Ct));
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
