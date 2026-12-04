using System.Net;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Features.Packages;
using HyFib.HealthCare360.Modules.Inpatient.Features.Discharge;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A stay billed at a package owes the package, not the package and the services it absorbs. Management's approval to
/// discharge it with dues is given, checked and cleared against that one amount, so drafting the final bill when the
/// discharge begins (which bills the package line) leaves the approval standing. And interim bills do not mix with a package
/// that waits: none is drafted or finalized while one waits, and a package is not chosen for a stay that a finalized interim
/// bill has billed already (the package would bill the same services again on the final bill).
/// </summary>
public sealed class StayPackageBillingTests(HospitalServer server)
{
    private const string Accounts = "/api/v1/billing/ip-accounts";
    private const string Bills = "/api/v1/billing/bills";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_package_stay_approved_while_open_keeps_its_approval_once_the_discharge_begins()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
        var nurse = await server.SignInAsync(HospitalServer.Users.Nurse);
        var surgery = await BillingStay.ServiceAsync(server, "Hernia repair (package dues test)", 30_000m);
        var package = await PackageAsync("Hernia repair package (dues test)", 22_000m, surgery.Id);
        await using var stay = await BillingStay.AdmitAsync(server);
        await stay.ChargeAsync(billing, surgery.Id);
        var account = await server.AssignStayPackageAsync(billing, (await stay.AccountAsync(billing)).Id, package.Id);

        // While the stay is open, management lets the patient go with the dues: the package's ₹22,000, not the surgery's ₹30,000
        // as well.
        using (var approved = await accountant.SendRawAsync(HttpMethod.Post, $"{Accounts}/{account.Id}/discharge-approval",
                   new ApproveDischargeWithDuesRequest("Family pays at the follow-up visit", account.Version)))
        {
            approved.StatusCode.ShouldBe(HttpStatusCode.NoContent, await approved.Content.ReadAsStringAsync(Ct));
        }

        var before = await billing.GetAsync<ClearanceDto>($"{Accounts}/{account.Id}/clearance");
        (before.Cleared, before.Outstanding).ShouldBe((true, 22_000m));
        (await billing.GetAsync<IpAccountDetail>($"{Accounts}/{account.Id}")).DischargeApprovedDues.ShouldBe(22_000m);

        // The discharge begins, and the final bill is drafted with the package line: the stay still owes the package once.
        await nurse.PostAsync<DischargeResult>($"/api/v1/inpatient/admissions/{stay.AdmissionId}/discharge/initiate", new InitiateDischargeRequest(null, null));
        await DischargeApprovalRechecks.SettledAsync(server, account.Id);
        var after = await billing.GetAsync<ClearanceDto>($"{Accounts}/{account.Id}/clearance");
        var charges = await billing.GetAsync<PagedResult<ChargeDto>>($"/api/v1/billing/charges?admissionId={stay.AdmissionId}&pageSize=50");
        (after.Cleared, after.DischargeWithDuesApproved, after.Outstanding).ShouldBe((true, true, 22_000m),
            string.Join("; ", charges.Items.Select(c => $"{c.Description} {c.NetAmount}")));
    }

    [Fact]
    public async Task No_interim_bill_is_drafted_or_finalized_while_a_package_waits_nor_a_package_chosen_after_one()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var surgery = await BillingStay.ServiceAsync(server, "Appendicectomy (interim package test)", 25_000m);
        var package = await PackageAsync("Appendicectomy package (interim test)", 18_000m, surgery.Id);
        await using var stay = await BillingStay.AdmitAsync(server);
        await stay.ChargeAsync(billing, surgery.Id);
        var account = await stay.AccountAsync(billing);

        // An interim bill drafted, then a package asked for: the draft is not finalized while the package waits, and no other
        // interim bill is drafted.
        var interim = await billing.PostAsync<BillDetail>($"{Accounts}/{account.Id}/interim-bills", new CreateInterimBillRequest(null));
        account = await stay.AccountAsync(billing);
        ApprovalRequestDto asked;
        using (var answer = await billing.SendRawAsync(HttpMethod.Put, $"{Accounts}/{account.Id}/package",
                   new AssignPackageRequest(package.Id, account.Version, "Fixed-price appendicectomy agreed at admission")))
        {
            answer.StatusCode.ShouldBe(HttpStatusCode.Accepted, await answer.Content.ReadAsStringAsync(Ct));
            asked = await ApiClient.ReadAsync<ApprovalRequestDto>(answer, HttpMethod.Put, $"{Accounts}/{account.Id}/package");
        }

        asked.Reason.ShouldBe("Fixed-price appendicectomy agreed at admission");
        (await RefusalAsync(billing, HttpMethod.Post, $"{Bills}/{interim.Id}/finalize", new BillVersionRequest(interim.Version))).ShouldBe("billing.package_pending");
        (await RefusalAsync(billing, HttpMethod.Post, $"{Accounts}/{account.Id}/interim-bills", new CreateInterimBillRequest(null))).ShouldBe("billing.package_pending");

        // The package is refused, and the interim bill finalized: a package is no longer chosen for the stay.
        var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
        var request = await accountant.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{asked.Id}");
        await accountant.PostAsync($"/api/v1/approvals/{asked.Id}/reject", new RejectApprovalRequest("Billed item by item.", request.Version));
        var current = await billing.GetAsync<BillDetail>($"{Bills}/{interim.Id}");
        await billing.PostAsync<BillDetail>($"{Bills}/{interim.Id}/finalize", new BillVersionRequest(current.Version));
        account = await stay.AccountAsync(billing);
        (await RefusalAsync(billing, HttpMethod.Put, $"{Accounts}/{account.Id}/package", new AssignPackageRequest(package.Id, account.Version)))
            .ShouldBe("billing.interim_billed");
    }

    /// <summary>A refusal's code.</summary>
    private static async Task<string> RefusalAsync(ApiClient api, HttpMethod method, string path, object body)
    {
        using var response = await api.SendRawAsync(method, path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, text);
        return System.Text.Json.JsonDocument.Parse(text).RootElement.GetProperty("code").GetString()!;
    }

    /// <summary>A package in use (its terms approved by the other administrator) for stays, that covers the service in full.</summary>
    private async Task<PackageDetail> PackageAsync(string name, decimal price, Guid coveredService)
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var item = await BillingStay.ServiceAsync(server, name, price, ServiceCategory.Package);
        return await server.SavePackageAsync(admin, new SavePackageRequest(
            "PKG-" + BillingStay.Letters(8).ToUpperInvariant(), name, item.Id, price, null, null, PackageUse.InPatient, null, true,
            [
                new PackageInclusionInput(coveredService, null, null, null, "The procedure"),
                new PackageInclusionInput(null, ServiceCategory.BedCharge, null, null, "The stay's beds"),
                new PackageInclusionInput(null, ServiceCategory.Nursing, null, null, "Nursing"),
                new PackageInclusionInput(null, ServiceCategory.DoctorVisit, null, null, "Doctor's visits"),
            ], null));
    }
}
