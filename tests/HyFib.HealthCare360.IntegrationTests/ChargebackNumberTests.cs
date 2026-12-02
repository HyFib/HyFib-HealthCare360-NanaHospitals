using System.Net;
using HyFib.HealthCare360.Modules.Billing;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Gateway;
using HyFib.HealthCare360.Modules.Billing.Features.Payments;
using HyFib.HealthCare360.Modules.Billing.Features.Shifts;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A chargeback case takes its number in the transaction that saves it: a case that cannot be saved gives its number back,
/// and the chargeback register has no gap.
/// </summary>
public sealed class ChargebackNumberTests(HospitalServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_case_from_a_notice_that_cannot_be_saved_leaves_no_gap_in_the_register()
    {
        var accounts = await server.SignInAsync(Users.HospitalAdmin);
        var billing = await server.SignInAsync(Users.Billing);
        var receipt = await CardReceiptAsync(accounts, billing, 500m);
        var payment = receipt.Payments.ShouldHaveSingleItem();

        // The register's next number is held already, by a closed case of the receipt (as if saved by another server a
        // moment ago): a new case under it cannot be saved.
        long counter;
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            var facilityId = await db.Set<Receipt>().IgnoreQueryFilters().Where(r => r.Id == receipt.Id).Select(r => r.FacilityId).SingleAsync(Ct);
            string held;
            await using (var transaction = await db.Database.BeginTransactionAsync(Ct))
            {
                held = await scope.ServiceProvider.GetRequiredService<INumberSeries>().NextAsync(BillingNumberSeries.PaymentDispute, facilityId, Ct);
                await transaction.CommitAsync(Ct);
            }

            await db.Database.ExecuteSqlAsync(
                $"UPDATE platform.number_series SET current_value = current_value - 1 WHERE key = {BillingNumberSeries.PaymentDispute.Key} AND facility_id = {facilityId}", Ct);
            db.Add(new PaymentDispute
            {
                FacilityId = facilityId,
                Number = held,
                Source = PaymentDisputeSource.Notice,
                Status = PaymentDisputeStatus.Won,
                ReceiptId = receipt.Id,
                ReceiptPaymentId = payment.Id,
                ReceiptNumber = receipt.ReceiptNumber,
                BillId = receipt.BillId,
                PatientId = receipt.PatientId,
                Mode = PaymentMode.Card,
                Amount = 1m,
                OpenedAt = DateTimeOffset.UtcNow,
                ClosedAt = DateTimeOffset.UtcNow,
                Outcome = "Held by the test",
            });
            await db.SaveChangesAsync(Ct);
            counter = await CounterAsync(db, facilityId);
        }

        // The bank's notice of a chargeback on the card payment: its case takes that number, and cannot be saved.
        using (var response = await accounts.SendRawAsync(HttpMethod.Post, "/api/v1/billing/disputes",
                   new OpenPaymentDisputeRequest(receipt.ReceiptNumber, payment.Id, 500m, "4853", "Services not received", null)))
        {
            response.IsSuccessStatusCode.ShouldBeFalse(await response.Content.ReadAsStringAsync(Ct));
        }

        // The number went back with the case: the next case takes it.
        await using var check = server.Services.CreateAsyncScope();
        var checkDb = check.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var facility = await checkDb.Set<Receipt>().IgnoreQueryFilters().Where(r => r.Id == receipt.Id).Select(r => r.FacilityId).SingleAsync(Ct);
        (await CounterAsync(checkDb, facility)).ShouldBe(counter);
    }

    private static async Task<long> CounterAsync(HospitalDbContext db, Guid facilityId) =>
        await db.Database.SqlQuery<long>(
                $"""SELECT current_value AS "Value" FROM platform.number_series WHERE key = {BillingNumberSeries.PaymentDispute.Key} AND facility_id = {facilityId}""")
            .SingleAsync(Ct);

    /// <summary>A new patient's bill of <paramref name="amount"/>, paid by card at the billing desk: the receipt.</summary>
    private async Task<ReceiptDto> CardReceiptAsync(ApiClient admin, ApiClient billing, decimal amount)
    {
        var service = await server.CreateServiceAsync(admin, new SaveServiceItemRequest(
            $"SV-{Letters(8)}", "Counselling session", null, ServiceCategory.Miscellaneous, null, amount, 0m, null, true, false, null, true, null));
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var patient = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Ms.", FirstName: TestPatients.FirstName("Divya"), MiddleName: null, LastName: "Chargeback" + Letters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1988, 1, 1).AddDays(Random.Shared.Next(365 * 20)), AgeYears: null, AgeMonths: null,
            Phone: "9" + string.Concat(Enumerable.Range(0, 9).Select(_ => Random.Shared.Next(10))), AlternatePhone: null, Email: null, Address: null,
            BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null, AbhaNumber: null,
            AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false));
        var draft = await billing.PostAsync<BillDetail>("/api/v1/billing/bills", new CreateBillRequest(null, patient.Id, null));
        draft = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/lines", new AddBillLineRequest(service.Id, 1m, null, null, null, null, draft.Version));
        var bill = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
        using (var current = await billing.SendRawAsync(HttpMethod.Get, "/api/v1/billing/shifts/current"))
        {
            if (current.StatusCode == HttpStatusCode.NoContent)
            {
                await billing.PostAsync<ShiftDto>("/api/v1/billing/shifts/open", new OpenShiftRequest("OP counter 1", OpeningFloat: 0m));
            }
        }

        return await billing.PostAsync<ReceiptDto>("/api/v1/billing/receipts", new CollectPaymentRequest(
            bill.Id, [new PaymentLineInput(PaymentMode.Card, amount, null, "4242", "Visa", null, null, null)], null));
    }

    private static string Letters(int count) => new(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))).ToArray());
}
