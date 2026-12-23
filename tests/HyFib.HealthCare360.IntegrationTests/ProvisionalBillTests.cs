using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Features.Insurance;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A stay's provisional bill for its insurer (docs/design/insurance-claim-documents.md, G11) is the final bill as it would be
/// at the same time: its lines and totals are the draft final bill's, under the cashless form's heads, with the payer's reason
/// for each line it does not pay, and looking at it changes nothing. Recorded as sent, it is numbered {IP number}/PB/{n}, its
/// PDF kept with the pre-auth's documents; it is never issued as a bill.
/// </summary>
public sealed class ProvisionalBillTests(HospitalServer server)
{
    private const string Accounts = "/api/v1/billing/ip-accounts";
    private const string PreAuths = "/api/v1/insurance/preauths";
    private const string NonPayables = "/api/v1/insurance/non-payable-items";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Its_lines_and_totals_are_the_final_bills_and_looking_at_it_changes_nothing()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var (stay, account, _) = await InsuredStayAsync("Provisional Health", coPayPercent: 10m, approved: 12_000m);
        await using var _stay = stay;

        var preview = await billing.GetAsync<ProvisionalBillDto>($"{Accounts}/{account.Id}/provisional-bill?purpose={ProvisionalBillPurpose.Enhancement}");
        (await FinalBillsAsync(stay.AdmissionId)).ShouldBe(0, "a preview stages the final bill and saves nothing");
        var draft = await billing.PostAsync<BillDetail>($"{Accounts}/{account.Id}/final-bill");

        // The final bill's own lines, each under one head of the cashless form, the kit with the payer's reason.
        Lines(preview.Lines.Select(l => l.Line)).ShouldBe(Lines(draft.Lines));
        var kit = preview.Lines.Single(l => l.Line.Description.StartsWith("Admission kit", StringComparison.Ordinal));
        (kit.Head, kit.Line.IsPayerPayable, kit.NonPayableReason).ShouldBe((ClaimHead.Consumables, false, "IRDAI list I: the patient's admission kit"));
        preview.Lines.Where(l => l.Line.IsPayerPayable).ShouldAllBe(l => l.NonPayableReason == null);
        preview.Heads.Sum(h => h.Net).ShouldBe(preview.Totals.NetCharges);

        // The final bill's totals; A to E from its lines, D the pre-auth's approval and E what is presented beyond it.
        var t = preview.Totals;
        (t.GrossAmount, t.TaxAmount, t.RoundOffAmount, t.NetAmount, t.PayerAmount, t.PatientAmount, t.CoPayAmount, t.NonPayableAmount)
            .ShouldBe((draft.GrossAmount, draft.TaxAmount, draft.RoundOffAmount, draft.NetAmount, draft.PayerAmount, draft.PatientAmount, draft.CoPayAmount, draft.NonPayableAmount));
        t.NetCharges.ShouldBe(draft.Lines.Sum(l => l.NetAmount));
        t.NetCharges.ShouldBe(draft.NetAmount - draft.RoundOffAmount);
        (t.NonPayable, t.Presented).ShouldBe((draft.NonPayableAmount, t.NetCharges - 900m));
        (t.ApprovedSoFar, t.FurtherRequested).ShouldBe((12_000m, t.Presented - 12_000m));
        preview.PatientShare.CoPay.ShouldBe(Money.PercentOf(t.Presented, 10m));
        (preview.Number, preview.Sequence, preview.Purpose).ShouldBe(((string?)null, 1, ProvisionalBillPurpose.Enhancement));
        preview.Cover.SumInsured.ShouldBeNull("the policy was saved with no sum insured, which the form saves as 0");

        // The stay's days as its record counts them, as the discharge summary prints them; a stay still going on is not
        // counted as if it ended at the preview, which would claim a bed day its lines do not have.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var recorded = await scope.ServiceProvider.GetRequiredService<IStayDetailsSource>().FindAsync(stay.AdmissionId, null, Ct);
            preview.Stay.Days.ShouldBe(recorded!.Days);
        }

        // Looked at again with the draft final bill made, the draft is as it was saved.
        await billing.GetAsync<ProvisionalBillDto>($"{Accounts}/{account.Id}/provisional-bill");
        var again = await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}");
        (again.Version, again.NetAmount, again.Lines.Count).ShouldBe((draft.Version, draft.NetAmount, draft.Lines.Count));

        // Its print is stamped as a preview, numbered as it would be.
        var printed = await billing.GetAsync<PrintableDocumentDto>($"{Accounts}/{account.Id}/provisional-bill/document?purpose={ProvisionalBillPurpose.Enhancement}");
        printed.Html.ShouldContain("PREVIEW — NOT RECORDED", Case.Sensitive);
        printed.Html.ShouldContain($"{account.AdmissionNumber}/PB/1 (preview, not recorded)", Case.Sensitive);

        using var discarded = await billing.SendRawAsync(HttpMethod.Delete, $"/api/v1/billing/bills/{draft.Id}?version={draft.Version}");
        discarded.IsSuccessStatusCode.ShouldBeTrue(await discarded.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Recorded_as_sent_it_is_numbered_in_turn_kept_with_the_pre_auth_and_never_issued_as_a_bill()
    {
        var desk = await server.SignInAsync(HospitalServer.Users.InsuranceDesk);
        var (stay, account, preAuthId) = await InsuredStayAsync("Sent Health", coPayPercent: 0m, approved: 5_000m);
        await using var _stay = stay;

        // When the PDF cannot be made, nothing is recorded.
        using (var refused = await RecordAsync(desk, account.Id, ProvisionalBillPurpose.Enhancement, TestPdfRenderer.Fails))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable, await refused.Content.ReadAsStringAsync(Ct));
        }

        (await desk.GetAsync<List<ProvisionalBillSummary>>($"{Accounts}/{account.Id}/provisional-bills")).ShouldBeEmpty();

        var first = await RecordedAsync(desk, account.Id, ProvisionalBillPurpose.Enhancement);
        var second = await RecordedAsync(desk, account.Id, ProvisionalBillPurpose.FinalAuthorisation);
        (first.Number, first.Sequence, second.Number, second.Sequence)
            .ShouldBe(($"{account.AdmissionNumber}/PB/1", 1, $"{account.AdmissionNumber}/PB/2", 2));
        (second.ApprovedSoFar, second.FurtherRequested).ShouldBe((5_000m, second.Presented - 5_000m));
        (await desk.GetAsync<List<ProvisionalBillSummary>>($"{Accounts}/{account.Id}/provisional-bills")).Select(b => b.Number)
            .ShouldBe([first.Number, second.Number]);

        // The PDF as sent: the provisional bill numbered, naming the one before, no longer a preview.
        using var pdf = await desk.Http.GetAsync($"{Accounts}/{account.Id}/provisional-bills/{second.Id}/pdf", Ct);
        pdf.StatusCode.ShouldBe(HttpStatusCode.OK);
        pdf.Content.Headers.ContentType?.MediaType.ShouldBe("application/pdf");
        var page = TestPdfRenderer.PageOf(await pdf.Content.ReadAsByteArrayAsync(Ct));
        page.ShouldContain($"Number: <b>{second.Number}</b>", Case.Sensitive);
        page.ShouldContain($"{first.Number}, ", Case.Sensitive);
        page.ShouldNotContain("PREVIEW", Case.Sensitive);

        // With the pre-auth's documents, so a claim made from it carries them.
        (await desk.GetAsync<PreAuthDetail>($"{PreAuths}/{preAuthId}")).DocumentFileIds.ShouldBe([first.FileId, second.FileId], ignoreOrder: true);

        // Never a bill: no bill of the stay, nothing in the issued-document register; each one in the audit trail.
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        (await FinalBillsAsync(stay.AdmissionId)).ShouldBe(0);
        (await db.Set<IssuedDocument>().AsNoTracking().AnyAsync(d => d.RecordId == first.Id || d.RecordId == second.Id || d.DocumentType == PrintTemplateCatalog.ProvisionalBill, Ct))
            .ShouldBeFalse();
        (await db.Set<AuditEvent>().AsNoTracking().CountAsync(a => a.Action == "billing.provisional_bill.recorded" && (a.EntityId == first.Id.ToString() || a.EntityId == second.Id.ToString()), Ct))
            .ShouldBe(2);
    }

    [Fact]
    public async Task A_self_paying_stay_has_none()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        await using var stay = await BillingStay.AdmitAsync(server);
        await stay.ChargeAsync(billing, (await BillingStay.ServiceAsync(server, "Dressing (self-pay provisional test)", 800m)).Id);
        var account = await stay.AccountAsync(billing);

        using var response = await billing.SendRawAsync(HttpMethod.Get, $"{Accounts}/{account.Id}/provisional-bill");

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString().ShouldBe("billing.provisional_bill_no_payer");
    }

    /// <summary>
    /// A stay insured by a new insurer under a verified policy with <paramref name="coPayPercent"/>, a ₹20,000 procedure and two
    /// admission kits (₹450 each) on the insurer's non-payable list, and a pre-auth approved for <paramref name="approved"/>.
    /// </summary>
    private async Task<(BillingStay Stay, IpAccountDetail Account, Guid PreAuthId)> InsuredStayAsync(string insurerName, decimal coPayPercent, decimal approved)
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var desk = await server.SignInAsync(HospitalServer.Users.InsuranceDesk);
        var checker = await server.SignInAsync(HospitalServer.Users.SecondInsuranceDesk);
        var insurer = await BillingStay.InsurerAsync(server, insurerName);
        var procedure = await BillingStay.ServiceAsync(server, $"Debridement ({insurerName})", 20_000m);
        var kit = await BillingStay.ServiceAsync(server, $"Admission kit ({insurerName})", 450m, ServiceCategory.Consumable);
        var asked = await admin.PostAsync<ApprovalRequestDto>(NonPayables, new SaveNonPayableItemRequest(insurer.Id, kit.Id, null, "IRDAI list I: the patient's admission kit"));
        using (var approval = await accountant.SendRawAsync(HttpMethod.Post, $"/api/v1/approvals/{asked.Id}/approve",
                   new ApproveRequest(null, (await accountant.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}")).Version)))
        {
            approval.IsSuccessStatusCode.ShouldBeTrue(await approval.Content.ReadAsStringAsync(Ct));
        }

        PolicyDto? policy = null;
        var stay = await BillingStay.AdmitAsync(server, PayerType.Insurance, insurer.Id, async p => policy = await server.VerifiedPolicyAsync(p, insurer.Id, coPayPercent));
        await stay.ChargeAsync(billing, procedure.Id);
        await stay.ChargeAsync(billing, kit.Id, 2m);
        var preAuthId = (await desk.PostAsync<JsonElement>(PreAuths, new SavePreAuthRequest(
            policy!.Id, stay.AdmissionId, null, 30_000m, "L03.1 Cellulitis of other parts of limb (right leg)", null, "Cellulitis of the right leg; IV antibiotics and debridement.", 4, null, null)))
            .GetProperty("id").GetGuid();
        await desk.PostAsync($"{PreAuths}/{preAuthId}/submit");
        var submitted = await desk.GetAsync<PreAuthDetail>($"{PreAuths}/{preAuthId}");
        await MakerChecker.ApproveAsync(checker, await desk.PostAsync<ApprovalRequestDto>(
            $"{PreAuths}/{preAuthId}/approve", new ApprovePreAuthRequest(approved, "PA-" + BillingStay.Letters(6).ToUpperInvariant(), submitted.Version)));
        return (stay, await stay.AccountAsync(billing), preAuthId);
    }

    private static async Task<ProvisionalBillSummary> RecordedAsync(ApiClient desk, Guid accountId, ProvisionalBillPurpose purpose)
    {
        using var response = await RecordAsync(desk, accountId, purpose, TestPdfRenderer.Made);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ProvisionalBillSummary>(ApiClient.Json, Ct))!;
    }

    private static Task<HttpResponseMessage> RecordAsync(ApiClient desk, Guid accountId, ProvisionalBillPurpose purpose, string pdf)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{Accounts}/{accountId}/provisional-bills")
        {
            Content = JsonContent.Create(new RecordProvisionalBillRequest(purpose), options: ApiClient.Json),
        };
        request.Headers.Add(TestPdfRenderer.Header, pdf);
        return desk.Http.SendAsync(request, Ct);
    }

    private async Task<int> FinalBillsAsync(Guid admissionId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Bill>().AsNoTracking().IgnoreQueryFilters()
            .CountAsync(b => b.AdmissionId == admissionId, Ct);
    }

    // A line as both bills read it, but for its id: a preview stages lines of its own.
    /// <summary>The lines alike on both papers: the bill's own heads (General, Lab…) are not the cashless form's.</summary>
    private static List<BillLineDto> Lines(IEnumerable<BillLineDto> lines) => [.. lines.Select(l => l with { Id = Guid.Empty, Head = null }).OrderBy(l => l.ChargeId)];
}
