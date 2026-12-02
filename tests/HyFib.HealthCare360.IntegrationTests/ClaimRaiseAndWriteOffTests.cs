using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Billing.Features.Insurance;
using HyFib.HealthCare360.Modules.Billing.Services;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Platform.Approvals;
using HyFib.HealthCare360.Platform.Organization;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Users = HyFib.HealthCare360.IntegrationTests.HospitalServer.Users;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// A bill has one live claim, even when two desks raise one at the same moment; and the insurance write-off threshold is of
/// what a claim writes off in all, so deductions split over tranches wait for a second person once together they pass it.
/// </summary>
public sealed class ClaimRaiseAndWriteOffTests(HospitalServer server)
{
    private const string Claims = "/api/v1/insurance/claims";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Two_desks_raising_a_claim_on_one_bill_at_once_raise_one()
    {
        var (bill, company) = await CompanyBillAsync(10_000m);
        var desk = await server.SignInAsync(Users.InsuranceDesk);

        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        await using (var other = await db.Database.BeginTransactionAsync(Ct))
        {
            // Another desk is raising a claim on the bill, and holds the bill's claims while it does.
            await ClaimService.LockClaimsOfBillAsync(db, bill.Id, Ct);
            var raising = desk.SendRawAsync(HttpMethod.Post, Claims, new CreateClaimRequest(bill.Id, null, null, null, null, null));
            await WaitingOrDoneAsync(raising);

            db.Add(new InsuranceClaim
            {
                FacilityId = bill.FacilityId,
                ClaimNumber = "IT" + Digits(10),
                BillId = bill.Id,
                PatientId = bill.PatientId,
                PayerId = company.Id,
                ClaimedAmount = bill.PayerAmount,
                Status = ClaimStatus.Submitted,
                SubmittedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync(Ct);
            await other.CommitAsync(Ct);

            // The desk's request, let through once the other claim is saved, finds it.
            using var response = await raising;
            response.StatusCode.ShouldBe(HttpStatusCode.Conflict, await response.Content.ReadAsStringAsync(Ct));
        }

        await using var check = server.Services.CreateAsyncScope();
        (await check.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<InsuranceClaim>().IgnoreQueryFilters().CountAsync(c => c.BillId == bill.Id, Ct))
            .ShouldBe(1);
    }

    [Fact]
    public async Task Deductions_split_over_tranches_wait_once_together_they_pass_the_threshold()
    {
        await using var threshold = await WriteOffThresholdAsync(1_000m);
        var (bill, _) = await CompanyBillAsync(10_000m);
        var desk = await server.SignInAsync(Users.InsuranceDesk);
        using var created = await desk.SendRawAsync(HttpMethod.Post, Claims, new CreateClaimRequest(bill.Id, null, null, null, null, null));
        created.StatusCode.ShouldBe(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        var claimId = (await created.Content.ReadFromJsonAsync<JsonObject>(ApiClient.Json, Ct))!["id"]!.GetValue<Guid>();
        var settle = $"{Claims}/{claimId}/settle";

        // ₹600 deducted from the first tranche: within the ₹1,000 the desk writes off alone, posted at once.
        var claim = await desk.GetAsync<ClaimDetail>($"{Claims}/{claimId}");
        using (var atOnce = await desk.SendRawAsync(HttpMethod.Post, settle, Tranche(claim, 4_000m, 600m, "Room rent above the policy's cap")))
        {
            atOnce.StatusCode.ShouldBe(HttpStatusCode.NoContent, await atOnce.Content.ReadAsStringAsync(Ct));
        }

        // ₹600 more from the second: ₹1,200 written off on the claim in all, so it waits for a second person, who is told why.
        claim = await desk.GetAsync<ClaimDetail>($"{Claims}/{claimId}");
        using (var waits = await desk.SendRawAsync(HttpMethod.Post, settle, Tranche(claim, 4_000m, 600m, "Consumables the policy does not pay for")))
        {
            waits.StatusCode.ShouldBe(HttpStatusCode.Accepted, await waits.Content.ReadAsStringAsync(Ct));
            (await ApiClient.ReadAsync<ApprovalRequestDto>(waits, HttpMethod.Post, settle)).Details.Single(d => d.Label == "Why it waits").Value
                .ShouldBe("With the ₹600.00 already written off on this claim, more than ₹1,000.00, the most the desk writes off alone");
        }

        claim = await desk.GetAsync<ClaimDetail>($"{Claims}/{claimId}");
        (claim.SettledAmount, claim.DeductionAmount, claim.WriteOffAskedAt is not null).ShouldBe((8_000m, 600m, true));
    }

    /// <summary>A tranche of the insurer's settlement of <paramref name="claim"/>, with one deduction.</summary>
    private static SettleClaimRequest Tranche(ClaimDetail claim, decimal amount, decimal deducted, string reason) =>
        new(amount, [new DeductionInput(reason, deducted)], "UTR" + Digits(9), null, null, claim.Version);

    /// <summary>Waits until the request waits for an advisory lock, or is answered without waiting.</summary>
    private async Task WaitingOrDoneAsync(Task<HttpResponseMessage> request)
    {
        for (var waited = TimeSpan.Zero; waited < TimeSpan.FromMinutes(1); waited += TimeSpan.FromMilliseconds(100))
        {
            if (request.IsCompleted)
            {
                return;
            }

            await using var scope = server.Services.CreateAsyncScope();
            var waiting = await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Database
                .SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM pg_locks WHERE locktype = 'advisory' AND NOT granted""").SingleAsync(Ct);
            if (waiting > 0)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), Ct);
        }

        throw new ShouldAssertException("The claim request neither waited for the bill's lock nor was answered within a minute.");
    }

    /// <summary>The desk writes off up to <paramref name="amount"/> alone on a claim, for the rest of the test.</summary>
    private async Task<IAsyncDisposable> WriteOffThresholdAsync(decimal amount)
    {
        var before = new Dictionary<Guid, decimal?>();
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            foreach (var facility in await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Facility>().Select(f => f.Id).ToListAsync(Ct))
            {
                before[facility] = await settings.GetAsync<decimal?>(ClaimService.WriteOffApprovalAboveSetting, facility, Ct);
                await settings.SetAsync<decimal?>(ClaimService.WriteOffApprovalAboveSetting, amount, facility, cancellationToken: Ct);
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
                    await settings.RemoveAsync(ClaimService.WriteOffApprovalAboveSetting, facility, CancellationToken.None);
                }
                else
                {
                    await settings.SetAsync(ClaimService.WriteOffApprovalAboveSetting, value, facility, cancellationToken: CancellationToken.None);
                }
            }
        });
    }

    /// <summary>A health check-up a company pays for in full (no co-pay), of one service at <paramref name="price"/>, finalized.</summary>
    private async Task<(BillDetail Bill, PayerDetail Company)> CompanyBillAsync(decimal price)
    {
        var admin = await server.SignInAsync(Users.HospitalAdmin);
        var frontOffice = await server.SignInAsync(Users.FrontOffice);
        var billing = await server.SignInAsync(Users.Billing);
        var service = await server.CreateServiceAsync(admin, new SaveServiceItemRequest(
            $"SV-{Letters(8)}", "Executive health check-up", null, ServiceCategory.HealthCheckup, null, price, 0m, null, true, false, null, true, null));
        var company = await server.CreatePayerAsync(admin, new SavePayerRequest(
            $"CO{Letters(8).ToUpperInvariant()}", $"Kaveri Textiles {Letters(6).ToUpperInvariant()} Ltd", PayerCategory.Corporate, "Ravi Kumar", "9876543210",
            null, "22 Avinashi Road, Coimbatore, Tamil Nadu 641018", null, null, CreditDays: 30, DefaultCoPayPercent: 0m, PortalUrl: null,
            IsActive: true, Notes: null, Version: null));
        var patient = await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mr.", FirstName: TestPatients.FirstName("Ganesh"), MiddleName: null, LastName: "Claim" + Letters(8), Gender: Gender.Male,
            DateOfBirth: new DateOnly(1978, 1, 1).AddDays(Random.Shared.Next(365 * 20)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null,
            BloodGroup: null, MaritalStatus: null, GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null, Category: null, AbhaNumber: null,
            AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null, ConfirmedNotDuplicate: false));
        await server.VerifiedPolicyAsync(patient.Id, company.Id, 0m);
        var visit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", new CreateVisitRequest(
            patient.Id, VisitType.HealthCheckup, null, null, null, PayerType.Corporate, company.Id, ReferralSource.Corporate, null, null, false, null, null,
            TokenPriority.Normal, IssueToken: false, NotifyPatient: false));
        await billing.PostAsync<ChargeDto>("/api/v1/billing/charges", new PostChargeRequest(patient.Id, visit.Id, null, service.Id, 1m, null, null, null, null, null));
        var draft = await billing.PostAsync<BillDetail>("/api/v1/billing/bills", new CreateBillRequest(visit.Id, null, null));
        // The company pays the check-up and the new patient's registration.
        var bill = await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(draft.Version));
        (bill.PayerAmount, bill.PatientAmount).ShouldBe((bill.NetAmount, 0m));
        bill.PayerAmount.ShouldBeGreaterThanOrEqualTo(price);
        return (bill, company);
    }

    private static string Letters(int count) => new(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))).ToArray());

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private sealed class Restore(Func<Task> restore) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await restore();
    }
}
