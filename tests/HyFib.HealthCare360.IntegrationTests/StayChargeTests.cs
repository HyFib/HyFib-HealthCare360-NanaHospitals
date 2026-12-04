using System.Net;
using HyFib.HealthCare360.Modules.Billing.Domain;
using HyFib.HealthCare360.Modules.Billing.Features.Bills;
using HyFib.HealthCare360.Modules.Billing.Features.Charges;
using HyFib.HealthCare360.Modules.Billing.Features.Inpatient;
using HyFib.HealthCare360.Modules.Billing.Features.Insurance;
using HyFib.HealthCare360.Modules.Billing.Features.Tariffs;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Features.Visits;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Charges against a stay, as the billing desk and the other modules post them. A charge names its patient and the stay or
/// visit it is billed with, whose bills take only their own patient's services: one naming another patient's stay or visit
/// is refused, where it used to wait unbilled for good and hold that stay's final bill and discharge. And management's
/// approval to discharge a stay with dues covers the dues it was given for: once the stay's charges leave it owing more, it is
/// withdrawn, so the stay is not let go with more owed than was approved; a day reversed and charged again for less leaves it.
/// </summary>
public sealed class StayChargeTests(HospitalServer server)
{
    private const string Charges = "/api/v1/billing/charges";
    private const string Accounts = "/api/v1/billing/ip-accounts";

    /// <summary>The source of the day charges the re-posting test posts, as Inpatient posts a bed's day.</summary>
    private const string BedDays = "inpatient.bed";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_charge_naming_another_patients_stay_or_visit_is_refused()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        var service = await BillingStay.ServiceAsync(server, "Nebulisation (encounter test)", 250m);
        await using var stay = await BillingStay.AdmitAsync(server);
        var account = await stay.AccountAsync(billing);
        var other = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Nikhil", "Other" + BillingStay.Letters(8), isVip: false);

        // Another patient's service charged to the stay: refused, naming the stay but not its patient.
        using (var toStay = await billing.SendRawAsync(HttpMethod.Post, Charges,
                   new PostChargeRequest(other.Id, null, stay.AdmissionId, service.Id, 1m, null, null, null, null, null)))
        {
            toStay.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            var body = await toStay.Content.ReadAsStringAsync(Ct);
            body.ShouldContain("billing.charge_other_patient");
            body.ShouldContain(account.AdmissionNumber);
        }

        // To a third patient's visit: refused the same way.
        var visitor = await VisitAndQueuePrivacyTests.RegisterAsync(frontOffice, "Ishaan", "Visit" + BillingStay.Letters(8), isVip: false);
        var visit = await frontOffice.PostAsync<VisitDetail>("/api/v1/visits", new CreateVisitRequest(
            visitor.Id, VisitType.HealthCheckup, null, null, null, PayerType.Self, null, ReferralSource.Self, null, null, false, null, null,
            TokenPriority.Normal, IssueToken: false, NotifyPatient: false));
        using (var toVisit = await billing.SendRawAsync(HttpMethod.Post, Charges,
                   new PostChargeRequest(other.Id, visit.Id, null, service.Id, 1m, null, null, null, null, null)))
        {
            toVisit.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await toVisit.Content.ReadAsStringAsync(Ct)).ShouldContain(visit.VisitNumber);
        }

        // Nothing was charged to either: the stay has no charge of the other patient to hold its final bill.
        (await billing.GetAsync<PagedResult<ChargeDto>>($"{Charges}?admissionId={stay.AdmissionId}")).Items.ShouldAllBe(c => c.PatientId == stay.PatientId);
        (await billing.GetAsync<PagedResult<ChargeDto>>($"{Charges}?patientId={other.Id}")).Items.ShouldBeEmpty();
        (await billing.GetAsync<PagedResult<ChargeDto>>($"{Charges}?visitId={visit.Id}")).Items.ShouldAllBe(c => c.PatientId == visitor.Id);
        await frontOffice.PostAsync($"/api/v1/visits/{visit.Id}/complete");
    }

    [Fact]
    public async Task A_service_charged_after_the_discharge_with_dues_approval_withdraws_it()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
        var service = await BillingStay.ServiceAsync(server, "Chest physiotherapy (dues test)", 1_200m);
        await using var stay = await BillingStay.AdmitAsync(server);
        await stay.ChargeAsync(billing, service.Id);
        var account = await stay.AccountAsync(billing);

        // Management lets the patient go with the dues as they are: the stay is cleared.
        await ApproveDischargeWithDuesAsync(accountant, account);
        (await billing.GetAsync<ClearanceDto>($"{Accounts}/{account.Id}/clearance")).Cleared.ShouldBeTrue();

        // Another session is charged since: the dues grew past what was approved, so the approval is withdrawn and the
        // discharge waits for a new one.
        await stay.ChargeAsync(billing, service.Id);
        await DischargeApprovalRechecks.SettledAsync(server, account.Id);
        var after = await billing.GetAsync<IpAccountDetail>($"{Accounts}/{account.Id}");
        (after.DischargeWithDuesApproved, after.DischargeApprovalReason).ShouldBe((false, (string?)null));
        var clearance = await billing.GetAsync<ClearanceDto>($"{Accounts}/{account.Id}/clearance");
        (clearance.Cleared, clearance.DischargeWithDuesApproved).ShouldBe((false, false));
        (await WithdrawalsAsync(account.Id)).ShouldBe(1);
    }

    /// <summary>
    /// Inpatient posts a day again when a back-dated transfer changes its bed: the day's charge is reversed and a revision is
    /// charged, in one unit of work. Charged again for less, the stay owes less than management approved, so the approval
    /// stands, whichever of the two is staged first; charged again for more, it owes more, and the approval is withdrawn.
    /// </summary>
    [Fact]
    public async Task A_day_charged_again_for_less_keeps_the_discharge_with_dues_approval_and_for_more_withdraws_it()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var accountant = await server.SignInAsync(HospitalServer.Users.Accountant);
        var day = await BillingStay.ServiceAsync(server, "Room day (re-post test)", 3_000m);
        await using var stay = await BillingStay.AdmitAsync(server);
        var first = $"{stay.AdmissionId}:dues-test:1";
        await PostDaysAsync(stay, day.Id, chargeFirst: true, reversed: null, (first, 3_000m));
        var account = await stay.AccountAsync(billing);
        await ApproveDischargeWithDuesAsync(accountant, account);
        var approved = (await billing.GetAsync<ClearanceDto>($"{Accounts}/{account.Id}/clearance")).Outstanding;

        // The day moved to a cheaper bed: its revision is charged before the day's charge is reversed, in one save.
        var cheaper = $"{stay.AdmissionId}:dues-test:2";
        await PostDaysAsync(stay, day.Id, chargeFirst: true, reversed: first, (cheaper, 2_200m));
        await DischargeApprovalRechecks.SettledAsync(server, account.Id);
        (await billing.GetAsync<IpAccountDetail>($"{Accounts}/{account.Id}")).DischargeWithDuesApproved.ShouldBeTrue();
        var kept = await billing.GetAsync<ClearanceDto>($"{Accounts}/{account.Id}/clearance");
        (kept.Cleared, kept.DischargeWithDuesApproved, kept.Outstanding).ShouldBe((true, true, approved - 800m));
        (await WithdrawalsAsync(account.Id)).ShouldBe(0);

        // Moved again, to a dearer bed than the one approved: reversed first, then charged at ₹3,100. The stay owes ₹100 more
        // than was approved, so the approval is withdrawn and the discharge waits for a new one.
        await PostDaysAsync(stay, day.Id, chargeFirst: false, reversed: cheaper, ($"{stay.AdmissionId}:dues-test:3", 3_100m));
        await DischargeApprovalRechecks.SettledAsync(server, account.Id);
        var withdrawn = await billing.GetAsync<ClearanceDto>($"{Accounts}/{account.Id}/clearance");
        (withdrawn.Cleared, withdrawn.DischargeWithDuesApproved, withdrawn.Outstanding).ShouldBe((false, false, approved + 100m));
        (await WithdrawalsAsync(account.Id)).ShouldBe(1);
    }

    /// <summary>
    /// A day already on a finalized bill is credited rather than reversed: Inpatient posts a −1 that names the day's charge
    /// (<see cref="ChargeRequest.ReturnOf"/>) and no price. The credit gives back the day as it was charged, at its unit price,
    /// concession and GST rate, even after the stay moved to a TPA whose plan prices the day otherwise: the patient is credited
    /// what was charged, no more and no less.
    /// </summary>
    [Fact]
    public async Task A_credit_naming_a_charged_day_gives_back_what_it_was_charged_after_the_stay_moves_to_a_tpa()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var insurer = await BillingStay.InsurerAsync(server, "Credit Assure");
        PolicyDto? policy = null;
        await using var stay = await BillingStay.AdmitAsync(server, covered: async patient => policy = await server.VerifiedPolicyAsync(patient, insurer.Id));
        var day = await BillingStay.ServiceAsync(server, "Room day (credit test)", 3_000m);

        // The day is charged while the stay pays for itself, at the catalogue's ₹3,000, and billed on an interim bill.
        var charged = $"{stay.AdmissionId}:credit-test:1";
        await PostAsync(DayRequest(stay, day.Id, charged, 1m, returnOf: null));
        var account = await stay.AccountAsync(billing);
        var draft = await billing.PostAsync<BillDetail>($"{Accounts}/{account.Id}/interim-bills", new CreateInterimBillRequest(null));
        await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(draft.Version));

        // The stay moves to the TPA, whose plan prices the day at ₹2,200.
        account = await server.UpdateStayAsync(billing, account.Id, new UpdateIpAccountRequest(
            account.EstimatedAmount, PayerType.Insurance, insurer.Id, null, policy!.Id, RepriceUnbilledCharges: false, Notes: null, account.Version));
        account.PayerId.ShouldBe(insurer.Id);
        await server.SaveTariffPricesAsync(admin, account.TariffPlanId.ShouldNotBeNull(), new SaveTariffPriceRequest(day.Id, 2_200m, server.Today.AddDays(-1), null));

        // The day is credited, naming its charge, with no price: it gives back the ₹3,000 charged, not the TPA's ₹2,200.
        var credited = $"{charged}:credit";
        await PostAsync(DayRequest(stay, day.Id, credited, -1m, returnOf: charged));
        var original = await ChargeOfAsync(charged);
        var credit = await ChargeOfAsync(credited);
        original.GrossAmount.ShouldBe(3_000m);
        (credit.ReturnOfChargeId, credit.UnitPrice, credit.GrossAmount, credit.DiscountPercent, credit.TaxRate)
            .ShouldBe(((Guid?)original.Id, original.UnitPrice, -original.GrossAmount, original.DiscountPercent, original.TaxRate));
    }

    /// <summary>
    /// The ordinary case: the stay stays on its plan, and a day billed on a finalized interim bill is credited naming it. The
    /// credit gives back the day at the price it was charged, as the plan prices it still.
    /// </summary>
    [Fact]
    public async Task A_credit_naming_a_charged_day_on_the_same_plan_gives_back_its_price()
    {
        var billing = await server.SignInAsync(HospitalServer.Users.Billing);
        await using var stay = await BillingStay.AdmitAsync(server);
        var day = await BillingStay.ServiceAsync(server, "Room day (same-plan credit test)", 2_500m);
        var charged = $"{stay.AdmissionId}:same-plan-credit:1";
        await PostAsync(DayRequest(stay, day.Id, charged, 1m, returnOf: null));
        var account = await stay.AccountAsync(billing);
        var draft = await billing.PostAsync<BillDetail>($"{Accounts}/{account.Id}/interim-bills", new CreateInterimBillRequest(null));
        await billing.PostAsync<BillDetail>($"/api/v1/billing/bills/{draft.Id}/finalize", new BillVersionRequest(draft.Version));

        var credited = $"{charged}:credit";
        await PostAsync(DayRequest(stay, day.Id, credited, -1m, returnOf: charged));
        var original = await ChargeOfAsync(charged);
        var credit = await ChargeOfAsync(credited);
        original.UnitPrice.ShouldBe(2_500m);
        (credit.ReturnOfChargeId, credit.UnitPrice, credit.GrossAmount, credit.NetAmount)
            .ShouldBe(((Guid?)original.Id, 2_500m, -2_500m, -original.NetAmount));
    }

    private static ChargeRequest DayRequest(BillingStay stay, Guid serviceItemId, string reference, decimal quantity, string? returnOf) => new()
    {
        PatientId = stay.PatientId,
        AdmissionId = stay.AdmissionId,
        ServiceItemId = serviceItemId,
        Quantity = quantity,
        Description = "Room day",
        SourceModule = BedDays,
        SourceReference = reference,
        ReturnOf = returnOf is null ? null : new ChargeSource(BedDays, returnOf),
        ServiceDate = DateTimeOffset.UtcNow,
    };

    /// <summary>A charge posted through <see cref="IChargePoster"/>, as a module posts it, and saved.</summary>
    private async Task PostAsync(ChargeRequest request)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var posted = await scope.ServiceProvider.GetRequiredService<IChargePoster>().PostAsync(request, Ct);
        posted.IsSuccess.ShouldBeTrue(posted.Error?.Message);
        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().SaveChangesAsync(Ct);
    }

    private async Task<Charge> ChargeOfAsync(string sourceReference)
    {
        await using var scope = server.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<Charge>().IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(c => c.SourceModule == BedDays && c.SourceReference == sourceReference, Ct);
    }

    private static async Task ApproveDischargeWithDuesAsync(ApiClient accountant, IpAccountDetail account)
    {
        using var approved = await accountant.SendRawAsync(HttpMethod.Post, $"{Accounts}/{account.Id}/discharge-approval",
            new ApproveDischargeWithDuesRequest("Family pays at the follow-up visit", account.Version));
        approved.StatusCode.ShouldBe(HttpStatusCode.NoContent, await approved.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>
    /// Days of the stay charged, at these prices, and the day <paramref name="reversed"/> names reversed, in one unit of work
    /// through <see cref="IChargePoster"/>, as Inpatient posts its days; the charges first, or the reversal.
    /// </summary>
    private async Task PostDaysAsync(BillingStay stay, Guid serviceItemId, bool chargeFirst, string? reversed, params (string Reference, decimal Price)[] days)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var poster = scope.ServiceProvider.GetRequiredService<IChargePoster>();
        if (!chargeFirst && reversed is not null)
        {
            (await poster.CancelAsync(BedDays, reversed, "Bed changed by a back-dated transfer", Ct)).IsSuccess.ShouldBeTrue();
        }

        foreach (var (reference, price) in days)
        {
            var posted = await poster.PostAsync(new ChargeRequest
            {
                PatientId = stay.PatientId,
                AdmissionId = stay.AdmissionId,
                ServiceItemId = serviceItemId,
                UnitPriceOverride = price,
                Description = "Room day",
                SourceModule = BedDays,
                SourceReference = reference,
                ServiceDate = DateTimeOffset.UtcNow,
            }, Ct);
            posted.IsSuccess.ShouldBeTrue(posted.Error?.Message);
        }

        if (chargeFirst && reversed is not null)
        {
            (await poster.CancelAsync(BedDays, reversed, "Bed changed by a back-dated transfer", Ct)).IsSuccess.ShouldBeTrue();
        }

        await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().SaveChangesAsync(Ct);
    }

    private async Task<int> WithdrawalsAsync(Guid accountId)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var id = accountId.ToString();
        return await scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Set<AuditEvent>()
            .CountAsync(e => e.Action == "billing.discharge_with_dues.withdrawn" && e.EntityId == id, Ct);
    }
}
