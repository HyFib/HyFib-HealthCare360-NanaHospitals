using System.Net;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.DoctorFees;
using HyFib.HealthCare360.Modules.Billing.Features.Payments;
using HyFib.HealthCare360.Modules.Billing.Features.Shifts;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A doctor's share follows what their service finally comes to (DFA-02): a credit note on it takes the share down pro
/// rata by a dated entry against the accrual. Where fees are earned on payment, a bill settled by a credit note or a
/// write-off accrues them too, on what was collected: the credit note's part taken off, and the write-off's (a bad debt,
/// numbered apart from the GST credit notes), which was never collected.
/// </summary>
public sealed class DoctorFeeCreditTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_credit_note_on_a_doctors_service_takes_their_share_down_pro_rata()
    {
        var (admin, billing, accountant) = await StaffAsync();
        var today = server.Today;
        var doctor = await DoctorFeeStatementTests.DoctorAsync(admin);
        var surgery = await DoctorFeeStatementTests.ServiceAsync(server, admin, "Hernia repair", 10_000m);
        await DoctorFeeStatementTests.RuleAsync(server, accountant, doctor.Id, surgery.Id, null, ShareMethod.Percentage, 50m, today);

        // Billed at ₹10,000: half is the surgeon's, ₹5,000.
        var bill = await new DoctorFeeStatementTests(server).BillAsync(billing, (surgery, 1m, doctor.Id));
        (await StatementAsync(accountant, doctor.Id)).Unpaid.ShouldBe(5_000m);

        // ₹4,000 of it was charged at the wrong rate and is credited: the surgeon's share is of the ₹6,000 left, ₹3,000.
        await CreditAsync(billing, accountant, bill, new IssueCreditNoteRequest(
            CreditNoteKind.CreditNote, 4_000m, "Charged at the wrong rate", [new(bill.Lines.Single().Id, 4_000m)]));

        var statement = await StatementAsync(accountant, doctor.Id);
        (statement.Accrued, statement.Reversed, statement.Unpaid).ShouldBe((5_000m, 2_000m, 3_000m));
        var credited = statement.Accruals.Single(a => a.IsReversal);
        (credited.Description, credited.BasisAmount, credited.ShareAmount, credited.AccruedOn).ShouldBe(("Credited: Hernia repair", -4_000m, -2_000m, today));
    }

    [Fact]
    public async Task Where_fees_are_earned_on_payment_a_bill_settled_by_a_credit_note_or_a_write_off_accrues_them()
    {
        var (admin, billing, accountant) = await StaffAsync();
        var today = server.Today;
        var doctor = await DoctorFeeStatementTests.DoctorAsync(admin);
        var surgery = await DoctorFeeStatementTests.ServiceAsync(server, admin, "Cataract surgery", 10_000m);
        await DoctorFeeStatementTests.RuleAsync(server, accountant, doctor.Id, surgery.Id, null, ShareMethod.Percentage, 50m, today);
        await using var onPayment = await AccrueOnPaymentAsync();
        var statements = new DoctorFeeStatementTests(server);
        await OpenShiftAsync(billing);

        // ₹6,000 paid, the rest credited as charged in error: settled, the share of the ₹6,000 it came to is earned.
        var credited = await statements.BillAsync(billing, (surgery, 1m, doctor.Id));
        await PayAsync(billing, credited, 6_000m);
        (await StatementAsync(accountant, doctor.Id)).Accruals.ShouldBeEmpty();
        await CreditAsync(billing, accountant, credited, new IssueCreditNoteRequest(
            CreditNoteKind.CreditNote, 4_000m, "Second eye not operated", [new(credited.Lines.Single().Id, 4_000m)]));
        (await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{credited.Id}")).Status.ShouldBe(BillStatus.Paid);
        (await StatementAsync(accountant, doctor.Id)).Accruals.Select(a => (a.BillNumber, a.BasisAmount, a.ShareAmount))
            .ShouldBe([(credited.BillNumber!, 6_000m, 3_000m)]);

        // ₹9,000 paid and ₹1,000 written off as bad debt: settled, the share of the ₹9,000 collected is earned. The write-off is
        // numbered apart from the GST credit notes.
        var writtenOff = await statements.BillAsync(billing, (surgery, 1m, doctor.Id));
        await PayAsync(billing, writtenOff, 9_000m);
        await CreditAsync(billing, accountant, writtenOff, new IssueCreditNoteRequest(CreditNoteKind.WriteOff, 1_000m, "Patient cannot pay the rest"));
        var settled = await billing.GetAsync<BillDetail>($"/api/v1/billing/bills/{writtenOff.Id}");
        settled.Status.ShouldBe(BillStatus.Paid);
        var number = settled.CreditNotes.ShouldHaveSingleItem().Number;
        number.ShouldContain("WO");
        number.ShouldNotContain("CN");
        (await StatementAsync(accountant, doctor.Id)).Accruals.Where(a => a.BillNumber == writtenOff.BillNumber).Select(a => (a.BasisAmount, a.ShareAmount))
            .ShouldBe([(9_000m, 4_500m)]);
    }

    private async Task<(ApiClient Admin, ApiClient Billing, ApiClient Accountant)> StaffAsync() =>
        (await server.SignInAsync(Users.HospitalAdmin), await server.SignInAsync(Users.Billing), await server.SignInAsync(Users.Accountant));

    /// <summary>The billing desk asks for the credit note or write-off; the accountant approves it.</summary>
    private static async Task CreditAsync(ApiClient billing, ApiClient accountant, BillDetail bill, IssueCreditNoteRequest request)
    {
        using var response = await billing.SendRawAsync(HttpMethod.Post, $"/api/v1/billing/bills/{bill.Id}/credit-notes", request);
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        var asked = await ApiClient.ReadAsync<ApprovalRequestDto>(response, HttpMethod.Post, $"/api/v1/billing/bills/{bill.Id}/credit-notes");
        await MakerChecker.ApproveAsync(accountant, asked, "Checked against the case sheet");
    }

    private static async Task PayAsync(ApiClient billing, BillDetail bill, decimal amount) =>
        await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new CollectPaymentRequest(
            bill.Id, [new PaymentLineInput(PaymentMode.Upi, amount, "UTR" + Digits(9), null, null, null, null, null)], null));

    private async Task<DoctorStatement> StatementAsync(ApiClient accountant, Guid doctorId) =>
        await accountant.GetAsync<DoctorStatement>(DoctorFeeStatementTests.StatementPath(doctorId, server.Today, server.Today));

    /// <summary>Every facility earns doctors' fees on payment for the rest of the test, then as before: the server is shared.</summary>
    private async Task<IAsyncDisposable> AccrueOnPaymentAsync()
    {
        var before = new Dictionary<Guid, string?>();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            foreach (var facility in await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Facility>().Select(f => f.Id).ToListAsync(Ct))
            {
                before[facility] = await settings.GetAsync<string?>(DoctorFeeService.TriggerSetting, facility, Ct);
                await settings.SetAsync<string?>(DoctorFeeService.TriggerSetting, "paid", facility, cancellationToken: Ct);
            }
        }

        return new Restore(async () =>
        {
            await using var scope = server.Services.CreateAsyncScope();
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            foreach (var (facility, value) in before)
            {
                if (value is null)
                {
                    await settings.RemoveAsync(DoctorFeeService.TriggerSetting, facility, CancellationToken.None);
                }
                else
                {
                    await settings.SetAsync(DoctorFeeService.TriggerSetting, value, facility, cancellationToken: CancellationToken.None);
                }
            }
        });
    }

    private static async Task OpenShiftAsync(ApiClient billing)
    {
        using var current = await billing.SendRawAsync(HttpMethod.Get, "/api/v1/billing/shifts/current");
        if (current.StatusCode == HttpStatusCode.NoContent)
        {
            await billing.PostAsync<ShiftDto>("/api/v1/billing/shifts/open", new OpenShiftRequest("OP counter 1", OpeningFloat: 0m));
        }
    }

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private sealed class Restore(Func<Task> restore) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await restore();
    }
}
