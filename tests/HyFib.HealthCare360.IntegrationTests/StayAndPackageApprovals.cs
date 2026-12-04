using System.Net;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.SharedKernel;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A stay's payer and plan, and the package a stay or an out-patient bill is billed at, as a test's steps make them: the
/// billing desk asks, and the accountant (who may approve discounts) approves what waits for a second person. A stay moved to
/// another kind of payer, or to a plan other than its payer's, waits (<see cref="StayPlanApprovals"/>); so does any package
/// chosen (<see cref="PackageChoiceApprovals"/>); taking a package off is made at once.
/// </summary>
internal static class StayAndPackageApprovals
{
    private const string Accounts = "/api/v1/billing/ip-accounts";

    /// <summary>The stay's payer, plan and estimate as asked, the accountant approving them when they wait: the account then.</summary>
    public static async Task<IpAccountDetail> UpdateStayAsync(this HospitalServer server, ApiClient billing, Guid accountId, UpdateIpAccountRequest request)
    {
        using var response = await billing.SendRawAsync(HttpMethod.Put, $"{Accounts}/{accountId}", request);
        if (response.StatusCode == HttpStatusCode.Accepted)
        {
            var asked = await ApiClient.ReadAsync<ApprovalRequestDto>(response, HttpMethod.Put, $"{Accounts}/{accountId}");
            asked.Kind.ShouldBe(StayPlanApprovals.Kind);
            await server.ApproveAsAccountantAsync(asked.Id);
        }
        else
        {
            response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        }

        return await billing.GetAsync<IpAccountDetail>($"{Accounts}/{accountId}");
    }

    /// <summary>
    /// The stay billed at the package (or none): the desk asks, and the accountant approves a package chosen, which the stay's
    /// requests waiting for approval name. The account then.
    /// </summary>
    public static async Task<IpAccountDetail> AssignStayPackageAsync(this HospitalServer server, ApiClient billing, Guid accountId, Guid? packageId)
    {
        var account = await billing.GetAsync<IpAccountDetail>($"{Accounts}/{accountId}");
        var path = $"{Accounts}/{accountId}/package";
        using var response = await billing.SendRawAsync(HttpMethod.Put, path, new AssignPackageRequest(packageId, account.Version, packageId is null ? null : "Fixed-price package agreed with the family"));
        if (packageId is not null && account.PackageId != packageId)
        {
            // A package chosen is asked for (202, with the request), and the account names it waiting.
            response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
            var asked = await ApiClient.ReadAsync<ApprovalRequestDto>(response, HttpMethod.Put, path);
            asked.Kind.ShouldBe(PackageChoiceApprovals.StayKind);
            (await billing.GetAsync<IpAccountDetail>($"{Accounts}/{accountId}")).PendingPackage.ShouldNotBeNull().ApprovalId.ShouldBe(asked.Id);
            await server.ApproveAsAccountantAsync(asked.Id);
        }
        else
        {
            response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        }

        var assigned = await billing.GetAsync<IpAccountDetail>($"{Accounts}/{accountId}");
        assigned.PackageId.ShouldBe(packageId);
        return assigned;
    }

    /// <summary>The package waiting for approval for the stay, as the desk that asked sees it.</summary>
    public static async Task<ApprovalRequestDto> WaitingStayPackageAsync(this HospitalServer server, ApiClient billing, Guid accountId)
    {
        ArgumentNullException.ThrowIfNull(server);
        var waiting = await billing.GetAsync<PagedResult<ApprovalRequestDto>>(
            $"/api/v1/approvals?view=Subject&status=Pending&subjectType=IpAccount&subjectId={accountId}&pageSize=50");
        return waiting.Items.Where(r => r.Kind == PackageChoiceApprovals.StayKind).ShouldHaveSingleItem();
    }

    /// <summary>
    /// The OP draft billed at the package (or none): taken off at once, or asked for (202) and approved by the accountant.
    /// The bill then.
    /// </summary>
    public static async Task<BillDetail> SetBillPackageAsync(this HospitalServer server, ApiClient billing, BillDetail draft, Guid? packageId)
    {
        var path = $"/api/v1/billing/bills/{draft.Id}/package";
        using (var response = await billing.SendRawAsync(HttpMethod.Put, path, new SetBillPackageRequest(packageId, draft.Version, packageId is null ? null : "Fixed-price package agreed with the patient")))
        {
            if (response.StatusCode == HttpStatusCode.Accepted)
            {
                var asked = await ApiClient.ReadAsync<ApprovalRequestDto>(response, HttpMethod.Put, path);
                asked.Kind.ShouldBe(PackageChoiceApprovals.BillKind);
                await server.ApproveAsAccountantAsync(asked.Id);
            }
            else
            {
                response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            }
        }

        return await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}");
    }

    /// <summary>The accountant, who may approve discounts and asked for none of these, approves the request.</summary>
    public static async Task<ApprovalRequestDto> ApproveAsAccountantAsync(this HospitalServer server, Guid approvalId)
    {
        var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
        var request = await accountant.GetAsync<ApprovalRequestDto>($"/api/v1/approvals/{approvalId}");
        request.CanDecide.ShouldBeTrue();
        var approved = await accountant.PostAsync<ApprovalRequestDto>($"/api/v1/approvals/{approvalId}/approve", new ApproveRequest("Agreed.", request.Version));
        approved.Status.ShouldBe(ApprovalStatus.Approved, approved.Outcome);
        return approved;
    }
}
