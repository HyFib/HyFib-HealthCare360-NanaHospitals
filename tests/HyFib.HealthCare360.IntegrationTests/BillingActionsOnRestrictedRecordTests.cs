using System.Net;
using HyFib.HealthCare360.Modules.Billing;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Gateway;
using HyFib.HealthCare360.Modules.Billing.Features.Payments;
using HyFib.HealthCare360.Modules.Billing.Features.Shifts;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Integrations;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Taking a restricted (VIP) patient's bill on a card/UPI terminal, changing who pays for their visit and reading how their
/// refund may be paid out open their record, as collecting at the counter, reading the visit's payer and opening the refund
/// do (EHR-07): they are refused to a user who may not open the record, and nothing of the patient's changes; a
/// break-the-glass grant, or the restricted-read permission, lets them through. Their siblings already checked; these three
/// did not when the check reached main (PatientAccessGuardTests, the baseline).
/// </summary>
public sealed class BillingActionsOnRestrictedRecordTests(HospitalServer server)
{
    private const string Sale = "pos-sale";
    private const string Payer = "visit-payer";
    private const string PayoutWays = "payout-ways";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Actions => [Sale, Payer, PayoutWays];

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Is_refused_to_a_user_who_may_not_open_the_record_until_the_glass_is_broken_and_allowed_to_one_who_may(string action)
    {
        // The training terminal takes a sale and waits a minute for the customer: started, nothing paid yet.
        await using var terminal = action == Sale ? await TrainingTerminal.UseAsync(server, approveAfterSeconds: 60) : null;

        // Refused, with nothing of the patient's changed; let through once the user breaks the glass.
        var record = await RestrictedRecordAsync(action);
        var user = await AtTheCounterAsync(action, await RestrictedRecordActors.WhoMayNotOpenAsync(server, "billing " + action, Permissions(action)));
        var before = await RestrictedRecordActors.FootprintAsync(server, record.PatientId);

        await RestrictedRecordActors.ShouldBeRefusedAsync(user, Method(action), Path(action, record), Body(action, record));
        (await RestrictedRecordActors.FootprintAsync(server, record.PatientId)).ShouldBe(before, $"a refused {action} changes nothing of the patient's");

        await RestrictedRecordActors.BreakGlassAsync(user, record.PatientId);
        await ShouldBeDoneAsync(user, action, record);

        // One who may open restricted records (patients.restricted.read) is let through at once.
        var another = await RestrictedRecordAsync(action);
        var mayOpen = await AtTheCounterAsync(action, await RestrictedRecordActors.WhoMayOpenAsync(server, "billing " + action, Permissions(action)));
        await ShouldBeDoneAsync(mayOpen, action, another);
    }

    /// <summary>The endpoint's permission; a terminal sale is taken in the cashier's open shift, so that user may open one.</summary>
    private static string[] Permissions(string action) => action switch
    {
        Sale => [BillingPermissions.PaymentsCollect, BillingPermissions.Shifts],
        Payer => [BillingPermissions.OpCreate],
        PayoutWays => [BillingPermissions.PaymentsCollect],
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static HttpMethod Method(string action) => action == PayoutWays ? HttpMethod.Get : HttpMethod.Post;

    private static string Path(string action, Record record) => action switch
    {
        Sale => "/api/v1/billing/pos/sales",
        Payer => $"/api/v1/billing/visits/{record.Id}/payer",
        PayoutWays => $"/api/v1/billing/refunds/{record.Id}/payout-ways",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static object? Body(string action, Record record) => action switch
    {
        Sale => new StartPosSaleRequest(record.Id, null, record.Amount, "RR-" + record.Id.ToString("N")[..8], PaymentMode.Card),
        Payer => new ChangeVisitPayerRequest(PayerType.Charity, null, "Treated free by the hospital's trust", record.Version),
        PayoutWays => null,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    /// <summary>The user, with their cash counter shift open for a terminal sale.</summary>
    private static async Task<ApiClient> AtTheCounterAsync(string action, ApiClient user)
    {
        if (action == Sale)
        {
            await user.PostAsync<ShiftDto>("/api/v1/billing/shifts/open", new OpenShiftRequest("Restricted records", 0m));
        }

        return user;
    }

    /// <summary>Sends the request and asserts what it did: the sale started on the bill, the change asked for, the ways the money came in.</summary>
    private async Task ShouldBeDoneAsync(ApiClient user, string action, Record record)
    {
        var (method, path) = (Method(action), Path(action, record));
        using var response = await user.SendRawAsync(method, path, Body(action, record));
        switch (action)
        {
            case Sale:
                var sale = await ApiClient.ReadAsync<PosSaleDto>(response, method, path);
                sale.Status.ShouldBe(PosTransactionStatus.AwaitingCustomer);
                await using (var scope = server.Services.CreateAsyncScope())
                {
                    var started = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PosTransaction>().AsNoTracking().SingleAsync(s => s.Id == sale.Id, Ct);
                    started.BillId.ShouldBe(record.Id);
                    started.PatientId.ShouldBe(record.PatientId);
                }

                break;
            case Payer:
                var asked = await ApiClient.ReadAsync<ApprovalRequestDto>(response, method, path);
                response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
                (asked.Kind, asked.SubjectId, asked.Status).ShouldBe((VisitPayerChanges.Kind, record.Id, ApprovalStatus.Pending));
                break;
            case PayoutWays:
                var ways = await ApiClient.ReadAsync<RefundPayoutWays>(response, method, path);
                (ways.RefundId, ways.Amount, ways.Preferred).ShouldBe((record.Id, record.Amount, PaymentMode.Cash));
                ways.Ways.Single(w => w.Mode == PaymentMode.Cash).Left.ShouldBe(record.Amount);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
    }

    /// <summary>
    /// A new patient and what the action is on, made through the API before the record is made restricted (VIP): a finalized
    /// bill with its balance due; a self-paying health check; or a bill paid in cash and cancelled, its refund approved.
    /// </summary>
    private async Task<Record> RestrictedRecordAsync(string action)
    {
        var billing = await server.SignInAsync(Users.Billing);
        var record = action switch
        {
            Sale => await BillAsync(billing),
            Payer => await VisitAsync(billing),
            PayoutWays => await RefundAsync(billing),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
        };
        await RestrictedRecords.MakeVipAsync(server, record.PatientId);
        return record;
    }

    private async Task<Record> BillAsync(ApiClient billing)
    {
        var bill = await TrainingTerminal.FinalizedBillAsync(server, billing);
        return new Record(bill.PatientId, bill.Id, bill.DueAmount);
    }

    private async Task<Record> VisitAsync(ApiClient billing)
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var patient = await LabVerificationTests.RegisterPatientAsync(server);
        var visit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", new CreateVisitRequest(
            patient.Id, VisitType.HealthCheckup, null, null, null, PayerType.Self, null, ReferralSource.Self,
            null, null, false, null, null, TokenPriority.Normal, IssueToken: false, NotifyPatient: false));
        var view = await billing.GetAsync<VisitPayerView>($"/api/v1/billing/visits/{visit.Id}/payer");
        return new Record(patient.Id, visit.Id, Version: view.Version);
    }

    private async Task<Record> RefundAsync(ApiClient billing)
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var accountant = await server.SignInAsync(Users.Accountant);
        await TrainingTerminal.OpenCounterShiftAsync(billing);
        var bill = await TrainingTerminal.FinalizedBillAsync(server, billing);
        await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new CollectPaymentRequest(
            bill.Id, [new PaymentLineInput(PaymentMode.Cash, bill.DueAmount, null, null, null, null, null, null)], null));
        var paid = await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{bill.Id}");
        await admin.PostAsync<BillDetail>($"/api/v1/billing/bills/{bill.Id}/cancel", new CancelBillRequest("Billed in error", paid.Version));
        var refund = (await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{bill.Id}")).Refunds.ShouldHaveSingleItem();
        await accountant.PostAsync($"/api/v1/billing/refunds/{refund.Id}/approve", new ApproveRefundRequest(null));
        return new Record(bill.PatientId, refund.Id, bill.DueAmount);
    }

    /// <summary>The patient, and what the action is on: the bill (its balance), the visit (its version) or the refund (its amount).</summary>
    private sealed record Record(Guid PatientId, Guid Id, decimal Amount = 0m, uint Version = 0);
}
