using System.Net;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Gateway;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Money a gateway took from a wallet is cash under the Income-tax Act (s.269ST). A wallet payment whose receipt the cash
/// limit refused is not kept as a patient advance by the accountant either: it is to be refunded. One within the limit is
/// kept, and counts as cash from then on.
/// </summary>
public sealed class WalletAdvanceTests(HospitalServer server)
{
    private const string Exceptions = "/api/v1/billing/gateway/exceptions";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_wallet_payment_the_cash_limit_refused_is_not_kept_as_an_advance_and_one_within_it_is_kept_as_cash()
    {
        var accounts = await server.SignInAsync(Users.HospitalAdmin);
        var patientId = await PatientAsync();

        // ₹2,00,000 paid online from a wallet in one payment: its receipt was refused, and the exception waits.
        var (refused, refusedPayment) = await UnrecordedWalletPaymentAsync(patientId, 2_00_000m);
        using (var response = await accounts.SendRawAsync(HttpMethod.Post, $"{Exceptions}/{refused}/record-receipt"))
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, text);
            using var problem = JsonDocument.Parse(text);
            problem.RootElement.GetProperty("code").GetString().ShouldBe("payments.cash_limit");
            problem.RootElement.GetProperty("detail").GetString().ShouldBe(
                $"Online payment {refusedPayment} of ₹2,00,000.00 was made from a wallet, which the Income-tax Act counts as cash, and ₹2,00,000.00 or more may not "
                + "be taken in cash (s.269ST): in one payment, for one bill or admission, or from one patient in a day. It cannot be kept as an advance. "
                + "Refund it to the patient from the payment gateway's dashboard, and resolve this exception with a note.");
        }

        (await AdvanceOfAsync(refusedPayment)).ShouldBeNull();

        // ₹1,000 from a wallet is within the limit: kept as an advance, its receipt saying it came from a wallet.
        var (kept, keptPayment) = await UnrecordedWalletPaymentAsync(patientId, 1_000m);
        (await accounts.PostAsync<DiscrepancyActionResult>($"{Exceptions}/{kept}/record-receipt")).Message.ShouldStartWith("Kept as advance receipt");
        (await AdvanceOfAsync(keptPayment)).ShouldBe(BillingCashReceipts.GatewayWallet);
    }

    /// <summary>
    /// An order paid online from a wallet whose receipt was not recorded, with the exception the accountants act on: the
    /// exception's id and the gateway's payment id.
    /// </summary>
    private async Task<(Guid Exception, string PaymentId)> UnrecordedWalletPaymentAsync(Guid patientId, decimal amount)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var facility = await db.Set<Facility>().OrderBy(f => f.CreatedAt).FirstAsync(Ct);
        var now = DateTimeOffset.UtcNow.AddMinutes(-5);
        var paymentId = "pay_" + Letters(14);
        var order = new GatewayOrder
        {
            FacilityId = facility.Id,
            Provider = "simulator",
            Kind = GatewayOrderKind.PaymentLink,
            OrderId = "plink_" + Letters(14),
            MerchantReference = "IT" + Letters(12).ToUpperInvariant(),
            Amount = amount,
            Purpose = ReceiptPurpose.Advance,
            PatientId = patientId,
            Status = GatewayOrderStatus.Paid,
            GatewayPaymentId = paymentId,
            PaidAmount = amount,
            Method = BillingCashReceipts.GatewayWallet,
            PaidAt = now,
        };
        db.Add(order);
        await db.SaveChangesAsync(Ct);
        var exception = await scope.ServiceProvider.GetRequiredService<GatewayDiscrepancyService>().RaiseAsync(
            DiscrepancyKind.UnrecordedPayment, paymentId, facility.Id, "Paid from a wallet, but the receipt could not be recorded.",
            d =>
            {
                d.OrderId = order.OrderId;
                d.GatewayOrderRecordId = order.Id;
                d.GatewayAmount = amount;
                d.GatewayAt = now;
            },
            Ct);
        await db.SaveChangesAsync(Ct);
        return (exception.Id, paymentId);
    }

    /// <summary>The reference of the advance receipt's payment line for the gateway's payment; null when none was kept.</summary>
    private async Task<string?> AdvanceOfAsync(string paymentId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        return await (from p in db.Set<ReceiptPayment>()
                      join r in db.Set<Receipt>().IgnoreQueryFilters() on p.ReceiptId equals r.Id
                      where p.ExternalId == paymentId && r.Purpose == ReceiptPurpose.Advance
                      select p.Reference)
            .SingleOrDefaultAsync(Ct);
    }

    private async Task<Guid> PatientAsync()
    {
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        return (await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mr.", FirstName: TestPatients.FirstName("Imran"), MiddleName: null, LastName: "Wallet" + Letters(8), Gender: Gender.Male,
            DateOfBirth: new DateOnly(1972, 1, 1).AddDays(Random.Shared.Next(365 * 20)), AgeYears: null, AgeMonths: null,
            Phone: "9" + string.Concat(Enumerable.Range(0, 9).Select(_ => Random.Shared.Next(10))), AlternatePhone: null, Email: null, Address: null,
            BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null, AbhaNumber: null,
            AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false))).Id;
    }

    private static string Letters(int count) => new(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))).ToArray());
}
