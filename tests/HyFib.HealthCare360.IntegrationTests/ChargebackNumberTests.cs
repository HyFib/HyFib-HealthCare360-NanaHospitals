using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Modules.Billing;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Gateway;
using HyFib.HealthCare360.Modules.Billing.Features.Payments;
using HyFib.HealthCare360.Modules.Billing.Features.Shifts;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Integrations;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A chargeback case takes its number in the transaction that saves it, however it is opened: from the bank's notice, from
/// the acquirer's settlement report, or from the payment gateway's settlement. A case that cannot be saved gives its number
/// back, and the chargeback register has no gap.
/// </summary>
public sealed class ChargebackNumberTests(HospitalServer server)
{
    private const string SimulatorSecret = "integration-test-simulator-key";

    private static readonly TimeSpan India = TimeSpan.FromMinutes(330);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_case_from_a_notice_that_cannot_be_saved_leaves_no_gap_in_the_register()
    {
        var accounts = await server.SignInAsync(Users.HospitalAdmin);
        var billing = await server.SignInAsync(Users.Billing);
        var receipt = await CardReceiptAsync(accounts, billing, 500m, rrn: null);
        var payment = receipt.Payments.ShouldHaveSingleItem();
        var held = await HoldNextNumberAsync(receipt.Id);

        // The bank's notice of a chargeback on the card payment: its case takes that number, and cannot be saved.
        using (var response = await accounts.SendRawAsync(HttpMethod.Post, "/api/v1/billing/disputes",
                   new OpenPaymentDisputeRequest(receipt.ReceiptNumber, payment.Id, 500m, "4853", "Services not received", null)))
        {
            response.IsSuccessStatusCode.ShouldBeFalse(await response.Content.ReadAsStringAsync(Ct));
        }

        // The number went back with the case: the next case takes it (freed here, so the register is left as it was).
        (await CounterAsync(held.FacilityId)).ShouldBe(held.Counter);
        await FreeAsync(held.Number);
    }

    [Fact]
    public async Task A_settlement_report_whose_chargeback_case_cannot_be_saved_gives_its_number_back()
    {
        var accounts = await server.SignInAsync(Users.HospitalAdmin);
        var billing = await server.SignInAsync(Users.Billing);
        var accountant = await server.SignInAsync(Users.Accountant);
        var rrn = Digits(12);
        var receipt = await CardReceiptAsync(accounts, billing, 500m, rrn);
        var held = await HoldNextNumberAsync(receipt.Id);

        // The acquirer's report brings the sale and its chargeback. The case takes the held number and clashes, so the
        // report is not saved, and the number goes back with it.
        var report = Report(rrn, 500m);
        var refused = await ImportAsync(accountant, report);
        refused.Status.ShouldBe(HttpStatusCode.Conflict, refused.Body);
        (await CounterAsync(held.FacilityId)).ShouldBe(held.Counter);

        // Imported again once the number is free, the report's case takes it: the register has no gap.
        await FreeAsync(held.Number);
        var imported = await ImportAsync(accountant, report);
        imported.Status.ShouldBe(HttpStatusCode.Created, imported.Body);
        (await CasesOfAsync(receipt.Id)).Single(d => d.Source == PaymentDisputeSource.Terminal).Number.ShouldBe(held.Number);
    }

    [Fact]
    public async Task A_gateway_settlement_whose_chargeback_case_cannot_be_saved_gives_its_numbers_back()
    {
        await using var gateway = await PaymentsToSimulatorAsync();
        var order = await PaidOrderAsync();
        var receiptId = order.ReceiptId.ShouldNotBeNull();
        var held = await HoldNextNumberAsync(receiptId);
        var settlement = Settlement(order.FacilityId, Adjusted("adj_Cb" + Letters(12), -order.Amount, order.GatewayPaymentId.ShouldNotBeNull()));

        // A settlement takes the payment's money back. Each try at saving its case takes the held number and clashes, and
        // gives the number back with the rest of what it staged.
        await RaiseAsync(settlement, stored: false);
        (await CasesOfAsync(receiptId)).ShouldNotContain(d => d.Source == PaymentDisputeSource.Gateway);
        (await CounterAsync(held.FacilityId)).ShouldBe(held.Counter);

        // Read again once the number is free, as the next fetch reads it, the settlement's case takes it: the register has
        // no gap.
        await FreeAsync(held.Number);
        await RaiseAsync(settlement, stored: true);
        (await CasesOfAsync(receiptId)).Single(d => d.Source == PaymentDisputeSource.Gateway).Number.ShouldBe(held.Number);
    }

    /// <summary>
    /// Takes the chargeback register's next number for a closed case of the receipt's payment, and puts the register back a
    /// number, as if another server had saved a case under it a moment ago: the next case numbered cannot be saved. Returns
    /// the number and where the register stands.
    /// </summary>
    private async Task<(Guid FacilityId, string Number, long Counter)> HoldNextNumberAsync(Guid receiptId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var receipt = await db.Set<Receipt>().IgnoreQueryFilters().AsNoTracking().Include(r => r.Payments).SingleAsync(r => r.Id == receiptId, Ct);
        var payment = receipt.Payments.First();
        // The register's next number no case holds (one a run before this test may have left held is passed over).
        string held;
        do
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            held = await scope.ServiceProvider.GetRequiredService<INumberSeries>().NextAsync(BillingNumberSeries.PaymentDispute, receipt.FacilityId, Ct);
            await transaction.CommitAsync(Ct);
        }
        while (await db.Set<PaymentDispute>().IgnoreQueryFilters().AnyAsync(d => d.Number == held, Ct));

        await db.Database.ExecuteSqlAsync(
            $"UPDATE platform.number_series SET current_value = current_value - 1 WHERE key = {BillingNumberSeries.PaymentDispute.Key} AND facility_id = {receipt.FacilityId}", Ct);
        db.Add(new PaymentDispute
        {
            FacilityId = receipt.FacilityId,
            Number = held,
            Source = PaymentDisputeSource.Notice,
            Status = PaymentDisputeStatus.Won,
            ReceiptId = receipt.Id,
            ReceiptPaymentId = payment.Id,
            ReceiptNumber = receipt.ReceiptNumber,
            BillId = receipt.BillId,
            PatientId = receipt.PatientId,
            Mode = payment.Mode,
            Amount = 1m,
            OpenedAt = DateTimeOffset.UtcNow,
            ClosedAt = DateTimeOffset.UtcNow,
            Outcome = "Held by the test",
        });
        await db.SaveChangesAsync(Ct);
        return (receipt.FacilityId, held, await CounterAsync(receipt.FacilityId));
    }

    /// <summary>Frees the held number: the closed case that held it takes another.</summary>
    private async Task FreeAsync(string number)
    {
        await using var scope = server.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PaymentDispute>().IgnoreQueryFilters()
            .Where(d => d.Number == number)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.Number, "IT" + Digits(10)), Ct)).ShouldBe(1);
    }

    private async Task<long> CounterAsync(Guid facilityId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Database.SqlQuery<long>(
                $"""SELECT current_value AS "Value" FROM platform.number_series WHERE key = {BillingNumberSeries.PaymentDispute.Key} AND facility_id = {facilityId}""")
            .SingleAsync(Ct);
    }

    /// <summary>The chargeback cases on the payments of a receipt.</summary>
    private async Task<List<PaymentDispute>> CasesOfAsync(Guid receiptId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<PaymentDispute>().IgnoreQueryFilters().AsNoTracking()
            .Where(d => d.ReceiptId == receiptId)
            .ToListAsync(Ct);
    }

    /// <summary>A new patient's bill of <paramref name="amount"/>, finalized.</summary>
    private async Task<BillDetail> FinalizedBillAsync(ApiClient admin, ApiClient billing, decimal amount)
    {
        var service = await server.CreateServiceAsync(admin, new SaveServiceItemRequest(
            $"SV-{Letters(8)}", "Counselling session", null, ServiceCategory.Miscellaneous, null, amount, 0m, null, true, false, null, true, null));
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var patient = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Ms.", FirstName: TestPatients.FirstName("Divya"), MiddleName: null, LastName: "Chargeback" + Letters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1988, 1, 1).AddDays(Random.Shared.Next(365 * 20)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null,
            BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null, AbhaNumber: null,
            AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false));
        var draft = await billing.PostAsync<BillDetail>("/api/v1/billing/bills", new CreateBillRequest(null, patient.Id, null));
        draft = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/lines", new AddBillLineRequest(service.Id, 1m, null, null, null, null, draft.Version));
        return await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
    }

    /// <summary>
    /// A new patient's bill of <paramref name="amount"/>, paid by card at the billing desk, the terminal's slip naming
    /// <paramref name="rrn"/>: the receipt.
    /// </summary>
    private async Task<ReceiptDto> CardReceiptAsync(ApiClient admin, ApiClient billing, decimal amount, string? rrn)
    {
        var bill = await FinalizedBillAsync(admin, billing, amount);
        using (var current = await billing.SendRawAsync(HttpMethod.Get, "/api/v1/billing/shifts/current"))
        {
            if (current.StatusCode == HttpStatusCode.NoContent)
            {
                await billing.PostAsync<ShiftDto>("/api/v1/billing/shifts/open", new OpenShiftRequest("OP counter 1", OpeningFloat: 0m));
            }
        }

        return await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new CollectPaymentRequest(
            bill.Id, [new PaymentLineInput(PaymentMode.Card, amount, rrn, "4242", "Visa", null, null, null)], null));
    }

    /// <summary>The acquirer's settlement report of today: the sale under <paramref name="rrn"/>, and its chargeback.</summary>
    private static string Report(string rrn, decimal amount)
    {
        var now = DateTimeOffset.UtcNow.ToOffset(India);
        var day = now.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        var at = now.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture);
        var utr = "AXISN" + Digits(11);
        var money = amount.ToString("0.00", CultureInfo.InvariantCulture);
        return new StringBuilder("Settlement Date,UTR No,TID,Txn Date,Txn Type,Card Type,Card No,Approval Code,RRN,Txn Amount,MDR Amount,GST,Net Amount\n")
            .AppendLine(CultureInfo.InvariantCulture, $"{day},{utr},72001234,{at},SALE,VISA DEBIT,4718XXXXXXXX1111,A{Digits(5)},{rrn},{money},0.00,0.00,{money}")
            .AppendLine(CultureInfo.InvariantCulture, $"{day},{utr},72001234,{at},CHARGEBACK,VISA DEBIT,4718XXXXXXXX1111,,{rrn},{money},0.00,0.00,{money}")
            .ToString();
    }

    private static async Task<(HttpStatusCode Status, string Body)> ImportAsync(ApiClient client, string report)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(report));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(file, "file", "settlement.csv");
        form.Add(new StringContent("HDFC Bank"), "acquirer");
        using var response = await client.Http.PostAsync("/api/v1/billing/pos/settlements/imports", form, Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>A new patient's bill paid in full online, through the training gateway: its order.</summary>
    private async Task<GatewayOrder> PaidOrderAsync()
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var billing = await server.SignInAsync(Users.Billing);
        var bill = await FinalizedBillAsync(admin, billing, 700m);
        var link = await billing.PostAsync<GatewayOrderDto>("/api/v1/billing/payment-links", new CreatePaymentLinkRequest(bill.Id, null, null, false, false));
        (await billing.PostAsync<GatewayOrderDto>($"/api/v1/billing/payment-links/{link.Id}/refresh")).Status.ShouldBe(GatewayOrderStatus.Paid);
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<GatewayOrder>().IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(o => o.Id == link.Id, Ct);
    }

    /// <summary>
    /// Stores the settlement with its lines matched and raises its exceptions, as a fetch does; or, once
    /// <paramref name="stored"/>, reads the stored settlement again and raises them again, as the next fetch does.
    /// </summary>
    private async Task RaiseAsync(GatewaySettlement settlement, bool stored)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var settlements = scope.ServiceProvider.GetRequiredService<GatewaySettlementService>();
        if (stored)
        {
            var saved = await db.Set<GatewaySettlement>().IgnoreQueryFilters().Include(s => s.Lines).SingleAsync(s => s.Id == settlement.Id, Ct);
            await settlements.RaiseExceptionsAsync([saved], new HashSet<Guid> { saved.Id }, Ct);
            return;
        }

        await settlements.MatchAsync(settlement.Lines, Ct);
        db.Add(settlement);
        await db.SaveChangesAsync(Ct);
        await settlements.RaiseExceptionsAsync([settlement], null, Ct);
    }

    /// <summary>A processed settlement of yesterday, as the training gateway reports it, held by <paramref name="facilityId"/>.</summary>
    private static GatewaySettlement Settlement(Guid facilityId, params PaymentSettlementItem[] items)
    {
        var settledAt = DateTimeOffset.UtcNow.AddDays(-1);
        var amount = items.Sum(i => i.Credit - i.Debit);
        return GatewaySettlement.From(
            facilityId, "simulator",
            new PaymentSettlement("setl_It" + Letters(14), "UTR" + Letters(8).ToUpperInvariant(), PaymentSettlementStatus.Processed, amount, 0m, 0m, settledAt, items),
            DateOnly.FromDateTime(settledAt.ToOffset(India).DateTime), DateTimeOffset.UtcNow);
    }

    /// <summary>The gateway took money back on a payment (negative), or gave it back (positive), in a settlement.</summary>
    private static PaymentSettlementItem Adjusted(string adjustmentId, decimal gross, string paymentId) =>
        new(adjustmentId, PaymentTransactionType.Adjustment, paymentId, null, Math.Abs(gross), 0m, 0m, Math.Max(gross, 0m), Math.Max(-gross, 0m), null,
            DateTimeOffset.UtcNow.AddDays(-1));

    /// <summary>
    /// Online payments go to the training gateway, settled at once and signed with a known key, for the rest of the test;
    /// then the settings are put back, because the server is shared by every test of the run.
    /// </summary>
    private async Task<IAsyncDisposable> PaymentsToSimulatorAsync()
    {
        const string key = "integrations.payment";
        const string secretKey = "integrations.payment.secret";
        var admin = await server.SignInAsync(Users.Admin);
        var before = (await admin.GetAsync<List<SettingDto>>($"/api/v1/admin/settings?prefix={key}"))
            .FirstOrDefault(s => s.Key == key && s.FacilityId is null)?.Value;
        await server.SaveSettingAsync(admin, key, new SaveSettingRequest(
            new JsonObject { ["enabled"] = true, ["provider"] = "simulator", ["simulatorSettlementDays"] = 0 }, null, false, null));
        await server.SaveSettingAsync(admin, secretKey, new SaveSettingRequest(
            new JsonObject { ["simulatorSecret"] = SimulatorSecret }, null, true, null));
        return new Restore(async () =>
        {
            await server.SaveSettingAsync(admin, key, new SaveSettingRequest(before?.DeepClone() ?? new JsonObject { ["enabled"] = false }, null, false, null));
            await server.SaveSettingAsync(admin, secretKey, new SaveSettingRequest(new JsonObject(), null, true, null));
        });
    }

    private static string Letters(int count) => new(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))).ToArray());

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private sealed class Restore(Func<Task> restore) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await restore();
    }
}
